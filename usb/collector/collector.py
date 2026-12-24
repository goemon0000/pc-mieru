"""Read-only hardware collection for pcm-condition/1."""
import datetime as dt
import json
import math
import os
from pathlib import Path
import re
import subprocess
import time
import unicodedata

LIMIT = 2**53
COUNTER_MAX = 2**128 - 1
TIMEOUT = 12
HEALTH_FIELDS = (
    "temperatureC powerOnHours powerCycles unsafeShutdowns dataWrittenBytes "
    "dataReadBytes percentageUsed availableSparePercent availableSpareThresholdPercent "
    "criticalWarning mediaErrors smartPassed reallocatedSectors pendingSectors "
    "offlineUncorrectable crcErrors"
).split()


PORTABLE_CHASSIS = {"Laptop", "Notebook", "Portable", "Sub Notebook", "Convertible", "Detachable", "Tablet"}
CHASSIS = {**{name: "notebook" for name in PORTABLE_CHASSIS}, "Tablet": "tablet",
           "Desktop": "desktop", "Low Profile Desktop": "desktop", "Pizza Box": "desktop",
           "Space-saving": "desktop", "Tower": "desktop", "Mini Tower": "desktop",
           "All In One": "allInOne", "Mini PC": "mini", "Stick PC": "mini",
           "Main Server Chassis": "server", "Rack Mount Chassis": "server", "Blade": "server"}


# A text with a path in it can carry the name of a person or a PC.
PATHS = re.compile(r"(?i)(?<![a-z0-9])[a-z]:[\\/]|\\\\[^\\\s]|/(?:home|users|root|mnt|media)/")
# The end is a name, not a number: "i7-4770@3.40GHz" is a clock speed.
MAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")


class Unavailable(Exception):
    def __init__(self, status):
        self.status = status


def value(source, data=None, status="ok"):
    if status == "ok":
        return {"status": status, "value": data, "source": source}
    return {"status": status, "source": source}


def missing(source, status="unsupported"):
    return value(source, status=status)


def failure(exc):
    if isinstance(exc, Unavailable):
        return exc.status
    if isinstance(exc, PermissionError):
        return "denied"
    if isinstance(exc, FileNotFoundError):
        return "gone"
    return "error"


def field(source, read, convert=lambda x: x):
    try:
        result = convert(read())
        if result is None:
            return missing(source)
        return value(source, result)
    except (Unavailable, OSError, ValueError, TypeError, KeyError, IndexError, OverflowError) as exc:
        return missing(source, failure(exc))


def number(raw, low=0, high=LIMIT - 1):
    if raw is None:
        return None
    if isinstance(raw, bool) or not isinstance(raw, (int, str)):
        raise ValueError()
    n = int(raw)
    if not low <= n <= high:
        raise ValueError()
    return n


def big(raw, multiplier=1):
    n = number(raw, high=COUNTER_MAX)
    if n is None:
        return None
    # The importer reads counters as 128-bit numbers, after the conversion too.
    if n * multiplier > COUNTER_MAX:
        raise ValueError()
    return str(n * multiplier)


def temperature(raw):
    if raw is None:
        return None
    if isinstance(raw, bool):
        raise ValueError()
    n = float(raw)
    if not math.isfinite(n) or not -60 <= n <= 200:
        raise ValueError()
    return n


def run(args, accepted=lambda code: code == 0, binary=False, timeout=None, cancelled=lambda: False):
    """Never log command output, paths or command errors.

    timeout: seconds for a command that takes long on purpose. cancelled: asked twice a second; ends the command."""
    try:
        process = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                   env={**os.environ, "LC_ALL": "C"})
    except OSError as exc:
        raise Unavailable(failure(exc)) from None
    limit, reason = time.monotonic() + (TIMEOUT if timeout is None else timeout), None
    while True:
        try:
            stdout, stderr = process.communicate(timeout=max(0, min(0.5, limit - time.monotonic())))
            break
        except subprocess.TimeoutExpired:
            reason = "cancelled" if cancelled() else "timeout" if time.monotonic() >= limit else None
        if reason:
            # A command stuck on a failing drive may not die even when killed. Do
            # not wait for it (subprocess.run would); go on with the other parts.
            process.kill()
            process.stdout.close()
            process.stderr.close()
            raise Unavailable(reason)
    if not accepted(process.returncode):
        if b"Permission denied" in stderr or b"Operation not permitted" in stderr:
            raise Unavailable("denied")
        raise Unavailable("error")
    return stdout if binary else stdout.decode("utf-8", errors="strict")


def parse_dmi(text):
    records = {}
    current = None
    for line in text.splitlines():
        match = re.match(r"^Handle 0x[0-9a-fA-F]+, DMI type (\d+),", line)
        if match:
            current = {}
            records.setdefault(int(match[1]), []).append(current)
        elif current is not None and line.startswith("\t") and not line.startswith("\t\t"):
            key, sep, val = line.strip().partition(":")
            if sep:
                current[key] = val.strip()
    if not records:
        raise ValueError()
    return records


def json_object(text):
    result = json.loads(text)
    if not isinstance(result, dict):
        raise ValueError()
    return result


def parse_nvme_log(raw):
    # NVMe log page 02h, fixed offsets and little-endian 128-bit counters.
    if not isinstance(raw, bytes) or len(raw) != 512:
        raise ValueError()
    def counter(offset):
        return int.from_bytes(raw[offset:offset + 16], "little")
    kelvin = int.from_bytes(raw[1:3], "little")
    return {"critical_warning": raw[0], "temperature": kelvin - 273 if kelvin else None,
            "avail_spare": raw[3], "spare_thresh": raw[4], "percent_used": raw[5],
            "data_units_read": counter(32), "data_units_written": counter(48),
            "power_cycles": counter(112), "power_on_hours": counter(128),
            "unsafe_shutdowns": counter(144), "media_errors": counter(160)}


def nvme_health(data):
    result = {"kind": "nvme", **{k: missing("nvme") for k in HEALTH_FIELDS}}
    mappings = {
        "temperatureC": ("temperature", temperature),
        "powerOnHours": ("power_on_hours", big),
        "powerCycles": ("power_cycles", big),
        "unsafeShutdowns": ("unsafe_shutdowns", big),
        "dataWrittenBytes": ("data_units_written", lambda n: big(n, 512000)),
        "dataReadBytes": ("data_units_read", lambda n: big(n, 512000)),
        "percentageUsed": ("percent_used", lambda n: number(n, high=255)),
        "availableSparePercent": ("avail_spare", lambda n: number(n, high=100)),
        "availableSpareThresholdPercent": ("spare_thresh", lambda n: number(n, high=100)),
        "criticalWarning": ("critical_warning", lambda n: number(n, high=255)),
        "mediaErrors": ("media_errors", big),
    }
    for key, (raw, convert) in mappings.items():
        result[key] = field("nvme", lambda: data.get(raw), convert)
    return value("nvme", result)


def ata_health(data):
    result = {"kind": "ata", **{k: missing("ata") for k in HEALTH_FIELDS}}
    for key, path, convert in (
        ("temperatureC", ("temperature", "current"), temperature),
        ("powerOnHours", ("power_on_time", "hours"), big),
        ("powerCycles", ("power_cycle_count",), big),
        ("smartPassed", ("smart_status", "passed"),
         lambda x: x if type(x) is bool or x is None else int("invalid")),
    ):
        def read():
            node = data
            for name in path:
                if not isinstance(node, dict):
                    raise ValueError()
                node = node.get(name)
                if node is None:
                    break
            return node
        result[key] = field("ata", read, convert)
    table = data.get("ata_smart_attributes", {})
    table = table.get("table", []) if isinstance(table, dict) else None
    for attr, key in ((5, "reallocatedSectors"), (197, "pendingSectors"),
                      (198, "offlineUncorrectable"), (199, "crcErrors")):
        def read():
            if not isinstance(table, list):
                raise ValueError()
            for row in table:
                if isinstance(row, dict) and row.get("id") == attr:
                    raw = row.get("raw")
                    if not isinstance(raw, dict):
                        raise ValueError()
                    return raw.get("value")
            return None
        result[key] = field("ata", read, big)
    return value("ata", result)


def normalize(text):
    return "".join(c for c in unicodedata.normalize("NFKC", text).casefold() if c.isalnum())


def words(text):
    """The normalized words of a text, and every run of neighbouring words as one."""
    parts = [p for p in (normalize(p) for p in re.split(r"[\W_]+", unicodedata.normalize("NFKC", text))) if p]
    return {"".join(parts[i:j]) for i in range(len(parts)) for j in range(i + 1, len(parts) + 1)}


def identity_values(data):
    """Collect potential echoes only in memory, from explicit identifier keys."""
    if isinstance(data, dict):
        for key, val in data.items():
            if re.search(r"serial|uuid|wwn|eui|nguid|asset.tag|hostname|mac.address|unique.id|ssid",
                         key, re.I) and isinstance(val, (str, int)):
                yield str(val)
            yield from identity_values(val)
    elif isinstance(data, list):
        for item in data:
            yield from identity_values(item)


class Collector:
    def __init__(self, root=Path("/"), command=run, boot_disk=None):
        self.root = Path(root)
        self.command = command
        self.boot_disk = boot_disk
        self.identifiers = set()
        self.dmi = {}
        self.dmi_status = "unsupported"
        self.drives = []

    def path(self, path):
        return self.root / path.lstrip("/")

    def read(self, path):
        try:
            return self.path(path).read_text(encoding="utf-8").strip()
        except FileNotFoundError:
            raise Unavailable("unsupported") from None

    def optional(self, path):
        try:
            return self.read(path)
        except (OSError, Unavailable, ValueError):
            return None

    def entries(self, path, pattern="*"):
        directory = self.path(path)
        if not directory.is_dir():
            raise Unavailable("unsupported")
        return sorted(directory.glob(pattern))

    def text(self, raw):
        if raw is None or not raw.strip():
            return None
        text = raw.strip()
        if text.casefold() in {"unknown", "none", "not specified", "not provided",
                               "to be filled by o.e.m.", "default string", "n/a"}:
            return None
        # The same rules as the importer (SafeText), which counts UTF-16 units and
        # refuses the whole file for one such text.
        if (len(text.encode("utf-16-le")) > 256 or "\ufffd" in text
                or any(unicodedata.category(c) in ("Zl", "Zp") or unicodedata.category(c).startswith("C") for c in text)):
            raise ValueError()
        # A short identifier inside a longer word is a coincidence (F10, AB123);
        # as a word of its own it is the identifier.
        normalized, separate = normalize(text), words(text)
        if any((marker in separate if len(marker) < 5 else marker in normalized)
               for marker in self.identifiers):
            raise Unavailable("notCollected")
        if re.search(r"(?i)\b[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}\b|"
                     r"\b(?:[\da-f]{2}[:-]){5}[\da-f]{2}\b|"
                     r"\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:SN|S/N|serial)\s*[:=]",
                     text) or PATHS.search(text) or MAIL.search(text):
            raise Unavailable("notCollected")
        return text

    def remember(self, values):
        for raw in values:
            if raw is None:
                continue
            marker = normalize(str(raw))
            if len(set(marker)) > 1 and marker not in {"unknown", "none", "na", "defaultstring",
                                                      "notprovided", "notspecified", "tobefilledbyoem"}:
                self.identifiers.add(marker)

    def prepare(self):
        try:
            self.dmi = parse_dmi(self.command(["dmidecode"]))
            self.dmi_status = "ok"
            self.remember(identity_values([row for rows in self.dmi.values() for row in rows]))
        except (Unavailable, OSError, ValueError) as exc:
            self.dmi_status = failure(exc)
        self.remember(self.optional(p) for p in (
            "/proc/sys/kernel/hostname", "/etc/hostname", "/etc/machine-id",
            "/sys/class/dmi/id/product_serial", "/sys/class/dmi/id/product_uuid",
            "/sys/class/dmi/id/board_serial", "/sys/class/dmi/id/chassis_serial",
            "/sys/class/dmi/id/chassis_asset_tag", "/sys/class/dmi/id/board_asset_tag"))
        for base, names in (
            ("/sys/class/net", ("address",)),
            ("/sys/class/nvme", ("serial", "subsysnqn")),
            ("/sys/class/power_supply", ("serial_number",)),
            ("/sys/class/block", ("device/serial", "device/wwid", "wwid", "device/nguid",
                                  "device/eui", "device/cid")),
        ):
            try:
                for entry in self.entries(base):
                    self.remember(self.optional(f"{base}/{entry.name}/{name}") for name in names)
            except (Unavailable, OSError):
                pass
        # The serial number of drives whose health command fails or is never
        # sent. Not page 83: it also has the model, which would then be withheld.
        for page in self.path("/sys/class/block").glob("*/device/vpd_pg80"):
            try:
                raw = page.read_bytes()[4:]
            except OSError:
                continue
            self.remember([raw.decode("ascii", errors="ignore").strip(" \0")])
        try:
            self.drives = self.read_drives()
            self.storage_status = "ok"
        except (Unavailable, OSError, ValueError) as exc:
            self.storage_status = failure(exc)

    def dmi_one(self, kind, key):
        if self.dmi_status != "ok":
            raise Unavailable(self.dmi_status)
        return next(iter(self.dmi.get(kind, [])), {}).get(key)

    def system(self):
        result = {}
        for key, kind, raw in (
            ("manufacturer", 1, "Manufacturer"), ("product", 1, "Product Name"),
            ("boardManufacturer", 2, "Manufacturer"), ("boardProduct", 2, "Product Name"),
            ("biosVersion", 0, "Version"),
        ):
            result[key] = field("smbios", lambda: self.dmi_one(kind, raw), self.text)
        def chassis(raw):
            if raw is None:
                return None
            return CHASSIS.get(raw, "other")
        def bios_date(raw):
            if raw is None:
                return None
            for fmt in ("%m/%d/%Y", "%Y-%m-%d"):
                try:
                    return dt.datetime.strptime(raw, fmt).date().isoformat()
                except ValueError:
                    pass
            raise ValueError()
        result["chassis"] = field("smbios", lambda: self.dmi_one(3, "Type"), chassis)
        result["biosDate"] = field("smbios", lambda: self.dmi_one(0, "Release Date"), bios_date)
        def secure_boot():
            data = self.path("/sys/firmware/efi/efivars/SecureBoot-8be4df61-93ca-11d2-aa0d-00e098032b8c")
            if not data.exists():
                return None
            raw = data.read_bytes()
            if len(raw) != 5 or raw[4] not in (0, 1):
                raise ValueError()
            return bool(raw[4])
        result["secureBoot"] = field("efivars", secure_boot)
        result["tpmVersion"] = field("sysfs", lambda: self.read("/sys/class/tpm/tpm0/tpm_version_major"),
                                     lambda s: {"1": "1.2", "2": "2.0"}.get(s))
        return result

    def cpu(self):
        def info():
            for line in self.read("/proc/cpuinfo").splitlines():
                key, _, val = line.partition(":")
                if key.strip() == "model name":
                    return val.strip()
            return None
        def topology():
            entries = self.entries("/sys/devices/system/cpu", "cpu[0-9]*")
            return [p for p in entries if re.fullmatch(r"cpu\d+", p.name)]
        def cores():
            return len({(self.read(f"/sys/devices/system/cpu/{p.name}/topology/physical_package_id"),
                         self.read(f"/sys/devices/system/cpu/{p.name}/topology/core_id"))
                        for p in topology()}) or None
        def max_clock():
            clocks = [number(self.read(f"/sys/devices/system/cpu/{p.name}/cpufreq/cpuinfo_max_freq"))
                      for p in topology()]
            return max(clocks) // 1000 if clocks else None
        return {"name": field("cpuinfo", info, self.text),
                "cores": field("sysfs", cores),
                "threads": field("sysfs", lambda: len(topology()) or None),
                "maxClockMhz": field("sysfs", max_clock)}

    def memory(self):
        def size(raw):
            if raw is None or raw in ("Unknown", "No Module Installed"):
                return None
            match = re.fullmatch(r"(\d+) (KB|MB|GB|TB)", raw)
            if not match:
                raise ValueError()
            return number(int(match[1]) * 1024**({"KB": 1, "MB": 2, "GB": 3, "TB": 4}[match[2]]))
        def speed(raw):
            if raw in (None, "Unknown"):
                return None
            match = re.fullmatch(r"(\d+) MT/s", raw)
            if not match:
                return None
            return number(match[1])
        def kind(raw):
            # The firmware does not say, or dmidecode does not know the number.
            # "other" would claim a type outside the list.
            if raw in (None, "", "Unknown", "<OUT OF SPEC>"):
                return None
            return raw.lower() if raw.lower() in {"ddr3", "ddr4", "ddr5", "lpddr4", "lpddr5"} else "other"
        def modules():
            if self.dmi_status != "ok":
                raise Unavailable(self.dmi_status)
            if 17 not in self.dmi:
                raise Unavailable("unsupported")
            return [
                {"slot": field("smbios", lambda: row.get("Locator"), self.text),
                 "capacityBytes": field("smbios", lambda: row.get("Size"), size),
                 "type": field("smbios", lambda: row.get("Type"), kind),
                 "speedMtPerSec": field("smbios", lambda: row.get("Configured Memory Speed", row.get("Speed")), speed),
                 "manufacturer": field("smbios", lambda: row.get("Manufacturer"), self.text),
                 "partNumber": field("smbios", lambda: row.get("Part Number"), self.text)}
                for row in self.dmi[17] if row.get("Size") != "No Module Installed"
            ]
        mods = field("smbios", modules, bounded)
        def total():
            if mods["status"] == "ok" and mods["value"]:
                return number(sum(m["capacityBytes"]["value"] for m in mods["value"]))
            raise Unavailable(mods["status"] if mods["status"] != "ok" else "unsupported")
        def slots():
            if self.dmi_status != "ok":
                raise Unavailable(self.dmi_status)
            arrays = [r for r in self.dmi.get(16, []) if r.get("Use") == "System Memory"]
            return number(sum(number(r["Number Of Devices"]) for r in arrays)) if arrays else None
        return {"totalBytes": field("smbios", total), "slotsTotal": field("smbios", slots), "modules": mods}

    def storage_devices(self):
        return [sorted(entry.name for entry in self.path(path).glob("*"))
                for path in ("/sys/class/block", "/sys/class/nvme", "/sys/bus/pci/devices")]

    def read_drives(self):
        # The list is made from several looks at sysfs. A drive that appears in
        # between would be in none of them, so look again until nothing moved.
        for _ in range(3):
            before = self.storage_devices()
            drives = self.list_drives()
            if self.storage_devices() == before:
                return drives
        raise Unavailable("error")

    def list_drives(self):
        drives = []
        for entry in self.entries("/sys/class/block"):
            name = entry.name
            path = entry.resolve()
            if (name == self.boot_disk or (entry / "partition").exists()
                    or re.fullmatch(r"(?:dm-|loop|zram|ram|md|sr|fd|nbd|rbd)\d+|mmcblk\d+(?:boot\d+|rpmb)", name)):
                continue
            if "virtual" in path.parts or any(re.fullmatch(r"usb\d+|session\d+|rport-.*", p) for p in path.parts):
                continue
            base = f"/sys/class/block/{name}"
            removable = self.optional(base + "/removable")
            if removable == "1":
                continue
            # A card in a PCI reader reports removable=0. Its type is the only sign.
            if name.startswith("mmcblk") and self.optional(base + "/device/type") in ("SD", "SDcombo"):
                continue
            # Read health only for known local transports. Keep other whole
            # disks in the inventory even when there is no safe SMART query.
            pci = any(re.fullmatch(r"pci[0-9a-f]{4}:[0-9a-f]{2}", p) for p in path.parts)
            if re.fullmatch(r"nvme\d+n\d+", name):
                transport = self.optional(base + "/device/transport")
                if transport in ("tcp", "rdma", "fc", "loop"):
                    continue
                kind = "nvme" if pci and transport in (None, "pcie") else "other"
            elif pci and re.fullmatch(r"sd[a-z]+", name) and any(re.fullmatch(r"ata\d+", p) for p in path.parts):
                kind = "ata"
            elif re.fullmatch(r"mmcblk\d+", name) and self.optional(base + "/device/type") == "MMC":
                kind = "emmc"
            else:
                kind = "other"
            # If the removability flag cannot be read, preserve the row but
            # avoid issuing a device-specific health command.
            if removable != "0":
                kind = "other"
            data = {}
            status = "unsupported"
            if kind in ("nvme", "ata"):
                try:
                    args = ["nvme", "smart-log", "--raw-binary", f"/dev/{name}"] if kind == "nvme" else [
                        "smartctl", "-a", "-j", "-d", "sat", f"/dev/{name}"]
                    if kind == "ata":
                        data = json_object(self.command(args, lambda code: code >= 0 and code & 7 == 0))
                    else:
                        data = parse_nvme_log(self.command(args, binary=True))
                    status = "ok"
                    self.remember(identity_values(data))
                except (Unavailable, OSError, ValueError) as exc:
                    status = failure(exc)
            drives.append((name, kind, data, status))
        # The AHCI driver exposes this count for NVMe devices hidden by Intel
        # RST remapping. Their actual hardware attributes are not accessible.
        for controller in self.path("/sys/bus/pci/devices").glob("*"):
            attribute = controller / "remapped_nvme"
            if attribute.exists():
                count = number(attribute.read_text().strip(), high=64)
                if len(drives) + count > 64:
                    raise ValueError()
                drives.extend((None, "raid", {}, "notCollected") for _ in range(count))
        drives.extend((None, kind, {}, "notCollected") for kind in self.unread_storage())
        return bounded(drives)

    def unread_storage(self):
        """Storage hardware that is there but shows no drive. A row each, so that a
        drive that could not be seen is never counted as "no drive"."""
        blocks = [entry.resolve() for entry in self.path("/sys/class/block").glob("*")]
        def has_drive(device):
            return any(device in block.parents for block in blocks)
        covered = set()
        # A failed NVMe drive: its controller answers, but it has no namespace.
        for controller in sorted(self.path("/sys/class/nvme").glob("nvme*")):
            if self.optional(f"/sys/class/nvme/{controller.name}/transport") not in (None, "pcie"):
                continue
            pci = (controller / "device").resolve()
            covered.add(pci)
            # With native multipath the namespaces hang below the subsystem.
            namespaces = [entry.name for entry in controller.resolve().glob("nvme*n*")]
            if not namespaces and not has_drive(pci):
                yield "hiddenNvme"
        for controller in sorted(self.path("/sys/bus/pci/devices").glob("*")):
            device = controller.resolve()
            # Mass storage (class 01). Without a driver nothing behind it can be
            # seen. A controller with a driver and no drive is simply empty,
            # except an NVMe controller, which is a drive itself.
            code = self.optional(f"/sys/bus/pci/devices/{controller.name}/class")
            if not code or not code.startswith("0x01") or device in covered or has_drive(device):
                continue
            if code.startswith("0x0108"):
                yield "hiddenNvme"
            elif not (controller / "driver").exists():
                yield "hidden"

    def storage(self):
        if self.storage_status != "ok":
            return missing("sysfs", self.storage_status)
        result = []
        for index, (name, kind, data, status) in enumerate(self.drives):
            if kind in ("raid", "hidden", "hiddenNvme"):
                result.append({
                    "index": index,
                    "bus": missing("sysfs", "notCollected") if kind == "hidden"
                    else value("sysfs", "raid" if kind == "raid" else "nvme"),
                    **{key: missing("sysfs", "notCollected") for key in
                       ("model", "firmware", "mediaType", "capacityBytes", "health")},
                })
                continue
            base = f"/sys/class/block/{name}"
            def read(sub):
                return self.read(f"{base}/{sub}")
            if kind in ("emmc", "other"):
                health = missing("sysfs")
            else:
                health = missing(kind, status) if status != "ok" else (
                    nvme_health(data) if kind == "nvme" else ata_health(data))
            def media():
                if kind == "emmc":
                    return "emmc"
                return {"0": "ssd", "1": "hdd"}[read("queue/rotational")]
            # The SCSI layer cuts SATA names to 16 and versions to 4 characters.
            # Take the full ones from the drive when it answered.
            full = data if kind == "ata" else {}
            result.append({
                "index": index,
                "model": field("ata" if full.get("model_name") else "sysfs", lambda: full.get("model_name")
                               or read("device/name" if kind == "emmc" else "device/model"), self.text),
                "firmware": field("ata" if full.get("firmware_version") else "sysfs", lambda: full.get("firmware_version")
                                  or read("device/firmware_rev" if kind == "nvme" else "device/rev"), self.text),
                "bus": value("sysfs", "sata" if kind == "ata" else kind),
                "mediaType": field("sysfs", media),
                "capacityBytes": field("sysfs", lambda: number(number(read("size"), low=1) * 512)),
                "health": health,
            })
        return value("sysfs", result)

    def battery(self):
        batteries = []
        unread = None
        def attribute(path):
            """None only when the system has no such attribute; a failed reading is an error."""
            return self.read(path) if self.path(path).exists() else None
        for entry in self.entries("/sys/class/power_supply"):
            base = f"/sys/class/power_supply/{entry.name}"
            if self.read(base + "/type") != "Battery":
                continue
            try:
                if attribute(base + "/scope") == "Device" or attribute(base + "/present") == "0":
                    continue
            except (Unavailable, OSError, ValueError) as exc:
                unread = failure(exc)
                continue
            batteries.append(base)
        def known():
            # With one battery unread, no figure stands for the batteries of this PC.
            if unread:
                raise Unavailable(unread)
            return batteries
        def present():
            # A portable PC (or one that does not say what it is) without a
            # battery here may have one that this system has no driver for.
            chassis = self.dmi.get(3, [{}])[0].get("Type")
            if batteries or known():
                return True
            return None if chassis in PORTABLE_CHASSIS or chassis not in CHASSIS else False
        def energy(suffix):
            if not known():
                return None
            total = 0
            for base in batteries:
                direct = self.optional(base + "/energy_" + suffix)
                if direct is not None:
                    part = number(direct)
                else:
                    charge = number(self.read(base + "/charge_" + suffix))
                    voltage = number(self.read(base + "/voltage_min_design"))
                    if not voltage:
                        raise ValueError()
                    part = charge * voltage // 1_000_000
                # Zero is how a battery that does not report it appears. One
                # such battery leaves the total unknown rather than too small.
                if not part:
                    return None
                total += part
            return number(total // 1000)
        def cycles():
            # Zero: the battery has no cycle counter.
            return number(self.read(batteries[0] + "/cycle_count")) or None if len(known()) == 1 else None
        def chemistry():
            if not known():
                return None
            names = {self.read(base + "/technology") for base in batteries}
            return self.text(next(iter(names))) if len(names) == 1 else None
        return {"present": field("sysfs", present),
                "designMwh": field("sysfs", lambda: energy("full_design")),
                "fullMwh": field("sysfs", lambda: energy("full")),
                "cycleCount": field("sysfs", cycles), "chemistry": field("sysfs", chemistry)}

    def gpus(self):
        result = []
        vendors, models = {}, {}
        vendor_id = None
        try:
            for line in self.read("/usr/share/misc/pci.ids").splitlines():
                vendor = re.fullmatch(r"([0-9a-f]{4})  (.+)", line)
                device = re.fullmatch(r"\t([0-9a-f]{4})  (.+)", line)
                if vendor:
                    vendor_id = vendor[1]
                    vendors[vendor_id] = vendor[2]
                elif device and vendor_id:
                    models[vendor_id + ":" + device[1]] = device[2]
        except (Unavailable, OSError, ValueError):
            pass
        for entry in self.entries("/sys/bus/pci/devices"):
            base = f"/sys/bus/pci/devices/{entry.name}"
            if not self.read(base + "/class").startswith("0x03"):
                continue
            def pci_id():
                vendor, device = (self.read(base + "/" + key) for key in ("vendor", "device"))
                if not all(re.fullmatch(r"0x[0-9a-fA-F]{4}", s) for s in (vendor, device)):
                    raise ValueError()
                return vendor[2:].lower() + ":" + device[2:].lower()
            result.append({"name": field("pci", lambda: models.get(pci_id()), self.text),
                           "vendor": field("pci", lambda: vendors.get(pci_id().split(":")[0]), self.text),
                           "pciId": field("pci", pci_id),
                           "dedicatedBytes": field("sysfs", lambda: self.read(base + "/mem_info_vram_total"), number)})
        return bounded(result)

    def displays(self):
        result = []
        undecided = False
        for entry in self.entries("/sys/class/drm", "card*-*"):
            base = f"/sys/class/drm/{entry.name}"
            status = self.read(base + "/status")
            if status != "connected":
                # "unknown": the connector (often an analog one) cannot tell.
                undecided |= status != "disconnected"
                continue
            def mode():
                raw = self.read(base + "/modes").splitlines()
                if not raw:
                    return None
                match = re.fullmatch(r"(\d+)x(\d+)", raw[0])
                if not match:
                    raise ValueError()
                return match.groups()
            def diagonal():
                edid = (entry / "edid").read_bytes()
                if len(edid) < 128 or edid[:8] != b"\x00\xff\xff\xff\xff\xff\xff\x00" or sum(edid[:128]) % 256:
                    raise ValueError()
                if not edid[21] or not edid[22]:
                    return None
                return round(math.hypot(edid[21], edid[22]) / 2.54, 1)
            result.append({"widthPx": field("sysfs", lambda: number(mode()[0]) if mode() else None),
                           "heightPx": field("sysfs", lambda: number(mode()[1]) if mode() else None),
                           "diagonalInches": field("edid", diagonal),
                           "internal": missing("sysfs") if re.match(r"card\d+-Unknown-", entry.name)
                           else value("sysfs", bool(re.match(r"card\d+-(eDP|LVDS|DSI)-", entry.name)))})
        if undecided and not result:
            raise Unavailable("unsupported")  # Not "no display".
        return bounded(result)

    def network(self):
        result = []
        devices = []
        for entry in self.entries("/sys/class/net"):
            if "virtual" in entry.resolve().parts or not (entry / "device").exists():
                continue
            devices.append(entry.resolve())
            kind = "wifi" if (entry / "wireless").exists() or (entry / "phy80211").exists() else "ethernet"
            result.append({"kind": value("sysfs", kind),
                           "linkSpeedBitsPerSec": missing("sysfs", "notCollected"),
                           "wifiStandard": missing("sysfs")})
        # Network adapters without an interface here, usually because this USB
        # has no driver or firmware for them. They are there, only unread.
        for controller in sorted(self.path("/sys/bus/pci/devices").glob("*")):
            code = self.optional(f"/sys/bus/pci/devices/{controller.name}/class")
            if not code or not code.startswith("0x02") or any(controller.resolve() in d.parents for d in devices):
                continue
            result.append({"kind": value("sysfs", "ethernet") if code.startswith("0x0200") else missing("sysfs", "notCollected"),
                           "linkSpeedBitsPerSec": missing("sysfs", "notCollected"),
                           "wifiStandard": missing("sysfs")})
        for _ in self.path("/sys/class/bluetooth").glob("hci[0-9]*"):
            result.append({"kind": value("sysfs", "bluetooth"),
                           "linkSpeedBitsPerSec": missing("sysfs"),
                           "wifiStandard": missing("sysfs")})
        return bounded(result)

    def thermal(self):
        result = []
        indexes = {}
        for entry in self.entries("/sys/class/hwmon"):
            name = self.optional(f"/sys/class/hwmon/{entry.name}/name")
            part = {"coretemp": "cpu", "k10temp": "cpu", "zenpower": "cpu",
                    "amdgpu": "gpu", "nouveau": "gpu", "acpitz": "board"}.get(name)
            if not part:
                continue
            index = indexes.get(part, 0)
            indexes[part] = index + 1
            result.append({"part": part, "index": index,
                           "celsius": field("hwmon", lambda: temperature(
                               float(self.read(f"/sys/class/hwmon/{entry.name}/temp1_input")) / 1000))})
        for drive in self.storage().get("value", []):
            health = drive["health"]
            result.append({"part": "storage", "index": drive["index"],
                           "celsius": health["value"]["temperatureC"] if health["status"] == "ok"
                           else missing(health["source"], health["status"])})
        return bounded(result)

    def collect(self, now=None, progress=lambda _: None):
        now = now or dt.datetime.now(dt.timezone.utc)
        now = now.astimezone(dt.timezone.utc)
        progress("Reading drive health")
        self.prepare()
        progress("Reading system, CPU and memory")
        result = {"format": "pcm-condition/1",
                  "producer": {"app": "PCMieruUsb",
                               "version": Path(__file__).with_name("VERSION").read_text(encoding="ascii").strip(),
                               "environment": "usbLive"},
                  "measuredAtUtc": now.strftime("%Y-%m-%dT%H:%M:%SZ"),
                  "clockTrusted": False,
                  "system": self.system(), "cpu": self.cpu(), "memory": self.memory()}
        progress("Reading graphics, storage, battery and sensors")
        result.update(gpus=field("pci", self.gpus), storage=self.storage(),
                      battery=field("sysfs", self.battery), displays=field("sysfs", self.displays),
                      network=field("sysfs", self.network), thermal=field("hwmon", self.thermal),
                      os={k: missing("none") for k in ("name", "edition", "displayVersion")}, checks=[])
        return result


def bounded(items):
    if len(items) > 64:
        raise ValueError()
    return items


def serialize(document):
    payload = json.dumps(document, ensure_ascii=False, allow_nan=False, indent=2).encode("utf-8") + b"\n"
    if len(payload) > 256 * 1024:
        raise ValueError()
    return payload


# Label, unit and the kind of drive that has the reading (None: every kind).
HEALTH_LABELS = {
    "powerOnHours": ("power-on hours", "", None), "powerCycles": ("power cycles", "", None),
    "temperatureC": ("temperature", " C", None),
    "dataWrittenBytes": ("written", "bytes", None), "dataReadBytes": ("read", "bytes", None),
    "criticalWarning": ("warning code", "", "nvme"), "percentageUsed": ("wear estimate", "%", "nvme"),
    "availableSparePercent": ("spare", "%", "nvme"), "availableSpareThresholdPercent": ("spare threshold", "%", "nvme"),
    "mediaErrors": ("media errors", "", "nvme"), "unsafeShutdowns": ("unsafe shutdowns", "", "nvme"),
    "smartPassed": ("SMART self-assessment", "", "ata"), "reallocatedSectors": ("reallocated sectors", "", "ata"),
    "pendingSectors": ("pending sectors", "", "ata"), "offlineUncorrectable": ("uncorrectable sectors", "", "ata"),
    "crcErrors": ("CRC errors", "", "ata"),
}


def readable_bytes(value, binary=False):
    number, base = int(value), 1024 if binary else 1000
    for power, unit in ((4, "TB"), (3, "GB"), (2, "MB")):
        if number >= base ** power:
            return f"{number / base ** power:.4g} {unit}" if number < base ** 5 else f"{number} B"
    return f"{number} B"


def summary(document):
    """Show measurement status and device-reported warnings; no raw input text."""
    def show(wrapped, text=str):
        return text(wrapped["value"]) if wrapped["status"] == "ok" else "not measured (" + wrapped["status"] + ")"
    lines = ["PCMieru USB measurement",
             "Clock (PC clock, time zone unknown): " + document["measuredAtUtc"].removesuffix("Z").replace("T", " "),
             "System: " + show(document["system"]["product"]),
             "CPU: " + show(document["cpu"]["name"]),
             "Secure Boot: " + show(document["system"]["secureBoot"], lambda on: "on" if on else "off"),
             "CPU cores: " + show(document["cpu"]["cores"]),
             "CPU threads: " + show(document["cpu"]["threads"]),
             "Memory: " + show(document["memory"]["totalBytes"], lambda n: readable_bytes(n, True))]
    storage = document["storage"]
    if storage["status"] != "ok":
        lines.append("Storage: " + show(storage))
    else:
        drives = storage["value"]
        lines.append(f"Internal drives: {len(drives)}" if drives else "Internal drives: none found")
        hidden = sum(drive["bus"].get("value") == "raid" for drive in drives)
        if hidden:
            lines.append(f"{hidden} drive(s) hidden by the firmware RAID mode")
        unread = sum(all(drive[key]["status"] == "notCollected" for key in ("model", "capacityBytes", "health"))
                     and drive["bus"].get("value") != "raid" for drive in drives)
        if unread:
            lines.append(f"{unread} drive(s) or storage controller(s) found but not readable")
        for drive in storage["value"]:
            lines.append(f"Drive {drive['index'] + 1}: {show(drive['model'])}, {show(drive['capacityBytes'], readable_bytes)}")
            health = drive["health"]
            if health["status"] != "ok":
                lines.append("  SMART: " + show(health))
                continue
            h = health["value"]
            readings, missing = [], []
            for key, (label, unit, kind) in HEALTH_LABELS.items():
                if h[key]["status"] == "ok":
                    value = h[key]["value"]
                    readings.append(label + " " + ("passed" if value is True else "failed" if value is False
                                                   else readable_bytes(value) if unit == "bytes" else f"{value}{unit}"))
                elif kind in (None, h["kind"]):
                    # A reading this kind of drive does not have is not listed as missing.
                    missing.append(label)
            lines.extend("  " + ", ".join(readings[i:i + 5]) for i in range(0, len(readings), 5))
            if missing:
                lines.append("  not measured: " + ", ".join(missing))
            def reported(key, condition):
                return h[key]["status"] == "ok" and condition(h[key]["value"])
            warning = (reported("criticalWarning", lambda n: n != 0)
                       or reported("percentageUsed", lambda n: n >= 100)
                       or reported("mediaErrors", lambda n: int(n) > 0)
                       or reported("smartPassed", lambda n: not n)
                       or any(reported(k, lambda n: int(n) > 0) for k in
                              ("reallocatedSectors", "pendingSectors", "offlineUncorrectable"))
                       or (h["availableSparePercent"]["status"] == h["availableSpareThresholdPercent"]["status"] == "ok"
                           and h["availableSparePercent"]["value"] < h["availableSpareThresholdPercent"]["value"]))
            if warning:
                lines.append("  Device reported warning values")
    battery = document["battery"]
    if battery["status"] == "ok":
        b = battery["value"]
        if b["present"]["status"] == "ok" and not b["present"]["value"]:
            lines.append("Battery: none")
        elif b["present"]["status"] != "ok":
            lines.append("Battery: " + show(b["present"]))
        else:
            def capacity(mwh):
                return f"{mwh / 1000:.4g} Wh"
            lines.append("Battery: design " + show(b["designMwh"], capacity) + ", full charge " + show(b["fullMwh"], capacity)
                         + ", charge cycles " + show(b["cycleCount"]))
    else:
        lines.append("Battery: " + show(battery))
    lines.append("Reported measurements do not guarantee future operation.")
    return "\n".join(lines)
