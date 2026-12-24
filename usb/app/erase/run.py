"""Scans and erases drives (docs/SPEC-USB-TOOLS.md 5).

Every command and device access goes through the executor (`io`) that the caller passes in. There is no
default one: without an explicit argument nothing here can reach a real program or /dev."""
import hashlib
import mmap
import os
import re
import subprocess
import tempfile

import session as sessions

from . import plan

FORMAT = "pcm-erase/1"
PASSWORD = "pcmieru"  # fixed and published on purpose: a drive left locked can be opened again by anyone who reads it
CHUNK = 4 * 1024 * 1024
SAMPLE, SAMPLES = 4096, 32  # bytes of one sample; samples with content needed to say that it changed
HEAD, HEAD_STEP, FINE = 64 * 1024 * 1024, 256 * 1024, 4096  # where to look further when most of the drive is blank
SEARCH_SECONDS, SEARCH_ERRORS = 120, 64
BLOCK, STUCK = 4096, 1024 * 1024  # overwrite: piece tried after an error; bytes lost in a row before giving up
POLL = 5
HOUR = 3600
DRIVE_NAME = r"sd[a-z]+|nvme\d+n\d+|mmcblk\d+|vd[a-z]+|hd[a-z]+"
PORTABLE = {"8", "9", "10", "11", "14", "30", "31", "32"}  # SMBIOS chassis types
STATIONARY = {"3", "4", "5", "6", "7", "13", "15", "16", "17", "23", "24", "35", "36"}


# --- The real executor ---

class _Device:
    """A block device read and written past the page cache: firmware erasure does not go through it."""

    def __init__(self, path, write, exclusive):
        flags = (os.O_RDWR if write else os.O_RDONLY) | os.O_DIRECT | (os.O_EXCL if exclusive else 0)
        self.fd = os.open(path, flags)
        self.buffer = mmap.mmap(-1, CHUNK)  # O_DIRECT needs aligned memory

    def pread(self, offset, size):
        with memoryview(self.buffer) as view:
            got = os.preadv(self.fd, [view[:size]], offset)
            return bytes(view[:got])

    def pwrite(self, offset, data):
        self.buffer[:len(data)] = data
        with memoryview(self.buffer) as view:
            return os.pwritev(self.fd, [view[:len(data)]], offset)

    def flush(self):
        os.fsync(self.fd)

    def close(self):
        os.close(self.fd)


class _Job:
    """A command that may run for hours. It is never killed: that can leave a drive unusable."""

    def __init__(self, args):
        self.log = tempfile.TemporaryFile()
        self.process = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=self.log, stderr=subprocess.DEVNULL,
                                        start_new_session=True)

    def poll(self):
        return self.process.poll()

    def output(self):
        self.log.seek(0)
        return self.log.read(65536)


class RealIO:
    def __init__(self, session):
        if sessions.cmdline_words(session.read("/proc/cmdline", "")).get("mode") != "erase":
            raise RuntimeError("not started for erasing")

    def command(self, args, timeout=60, stderr=False):
        """(exit code, stdout, plus stderr when asked). 127: the tool is not there. None: no answer in time."""
        try:
            done = subprocess.run(args, capture_output=True, timeout=timeout, env={**os.environ, "LC_ALL": "C"})
        except FileNotFoundError:
            return 127, b""
        except (OSError, subprocess.TimeoutExpired):
            return None, b""
        return done.returncode, done.stdout + (done.stderr if stderr else b"")

    def start(self, args):
        return _Job(args)

    def open(self, path, write=False, exclusive=False):
        return _Device(path, write, exclusive)


def real_io(session):
    return RealIO(session)


# --- Facts about this PC ---

def _text(raw):
    return raw.decode("utf-8", "replace")


def read_power(session):
    chassis = session.read("/sys/class/dmi/id/chassis_type")
    folder = session.path("/sys/class/power_supply")
    battery, mains = (False if folder.is_dir() else None), []
    for supply in folder.glob("*"):
        at = f"/sys/class/power_supply/{supply.name}/"
        if session.read(at + "scope") == "Device":  # a mouse or a headset
            continue
        kind = session.read(at + "type")
        if kind == "Battery" and session.read(at + "present", "1") != "0":
            battery = True
        elif kind in ("Mains", "USB"):
            mains.append(session.read(at + "online"))
    online = True if "1" in mains else False if mains and all(value == "0" for value in mains) else None
    return {"portable": True if chassis in PORTABLE else False if chassis in STATIONARY else None,
            "battery": battery, "acOnline": online}


def _controllers(session, name):
    """The controllers in front of an NVMe disk. With multipath the disk itself is under /sys/devices/virtual,
    and its `device` link leads to the subsystem that holds them."""
    device = session.path(f"/sys/class/block/{name}/device").resolve()
    found = [device] if re.fullmatch(r"nvme\d+", device.name) else device.glob("nvme*")
    return sorted(one.resolve() for one in found if re.fullmatch(r"nvme\d+", one.name))


def _topology(session, name):
    """The path of a block device through the buses, which tells how it is connected."""
    if name.startswith("nvme"):
        found = _controllers(session, name)
        if len(found) == 1:
            return found[0].parts
    return session.path(f"/sys/class/block/{name}").resolve().parts


def _drives(session):
    """[(name of the drive, its block devices)]. The namespaces of one NVMe SSD are one drive."""
    drives = {}
    for entry in sorted(session.path("/sys/class/block").glob("*")):
        name = entry.name
        if not re.fullmatch(DRIVE_NAME, name) or (entry / "partition").exists():
            continue
        controllers = _controllers(session, name) if name.startswith("nvme") else []
        # An NVMe disk without exactly one controller cannot be reached, but it is listed with that reason.
        if "virtual" in _topology(session, name) and not (name.startswith("nvme") and len(controllers) != 1):
            continue
        if name.startswith("mmcblk") and session.read(f"/sys/class/block/{name}/device/type") in ("SD", "SDcombo"):
            continue
        key = controllers[0].name if len(controllers) == 1 else name
        drives.setdefault(key, []).append(name)
    return sorted(drives.items())


def _bare_controllers(session):
    """NVMe controllers that show no disk (no namespace)."""
    claimed = {one.name for entry in session.path("/sys/class/block").glob("nvme*")
               for one in _controllers(session, entry.name)}
    return [one.name for one in sorted(session.path("/sys/class/nvme").glob("nvme*"))
            if re.fullmatch(r"nvme\d+", one.name) and one.name not in claimed
            and "virtual" not in one.resolve().parts]


def _connection(session, name):
    parts = _topology(session, name)
    if any(re.fullmatch(r"usb\d+", part) for part in parts):
        return "usb"
    pci = any(re.fullmatch(r"pci[0-9a-f]{4,5}:[0-9a-f]{2}", part) for part in parts)  # 5 digits: VMD
    remote = any(re.fullmatch(r"session\d+|rport-.*", part) for part in parts)
    if name.startswith("nvme"):
        found = _controllers(session, name)
        transport = session.read(f"/sys/class/nvme/{found[0].name}/transport") if len(found) == 1 else None
        return "pcie" if pci and transport in (None, "pcie") else "other"
    if name.startswith("mmcblk"):
        return "mmc" if session.read(f"/sys/class/block/{name}/device/type") == "MMC" else "other"
    if pci and not remote and name.startswith("sd"):
        return "sata" if any(re.fullmatch(r"ata\d+", part) for part in parts) else "raid"
    return "other"


def _partitions(session, name):
    disk = session.path(f"/sys/class/block/{name}").resolve()
    return sorted(child.name for child in disk.iterdir() if (child / "partition").exists()) if disk.is_dir() else []


def _used(session, nodes):
    """Why the drive must not be touched: a list, empty when free. None when this cannot be told."""
    mounts, swaps = session.read("/proc/self/mountinfo"), session.read("/proc/swaps")
    if mounts is None or swaps is None:
        return None
    names, numbers, found = set(), set(), []
    for node in nodes:
        disk = session.path(f"/sys/class/block/{node}").resolve()
        for name, folder in [(node, disk)] + [(part, disk / part) for part in _partitions(session, node)]:
            names.add(name)
            try:
                numbers.add((folder / "dev").read_text().strip())
                if any((folder / "holders").iterdir()):  # RAID, LVM, device-mapper
                    found.append("holders")
            except OSError:
                return None
    for line in mounts.splitlines():
        before, _, after = line.partition(" - ")
        fields, source = before.split(), after.split()
        if (len(fields) > 2 and fields[2] in numbers) or (len(source) > 1 and source[1].rpartition("/")[2] in names):
            found.append("mounted")
    if any(line.split()[0].rpartition("/")[2] in names for line in swaps.splitlines()[1:] if line.strip()):
        found.append("swap")
    return found


def _bytes(session, node):
    sectors = session.read(f"/sys/class/block/{node}/size", "")
    return int(sectors) * 512 if sectors.isdigit() else 0


def _probe(session, io, key, nodes):
    """The facts of one drive. Reads only."""
    first = nodes[0]
    base = f"/sys/class/block/{first}"
    connection = _connection(session, first)
    sizes = {node: _bytes(session, node) for node in nodes}
    numbers = [session.read(f"/sys/class/block/{node}/dev") for node in nodes]
    removable = {session.read(f"/sys/class/block/{node}/removable") for node in nodes}
    facts = {"name": key, "nodes": nodes, "sizes": sizes, "connection": connection,
             "kind": "nvme" if first.startswith("nvme") else "emmc" if first.startswith("mmcblk") else "ata",
             "bytes": sum(sizes.values()) if all(sizes.values()) else None,
             "dev": ",".join(numbers) if all(numbers) else None,
             "boot": session.boot_disk in nodes,
             "removable": False if removable == {"0"} else True if "1" in removable else None,
             "inUse": _used(session, nodes), "media": None, "sanitize": {}, "security": None,
             "hidden": {"hpa": None, "dco": None, "ama": None}, "tcgLocking": None, "sanitizeState": None,
             "model": session.read(base + "/device/model"), "serial": session.read(base + "/device/serial"),
             "wwn": session.read(base + "/wwid") or session.read(base + "/device/wwid")}
    if connection in ("pcie", "sata", "mmc"):
        {"nvme": _probe_nvme, "ata": _probe_ata, "emmc": _probe_emmc}[facts["kind"]](session, io, facts)
    if facts["serial"]:
        session.identifiers.add(sessions.collector.normalize(facts["serial"]))
    return facts


def _identify(io, facts, args):
    code, out = io.command(args)
    if code == 127:
        facts["missingTool"] = args[0]
    elif code != 0:
        facts["unreadable"] = True
    return out if code == 0 else None


def _nvme_log(io, controller):
    code, out = io.command(["nvme", "sanitize-log", controller, "-b"])
    return plan.parse_sanitize_log(out) if code == 0 else None


def _security_receive(io, controller, protocol, specific, size):
    code, out = io.command(["nvme", "security-recv", controller, f"--secp={protocol}", f"--spsp={specific}",
                            f"--al={size}", f"--size={size}", "--raw-binary"])
    return plan.parse_security_recv(out) if code == 0 else None


def _probe_nvme(session, io, facts):
    controller = f"/dev/{facts['name']}"
    out = _identify(io, facts, ["nvme", "id-ctrl", controller, "-b"])
    ctrl = plan.nvme_controller(out) if out is not None else None
    if not ctrl:
        facts["unreadable"] = True
        return
    facts.update({key: ctrl[key] for key in ("model", "serial", "format", "fna", "sanitize", "namespaces")})
    facts["media"], facts["hidden"] = "ssd", {"hpa": False, "dco": False, "ama": False}
    formats = set()
    for node in facts["nodes"]:
        code, out = io.command(["nvme", "id-ns", f"/dev/{node}", "-b"])
        formats.add(plan.nvme_lbaf(out) if code == 0 else None)
    facts["lbaf"] = formats.pop() if len(formats) == 1 else None
    if any(ctrl["sanitize"].values()):
        log = _nvme_log(io, controller)
        facts["sanitizeState"] = log["state"] if log else None
    if ctrl["namespaces"] == 1:
        facts["unseenNamespaces"] = False
    else:
        # Without Namespace Management there is no "all" list, only the active one.
        every = ["--all"] if ctrl["namespaceManagement"] else []
        code, out = io.command(["nvme", "list-ns", controller, *every])
        count = len(re.findall(r"\[\s*\d+\]:", _text(out)))
        facts["unseenNamespaces"] = count != len(facts["nodes"]) if code == 0 and count else None
    if not ctrl["security"]:
        facts["tcgLocking"] = False
        return
    out = _security_receive(io, controller, 0, 0, 512)
    protocols = plan.security_protocols(out) if out is not None else None
    if protocols is not None and 1 not in protocols:  # no TCG protocol at all
        facts["tcgLocking"] = False
        return
    out = _security_receive(io, controller, 1, 1, 2048)
    facts["tcgLocking"] = plan.discovery_locking(out) if out is not None else None


def _identify_words(io, device):
    code, out = io.command(["hdparm", "--Istdout", device])
    return code, plan.parse_istdout(_text(out)) if code == 0 else None


def _sanitize_status(io, device):
    """hdparm says that a sanitize failed on stderr only, with a non-zero exit code. None: not readable."""
    code, out = io.command(["hdparm", "--sanitize-status", device], stderr=True)
    status = plan.parse_sanitize_status(_text(out))
    return status if status["state"] and (code == 0 or status["state"] == "failed") else None


def _probe_ata(session, io, facts):
    device = f"/dev/{facts['name']}"
    code, words = _identify_words(io, device)
    if not words:
        facts["missingTool" if code == 127 else "unreadable"] = "hdparm" if code == 127 else True
        return
    ata = plan.ata_facts(words)
    facts.update({key: ata[key] for key in ("model", "serial", "media", "sanitize", "security", "eraseMinutes")})
    facts["wwn"] = ata["wwn"] or facts["wwn"]

    hpa = ama = False
    if ata["hpaSupported"] or ata["amaSupported"]:
        code, out = io.command(["hdparm", "-N", device])
        hpa, ama = plan.parse_hpa(_text(out), ata["amaSupported"]) if code == 0 else (None, None)
    dco = False
    if ata["dcoSupported"]:
        code, out = io.command(["hdparm", "--dco-identify", device])
        dco = plan.parse_dco(_text(out), ata["sectors"]) if code == 0 else None
    facts["hidden"] = {"hpa": hpa, "dco": dco, "ama": ama}
    if any(ata["sanitize"].values()):
        status = _sanitize_status(io, device)
        facts["sanitizeState"] = status["state"] if status else None
    if not ata["tcgSupported"]:
        facts["tcgLocking"] = False
    else:
        # TRUSTED RECEIVE through SAT. libata refuses it unless started with libata.allow_tpm=1.
        # -R: closing a node that was opened for writing makes udev read the partitions again.
        code, out = io.command(["sg_raw", "-R", "-b", "-r", "512", device, "85", "08", "0e", "00", "01", "00", "01",
                                "00", "00", "00", "01", "00", "00", "40", "5c", "00"])
        if code == 127:
            facts["missingTool"] = "sg_raw"
        facts["tcgLocking"] = plan.discovery_locking(out) if code == 0 else None


def _probe_emmc(session, io, facts):
    base = f"/sys/class/block/{facts['name']}/device/"
    facts.update({"model": session.read(base + "name"), "wwn": session.read(base + "cid"), "tcgLocking": False,
                  "hidden": {"hpa": False, "dco": False, "ama": False}})
    code, out = io.command(["mmc", "extcsd", "read", f"/dev/{facts['name']}"])
    if code == 127:
        facts["missingTool"] = "mmc"
    facts["emmcSecure"] = code == 0 and plan.emmc_secure(_text(out)) is True


def scan(session, io):
    """The internal and attached drives with what can be done to each."""
    power = read_power(session)
    facts = [_probe(session, io, key, nodes) for key, nodes in _drives(session)]
    # A controller without a namespace has no disk to erase. It is listed so that nobody thinks it was erased.
    for name in _bare_controllers(session):
        base = f"/sys/class/nvme/{name}/"
        serial = session.read(base + "serial")
        if serial:
            session.identifiers.add(sessions.collector.normalize(serial))
        facts.append({"name": name, "nodes": [], "kind": "nvme", "connection": "other", "removable": False,
                      "inUse": [], "model": session.read(base + "model"), "serial": serial, "bytes": None})
    # Intel RST hides NVMe drives behind the SATA controller. They are listed so that nobody thinks they were erased.
    for controller in session.path("/sys/bus/pci/devices").glob("*"):
        count = session.read(f"/sys/bus/pci/devices/{controller.name}/remapped_nvme", "0")
        facts += [{"name": None, "nodes": [], "kind": "nvme", "connection": "raid", "removable": False,
                   "inUse": []} for _ in range(int(count) if count.isdigit() else 0)]
    return [{"facts": one, "plan": plan.make_plan(one, power)} for one in facts]


# --- Erasing ---

class Stop(Exception):
    pass


def _identity(facts):
    return tuple(facts.get(key) for key in ("serial", "wwn", "bytes", "model", "dev"))


def _same_drive(session, io, expected, agreed, allowed=()):
    """Reads the drive again right before something is done to it."""
    nodes = dict(_drives(session)).get(expected["name"])
    facts = _probe(session, io, expected["name"], nodes) if nodes else None
    if not facts or _identity(facts) != _identity(expected):
        raise Stop("changed")
    # The probe may have made udev read the partitions again: wait, then look at the use once more.
    io.command(["udevadm", "settle", "--timeout=10"], 15)
    facts["inUse"] = _used(session, nodes)
    current = plan.make_plan(facts, read_power(session))
    refused = [one for one in current["refusals"] if one not in allowed]
    if refused:
        raise Stop(refused[0])
    if set(current["confirm"]) - set(agreed):
        raise Stop("power")
    for node in nodes:
        try:
            io.open(f"/dev/{node}", exclusive=True).close()
        except OSError:
            raise Stop("inUse") from None
    return facts, current


# --- The password of an ATA drive ---

def _security(io, device):
    _, words = _identify_words(io, device)
    return plan.ata_facts(words)["security"] if words else None


def _password(state):
    return "unknown" if not state else "enabled" if state["enabled"] else "disabled"


def _remove_password(io, send, device, state):
    """The state the drive reports afterwards, None when it cannot be read.

    A locked drive aborts SECURITY DISABLE PASSWORD, so it is unlocked first. Each command is sent once: a
    wrong password uses up one of the drive's few attempts."""
    hdparm = ["hdparm", "--user-master", "u"]
    if state and state["locked"]:
        send(hdparm + ["--security-unlock", PASSWORD, device])
        state = _security(io, device)
        if not state or state["locked"]:
            return state
    send(hdparm + ["--security-disable", PASSWORD, device])
    return _security(io, device)


def release(session, drive, io):
    """Removes the password that an interrupted SECURITY ERASE of this program left on a drive of scan().

    "disabled", "enabled" (it is still there) or "unknown". Raises Stop, having sent the drive nothing, when
    it is no longer the drive that was chosen or may not be tried."""
    if not _security(io, f"/dev/{drive['facts']['name']}"):
        return "unknown"
    # A locked drive is what this is for. No mains power is asked about: nothing runs for long.
    facts, current = _same_drive(session, io, drive["facts"], ("mainsPower",), allowed=("locked",))
    if not current["release"]:
        raise Stop("changed")
    device = f"/dev/{facts['name']}"
    state = _security(io, device)
    if not state:
        return "unknown"
    return _password(_remove_password(io, lambda args: io.command(args, 60), device, state))


class _Erasure:
    def __init__(self, session, io, progress, cancelled):
        self.session, self.io, self.progress, self.cancelled = session, io, progress, cancelled
        self.facts, self.attempt, self.unlocked, self.security = None, None, {}, None
        self.running = False  # the drive may be erasing by itself, even if this program fails

    # read-only rule of the live system: opened for the chosen drive only

    def unlock(self):
        # Writability follows the node that is opened, so the partitions stay read-only.
        for node in self.facts["nodes"]:
            self.unlocked.update(dict.fromkeys([node] + _partitions(self.session, node), True))
            code, _ = self.io.command(["blockdev", "--setrw", f"/dev/{node}"])
            if code != 0:
                raise Stop("unlock")

    def lock(self):
        """True when everything that was opened is read-only again."""
        done = True
        for name in self.unlocked:
            try:
                code, _ = self.io.command(["blockdev", "--setro", f"/dev/{name}"])
            except Exception:
                code = None
            # A partition that the erasure removed has nothing left to protect.
            if code != 0 and self.session.path(f"/sys/class/block/{name}").exists():
                done = False
        return done

    # commands

    def quick(self, args, timeout=60):
        self.attempt["commands"].append(" ".join(args))
        return self.io.command(args, timeout)

    def long(self, args, limit):
        """The exit code and output of a command that cannot be stopped. (None, b"") after `limit` seconds."""
        self.attempt["commands"].append(" ".join(args))
        job = self.io.start(args)
        self.running = True
        start = self.session.clock()
        while (code := job.poll()) is None:
            if self.session.clock() - start > limit:
                return None, b""
            self.firmware_progress()
            self.session.sleep(POLL)
        self.running = False
        return code, job.output()

    def firmware_progress(self, percent=None):
        key = "erase.stage.cannotStop" if self.cancelled() else "erase.stage.erasing"
        self.progress(key, None if percent is None else percent / 100)

    def watch(self, read, accepted, limit):
        """Waits until the drive itself says how its sanitize ended."""
        start, seen, misses = self.session.clock(), False, 0
        while self.session.clock() - start <= limit:
            status = read()
            if status is None:
                misses += 1
                if misses >= 12:
                    break
            else:
                misses = 0
                self.attempt["response"] = status
                if status["state"] == "inProgress":
                    seen = True
                else:
                    self.running = False
                    return "success" if status["ok"] and (accepted or seen) else "failed"
            self.firmware_progress(status and status["percent"])
            self.session.sleep(POLL)
        return "unknown"

    # methods: each returns success, failed, unknown (may still be running) or cancelled

    def nvme_sanitize(self, action):
        controller = f"/dev/{self.facts['name']}"
        self.running = True
        code, _ = self.quick(["nvme", "sanitize", controller, "-a", str(action)])

        def read():
            log = _nvme_log(self.io, controller)
            if log:
                # 1 and 4 are the only successes, and only for the action that was asked for.
                log["ok"] = log["sstat"] in (1, 4) and log["action"] == action
            return log
        return self.watch(read, code == 0, 4 * HOUR)

    def nvme_format(self):
        facts, limit = self.facts, 4 * HOUR
        target = [f"/dev/{facts['name']}", "--namespace-id=0xffffffff"]
        if facts["fna"] & 0x08:
            target = [f"/dev/{facts['nodes'][0]}"]
        code, out = self.long(["nvme", "format", *target, f"--lbaf={facts['lbaf']}", "--ses=1", "--force",
                               f"--timeout={limit * 1000}"], limit + 60)
        if code is None:
            return "unknown"
        said = "Success formatting" in _text(out)
        self.attempt["response"] = {"exitCode": code, "reportedSuccess": said}
        return "success" if code == 0 and said else "failed"

    def ata_sanitize(self, *option, limit=4 * HOUR):
        device = f"/dev/{self.facts['name']}"
        self.running = True
        code, _ = self.quick(["hdparm", "--yes-i-know-what-i-am-doing", *option, device])

        return self.watch(lambda: _sanitize_status(self.io, device), code == 0, limit)

    def security_state(self):
        return _security(self.io, f"/dev/{self.facts['name']}")

    def secure_erase(self):
        device = f"/dev/{self.facts['name']}"
        limit = _secure_erase_limit(self.facts)
        result, running = "failed", False
        # From here the drive may have a password, whatever happens next.
        self.security = "unknown"
        try:
            code, _ = self.quick(["hdparm", "--user-master", "u", "--security-set-pass", PASSWORD, device])
            state = self.security_state()
            if code == 0 and state and state["enabled"] and not state["frozen"]:
                running = True
                code, _ = self.long(["hdparm", "--user-master", "u", "--security-erase-enhanced", PASSWORD, device],
                                    limit)
                if code is None:
                    return "unknown"
                running = False
                state = self.security_state()
                self.attempt["response"] = {"exitCode": code, "security": state}
                if code == 0 and state and not state["enabled"] and not state["locked"]:
                    result = "success"
        finally:
            # A drive that may still be erasing is left alone.
            if not running:
                self.security = self.release_password(device)
        return result

    def release_password(self, device):
        state = self.security_state()
        if not state or state["enabled"]:
            state = _remove_password(self.io, self.quick, device, state)
        return _password(state)

    def emmc_secure_erase(self):
        device = f"/dev/{self.facts['name']}"
        last = self.facts["bytes"] // 512 - 1
        # Without a time of its own, sanitize is given up by the kernel after a few minutes.
        for args in (["mmc", "erase", "secure-erase", "0", str(last), device],
                     ["mmc", "sanitize", device, str(4 * HOUR * 1000)]):
            code, _ = self.long(args, 4 * HOUR + 60)
            if code is None:
                return "unknown"
            self.attempt["response"] = {"step": args[1], "exitCode": code}
            if code != 0:
                return "failed"
        return "success"

    def overwrite(self):
        total, written, lost = self.facts["bytes"], 0, 0
        zero = memoryview(bytes(CHUNK))
        self.attempt["commands"].append("write 0x00 once to " + " ".join(f"/dev/{n}" for n in self.facts["nodes"]))
        try:
            for node in self.facts["nodes"]:
                size, at, small, stuck = self.facts["sizes"][node], 0, 0, 0
                device = self.io.open(f"/dev/{node}", write=True, exclusive=True)
                try:
                    while at < size:
                        if self.cancelled():
                            return "cancelled"
                        want = min(BLOCK if at < small else CHUNK, size - at)
                        try:
                            done = device.pwrite(at, zero[:want])
                            if done <= 0:
                                raise OSError("nothing written")
                        except OSError:
                            if not self.session.path(f"/sys/class/block/{node}").exists():
                                raise
                            if at >= small and want > BLOCK:  # try the same range again in small pieces
                                small = at + want
                                continue
                            at, lost, stuck = at + want, lost + want, stuck + want
                            if stuck >= STUCK:
                                raise
                        else:
                            at, written, stuck = at + done, written + done, 0
                        self.progress("erase.stage.writing", (written + lost) / total)
                    device.flush()
                finally:
                    device.close()
        except OSError:
            return "failed"
        finally:
            self.attempt["response"] = {"writtenBytes": written, "totalBytes": total}
            self.attempt["writeErrorBytes"] = lost
        return "failed" if lost else "success"

    def perform(self, key):
        return {
            "nvme-sanitize-block": lambda: self.nvme_sanitize(2),
            "nvme-sanitize-crypto": lambda: self.nvme_sanitize(4),
            "nvme-format": self.nvme_format,
            "ata-sanitize-block": lambda: self.ata_sanitize("--sanitize-block-erase"),
            "ata-sanitize-crypto": lambda: self.ata_sanitize("--sanitize-crypto-scramble"),
            "ata-sanitize-overwrite": lambda: self.ata_sanitize(
                "--sanitize-overwrite-passes", "1", "--sanitize-overwrite", "hex:00000000", limit=48 * HOUR),
            "ata-secure-erase": self.secure_erase,
            "emmc-secure-erase": self.emmc_secure_erase,
            "overwrite": self.overwrite,
        }[key]()

    # checking

    def samples(self):
        """Pieces with content, to see afterwards that they changed: {node: {offset: (length, digest)}}.
        A blank piece shows nothing, so more places are read until there are SAMPLES with content."""
        sizes = self.facts["sizes"]
        rounds = (
            lambda size: [size * i // SAMPLES for i in range(SAMPLES)] + [max(0, size - SAMPLE)],
            lambda size: range(0, min(HEAD, size), HEAD_STEP),
            lambda size: [size * i // FINE for i in range(FINE)],
        )
        taken = {node: {} for node in self.facts["nodes"]}
        start, errors = self.session.clock(), 0
        for number, places in enumerate(rounds):
            if number and sum(map(len, taken.values())) >= SAMPLES:
                break
            for node in self.facts["nodes"]:
                try:
                    device = self.io.open(f"/dev/{node}")
                except OSError:
                    continue
                try:
                    for at in sorted({place // SAMPLE * SAMPLE for place in places(sizes[node])}):
                        if (self.cancelled() or errors >= SEARCH_ERRORS
                                or number and self.session.clock() - start > SEARCH_SECONDS):
                            return taken
                        try:
                            data = device.pread(at, min(SAMPLE, sizes[node] - at))
                        except OSError:
                            errors += 1
                            continue
                        if data.count(0) != len(data) and data.count(0xFF) != len(data):
                            taken[node][at] = len(data), hashlib.sha256(data).digest()
                finally:
                    device.close()
        return taken

    def verify(self, samples):
        """Reads the whole drive."""
        found = {"totalBytes": self.facts["bytes"], "readBytes": 0, "uniform": None, "samplesCompared": 0,
                 "samplesUnchanged": 0}
        zero = ones = True
        try:
            for node in self.facts["nodes"]:
                size, at = self.facts["sizes"][node], 0
                before, next_one = sorted(samples.get(node, {}).items()), 0
                device = self.io.open(f"/dev/{node}")
                try:
                    while at < size:
                        if self.cancelled():
                            return {**found, "result": "cancelled"}
                        want = min(CHUNK, size - at)
                        data = bytearray()
                        while len(data) < want:
                            piece = device.pread(at + len(data), want - len(data))
                            if not piece:
                                raise OSError("short read")
                            data += piece
                        zero = zero and data.count(0) == want
                        ones = ones and data.count(0xFF) == want
                        while next_one < len(before) and before[next_one][0] < at + want:
                            where, (length, digest) = before[next_one]
                            next_one += 1
                            found["samplesCompared"] += 1
                            found["samplesUnchanged"] += \
                                hashlib.sha256(data[where - at:where - at + length]).digest() == digest
                        at += want
                        found["readBytes"] += want
                        self.progress("erase.stage.checking", found["readBytes"] / found["totalBytes"])
                finally:
                    device.close()
        except OSError:
            return {**found, "result": "readError"}
        found["uniform"] = "0x00" if zero else "0xff" if ones else None
        return found


def _judge_reading(method, found):
    if "result" in found:  # not all of it was read
        return found["result"]
    if method["zero"] and found["uniform"] != "0x00":
        return "notZero"
    if found["samplesUnchanged"]:
        return "unchanged"
    # A few changed pieces say nothing about the rest: an erasure may have reached only those.
    return "erased" if found["uniform"] or found["samplesCompared"] >= SAMPLES else "undetermined"


def _secure_erase_limit(facts):
    """Seconds to wait for SECURITY ERASE. Longer than hdparm's own guess of 30 MiB/s plus half an hour, which it
    uses when the drive states no time or a shorter one."""
    guess = (facts.get("bytes") or 0) // (30 * 1024 * 1024) + 1800
    return max(2 * HOUR, (facts.get("eraseMinutes") or 0) * 120 + 1800, guess + HOUR)


def _tool_versions(session, io, kind):
    tool = {"nvme": ["nvme", "version"], "ata": ["hdparm", "-V"], "emmc": ["mmc", "--version"]}[kind]
    code, out = io.command(tool)
    lines = _text(out).strip().splitlines()
    return {"app": "PCMieruUsb", "version": session.version, tool[0]: lines[0][:80] if code == 0 and lines else None}


def last4(serial):
    """What is told of a serial number, or None. The whole of a very short one is never told."""
    return serial[-4:] if serial and len(serial) > 4 else None


def erase_drive(session, drive, io, progress=lambda key, part=None: None, cancelled=lambda: False, agreed=()):
    """Erases the drive that scan() returned and gives back its pcm-erase/1 record.
    `agreed`: the entries of plan["confirm"] that the person ticked.

    The verdict is completed only when the drive reported success and reading it back agrees."""
    expected = drive["facts"]
    record = {"format": FORMAT, "at": session.stamp(), "clockTrusted": False, "tool": None,
              "drive": {"kind": expected.get("kind"), "connection": expected.get("connection"),
                        "media": expected.get("media"), "model": expected.get("model"),
                        "bytes": expected.get("bytes"), "serialLast4": last4(expected.get("serial"))},
              "method": None, "category": None, "attempts": [], "verify": {"result": "notDone"},
              "security": None, "notes": list(drive["plan"]["notes"]), "verdict": "refused", "reason": None}
    erasure = _Erasure(session, io, progress, cancelled)
    try:
        if drive["plan"]["refusals"] or not drive["plan"]["methods"]:
            raise Stop((drive["plan"]["refusals"] or ["noMethod"])[0])
        if set(drive["plan"]["confirm"]) - set(agreed):
            raise Stop("power")
        # Only what was shown on the confirmation screen may be done.
        shown = [one["id"] for one in drive["plan"]["methods"]]
        tried = []
        progress("erase.stage.preparing", None)
        erasure.facts, current = _same_drive(session, io, expected, agreed)
        record["tool"] = _tool_versions(session, io, erasure.facts["kind"])
        samples = erasure.samples()
        while True:
            left = [one for one in current["methods"] if one["id"] in shown and one["id"] not in tried]
            if not left:
                if not tried:
                    record["reason"] = "noMethod"
                break
            method = left[0]
            if cancelled():
                record["verdict"] = "cancelled"
                break
            tried.append(method["id"])
            erasure.unlock()
            erasure.attempt = {"method": method["id"], "commands": [], "response": None, "result": "unknown"}
            record["attempts"].append(erasure.attempt)
            record["notes"] = list(dict.fromkeys(record["notes"] + current["notes"]))
            result = erasure.attempt["result"] = erasure.perform(method["id"])
            if result == "success":
                _check(session, io, erasure, method, samples, record)
                break
            if result == "unknown":
                record["verdict"], record["reason"] = "incomplete", "stillRunning"
                break
            if result == "cancelled":
                record["verdict"] = "cancelled"
                break
            record["verdict"], record["reason"] = "failed", "methodFailed"
            if erasure.attempt.get("writeErrorBytes"):  # only overwriting, which is the last method
                record["reason"] = "writeError"
                break
            # The next one only after a failure, and only for the very same drive.
            erasure.facts, current = _same_drive(session, io, expected, agreed)
    except Stop as stop:
        if not record["attempts"]:
            record["verdict"] = "refused"
        record["reason"] = str(stop)
    except Exception:  # The read-only setting is restored and nothing is claimed. Device messages are not passed on.
        record["verdict"], record["reason"] = \
            ("incomplete", "stillRunning") if erasure.running else ("failed", "error")
    finally:
        if not erasure.lock():
            record["notes"].append("readOnlyNotRestored")
        record["security"] = erasure.security
        if erasure.security in ("enabled", "unknown"):
            record["notes"].append("passwordLeft")
    return record


def _check(session, io, erasure, method, samples, record):
    """What the drive reported as done is read back."""
    record["method"], record["category"] = method["id"], method["category"]
    record["verdict"], record["reason"] = "incomplete", None
    nodes = dict(_drives(session)).get(erasure.facts["name"])
    if nodes != erasure.facts["nodes"] or [session.read(f"/sys/class/block/{n}/dev") for n in nodes] \
            != erasure.facts["dev"].split(",") or sum(_bytes(session, n) for n in nodes) != erasure.facts["bytes"]:
        record["reason"] = "changed"
        return
    found = erasure.verify(samples)
    found["result"] = _judge_reading(method, found)
    record["verify"] = found
    if found["result"] in ("notZero", "unchanged"):
        record["verdict"], record["reason"] = "failed", found["result"]
    elif found["result"] != "erased":
        record["reason"] = found["result"]
    elif (hidden := plan.hidden_areas(erasure.facts)) is not False:
        record["reason"] = "hiddenAreas" if hidden else "hiddenUnknown"
    elif record["drive"]["kind"] == "nvme" and method["id"] in ("nvme-format", "overwrite") \
            and erasure.facts.get("unseenNamespaces") is not False:
        record["reason"] = "unseenNamespaces"
    elif erasure.security in ("enabled", "unknown"):
        record["reason"] = "passwordLeft"
    else:
        record["verdict"] = "completed"
