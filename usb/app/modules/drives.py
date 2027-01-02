"""Read-only check of the drives inside this PC: a spread of samples, or the whole surface.

A drive is only ever opened with O_RDONLY. Each drive is read on a daemon thread, because a read from a
dying drive can block for minutes and cannot be interrupted."""
import concurrent.futures
import errno
import mmap
import os
import statistics
import sys
import threading

from pages import JobPage, next_steps
from session import collector
from ui import Label, Page, Row

KEY, KIND, AUTO = "drives", "storage", True
# In "all checks" the drives are read while these run. Reading leaves the CPU and the memory almost untouched.
BESIDE = ("cpu", "memory")

SEGMENT = 16 * 1024**2
SEGMENTS = 201  # odd, so the middle of the drive is one of them
WIDE_SEGMENTS = 16385  # beside other checks: 256 GB of a drive, and few enough places to keep in memory
CHUNK = 1024**2
PIECE = 4096  # a failed chunk is read again in these, to say where it failed
QUICK_SECONDS = 60
STALL_SECONDS = 30
CANCEL_SECONDS = 3
SLOW_READ_SECONDS = 1.0
# A segment is far too slow below FLOOR MB/s, or below SLOW and a fifth of the drive's own median.
# The second rule alone would flag an SSD, where never written places read many times faster.
FLOOR_MB, SLOW_MB, SLOW_PART = 5, 50, 5
MAX_ERRORS = 50
LISTED = 32  # places of errors and slow reads kept in the record
BUCKETS = 200  # speeds of a full read are averaged into this many

MEDIA_ERRORS = {errno.EIO, errno.ENODATA, errno.EILSEQ, errno.ETIMEDOUT, getattr(errno, "EREMOTEIO", 121)}
GONE_ERRORS = {errno.ENODEV, errno.ENXIO}
COUNTERS = ("reallocatedSectors", "pendingSectors", "offlineUncorrectable", "crcErrors", "mediaErrors",
            "errorLogEntries")
# The counters that mean places on the drive are being lost, not a cable or a refused command.
LOSING = ("reallocatedSectors", "pendingSectors", "offlineUncorrectable", "mediaErrors")
NAMING = threading.Lock()


class Drive:
    """The one place that opens a drive."""

    def __init__(self, path):
        flags = os.O_RDONLY | getattr(os, "O_BINARY", 0)
        self.fd, self.direct = None, False
        if hasattr(os, "O_DIRECT") and hasattr(os, "preadv"):
            try:
                self.fd, self.direct = os.open(path, flags | os.O_DIRECT), True
            except OSError:
                pass
        if self.fd is None:
            self.fd = os.open(path, flags)
        self.buffer = mmap.mmap(-1, CHUNK)  # page aligned, as O_DIRECT needs

    def read(self, offset, length):
        """The number of bytes read. The bytes themselves are not looked at."""
        if not hasattr(os, "preadv"):
            os.lseek(self.fd, offset, os.SEEK_SET)
            return len(os.read(self.fd, length))
        if not self.direct:
            os.posix_fadvise(self.fd, offset, length, os.POSIX_FADV_DONTNEED)
        with memoryview(self.buffer) as view:
            return os.preadv(self.fd, [view[:length]], offset)

    def close(self):
        os.close(self.fd)


def spread(count):
    """0 to count-1, ordered so that any beginning of the list covers the whole drive."""
    order = dict.fromkeys(i for i in (0, count - 1, count // 2) if 0 <= i < count)
    step = count
    while step > 1:
        step = (step + 1) // 2
        order.update(dict.fromkeys(range(0, count, step)))
    return list(order)


def plan(size, full, align, segments):
    """(start, end) of the segments, in the order to read them."""
    tiles = -(-size // SEGMENT)
    if full or tiles <= segments:
        found = [(i * SEGMENT, min(size, (i + 1) * SEGMENT)) for i in range(tiles)]
    else:
        starts = [(size - SEGMENT) * i // (segments - 1) // align * align for i in range(segments)]
        found = [(start, start + SEGMENT) for start in starts[:-1]] + [(starts[-1], size)]
    return found if full else [found[i] for i in spread(len(found))]


class Scan:
    """One drive being read. The thread fills the fields; the caller only reads them.

    others: an Event that is set when the checks beside this one have ended. Until then there is time to read."""

    def __init__(self, session, path, size, block, full, others=None):
        self.session, self.path, self.block, self.full, self.others = session, path, block, full, others
        self.segments = plan(size, full, max(PIECE, block), WIDE_SEGMENTS if others else SEGMENTS)
        self.total = sum(end - start for start, end in self.segments)
        self.stop, self.done = threading.Event(), threading.Event()
        self.started = self.beat = session.clock()
        self.bytes, self.direct, self.max_seconds = 0, False, 0.0
        self.speeds, self.errors, self.slow_reads = [], 0, 0
        self.error_lbas, self.slow_lbas = [], []
        self.stopped_by, self.problem, self.reread = None, None, 0
        threading.Thread(target=self.work, daemon=True).start()

    def work(self):
        drive = None
        try:
            drive = Drive(self.path)
            self.direct = drive.direct
            try:  # A sleeping disk takes seconds to spin up. That is not a slow place.
                drive.read(0, min(PIECE, self.total))
            except OSError:
                pass
            for start, end in self.segments:
                if self.stop.is_set() or self.stopped_by:
                    break
                if (not self.full and self.bytes and (self.others is None or self.others.is_set())
                        and self.session.clock() - self.started >= QUICK_SECONDS):
                    self.stopped_by = "timeLimit"
                    break
                self.segment(drive, start, end)
            if self.others:
                self.read_slow_again(drive)
        except OSError as exc:
            self.problem = "gone" if exc.errno in GONE_ERRORS else "readFailed" if drive else "openFailed"
        except Exception:
            self.problem = "readFailed"
        finally:
            if drive:
                drive.close()
            self.done.set()

    def segment(self, drive, start, end, again=False):
        spent, clean = 0.0, True
        for offset in range(start, end, CHUNK):
            if self.stop.is_set() or self.stopped_by and not again:
                return
            length = min(CHUNK, end - offset)
            seconds, good = self.read(drive, offset, length)
            spent += seconds
            if not good:
                clean = False
                self.narrow(drive, offset, length)
            self.bytes += length
        if clean:
            # A clock that did not move gives no speed, and must not divide by zero.
            self.speeds.append((start, end - start, spent))

    def read_slow_again(self, drive):
        """A place that was slow beside other checks counts only if it is slow on a quiet PC too."""
        slow = {lba * self.block for lba in speed_values(self.speeds, self.block)["slowSegmentLbas"]}
        if not slow or self.stopped_by == "tooManyErrors":
            return
        while not self.others.is_set() and not self.stop.is_set():
            self.beat = self.session.clock()
            self.session.sleep(0.2)
        began, read = self.session.clock(), self.bytes
        for start, end in [s for s in self.segments if s[0] in slow]:
            if self.stop.is_set() or self.stopped_by == "tooManyErrors" or self.session.clock() - began >= QUICK_SECONDS:
                break
            kept = self.speeds
            self.speeds = [s for s in kept if s[0] != start]
            self.segment(drive, start, end, again=True)
            if self.stop.is_set():  # not read to its end
                self.speeds = kept
                break
            self.reread += 1
        self.bytes = read

    def read(self, drive, offset, length):
        """(seconds, whether everything came). Only an error of the medium is caught."""
        self.beat = before = self.session.clock()
        try:
            good = drive.read(offset, length) == length
        except OSError as exc:
            if exc.errno not in MEDIA_ERRORS:
                raise
            good = False
        self.beat = self.session.clock()
        seconds = self.beat - before
        self.max_seconds = max(self.max_seconds, seconds)
        if seconds >= SLOW_READ_SECONDS:
            self.slow_reads += 1
            if len(self.slow_lbas) < LISTED:
                self.slow_lbas.append(offset // self.block)
        return seconds, good

    def narrow(self, drive, offset, length):
        found = self.errors
        size = max(PIECE, self.block)
        for at in range(offset, offset + length, size):
            if self.stop.is_set():
                return
            if not self.read(drive, at, min(size, offset + length - at))[1]:
                self.bad(at)
                if self.errors >= MAX_ERRORS:
                    self.stopped_by = "tooManyErrors"
                    return
        if self.errors == found:  # It failed once and then read: still an error that the drive gave.
            self.bad(offset)

    def bad(self, offset):
        self.errors += 1
        if len(self.error_lbas) < LISTED:
            self.error_lbas.append(offset // self.block)


def speed_values(speeds, block):
    """The speed figures of the segments read, in the order of the drive."""
    timed = sorted((start, length, seconds) for start, length, seconds in speeds if seconds > 0)
    each = [length / seconds / 1e6 for _, length, seconds in timed]
    median = statistics.median(each) if each else None
    slow = [start // block for (start, _, _), mb in zip(timed, each)
            if mb < FLOOR_MB or len(each) >= 4 and mb < min(SLOW_MB, median / SLOW_PART)]
    width = -(-len(timed) // BUCKETS) if len(timed) > SEGMENTS else 1
    series = []
    for at in range(0, len(timed), width or 1):
        part = timed[at:at + width]
        series.append([part[0][0] // block,
                       round(sum(p[1] for p in part) / sum(p[2] for p in part) / 1e6, 1)])
    return {"medianMbPerSec": round(median, 1) if each else None,
            "minMbPerSec": round(min(each), 1) if each else None,
            "slowSegments": len(slow), "slowSegmentLbas": slow[:LISTED], "speedByLba": series}


def smart(session, name, bus):
    """(the main counters or None, reason, what smartctl said)."""
    if bus not in ("sata", "nvme"):
        return None, "noSmart", {}
    args = ["smartctl", "-a", "-j"] + (["-d", "sat"] if bus == "sata" else []) + [f"/dev/{name}"]
    try:
        data = collector.json_object(session.command(args, lambda code: code >= 0 and code & 7 == 0))
    except (collector.Unavailable, OSError, ValueError):
        return None, "commandFailed", {}

    def part(node, *keys):
        for key in keys:
            node = node.get(key) if isinstance(node, dict) else None
        return node

    if bus == "nvme":
        log = data.get("nvme_smart_health_information_log")
        health = collector.nvme_health(log if isinstance(log, dict) else {})["value"]
        entries = part(log, "num_err_log_entries")
    else:
        health = collector.ata_health(data)["value"]
        entries = part(data, "ata_smart_error_log", "summary", "count")
        if entries is None:
            entries = part(data, "ata_smart_error_log", "extended", "count")
    values = {}
    for key in ("temperatureC", "criticalWarning") + COUNTERS[:-1]:
        raw = health[key].get("value")
        values[key] = None if raw is None else raw if key == "temperatureC" else int(raw)
    values["errorLogEntries"] = entries if type(entries) is int else None
    passed = part(data, "smart_status", "passed")
    values["smartPassed"] = passed if type(passed) is bool else None
    return values, None, data


def increases(before, after, own_entries):
    """own_entries: what reading SMART itself adds to the error log of some drives."""
    if not before or not after:
        return []
    return [key for key in COUNTERS
            if before[key] is not None and after[key] is not None
            and after[key] - before[key] > (own_entries if key == "errorLogEntries" else 0)]


def find_drives(session):
    """(the drives, the number of drives that are there but cannot be read).

    The rules for what counts as a drive inside the PC are the collector's. Its health commands are refused
    here, so this only looks at /sys."""
    def refuse(*args, **kwargs):
        raise collector.Unavailable("unsupported")

    looker = collector.Collector(session.root, refuse, session.boot_disk)
    found, hidden = [], 0
    for name, kind, _, _ in looker.list_drives():
        if name is None:
            hidden += 1
            continue
        base = f"/sys/class/block/{name}"
        secrets = [session.read(f"{base}/{sub}") for sub in ("device/serial", "device/wwid", "wwid", "device/cid")]
        try:
            page = session.path(f"{base}/device/vpd_pg80").read_bytes()[4:]
            secrets.append(page.decode("ascii", errors="ignore").strip(" \0"))
        except OSError:
            pass
        looker.remember(secrets)
        try:
            size = int(session.read(base + "/size", "")) * 512
        except ValueError:
            size = 0
        block = session.read(base + "/queue/logical_block_size", "")
        found.append({"device": name, "bus": "sata" if kind == "ata" else kind, "capacityBytes": size or None,
                      "block": int(block) if block in ("512", "4096") else 512,
                      "rotational": session.read(base + "/queue/rotational") == "1",
                      "model": session.read(base + ("/device/name" if kind == "emmc" else "/device/model")),
                      "collector": looker})
    return found, hidden


def clean_model(looker, raw):
    try:
        return looker.text(raw)
    except (collector.Unavailable, ValueError):
        return None


def duration(seconds, t):
    if seconds < 90:
        return t("drives.seconds")
    minutes = round(seconds / 60)
    return t("drives.minutes", n=minutes) if minutes < 90 else t("drives.hours", n=round(seconds / 3600, 1))


def title_of(drive, t):
    size = drive["capacityBytes"]
    return "  ".join((drive["model"] or t("drives.noModel"),
                      collector.readable_bytes(size) if size else "?", drive["device"]))


def check_drive(session, t, drive, full, progress, cancelled, others=None):
    """Reads one drive and returns its entry. others: see Scan."""
    started = session.clock()
    name, bus, size, block = drive["device"], drive["bus"], drive["capacityBytes"], drive["block"]
    looker = drive["collector"]
    progress(t("drives.smart"))
    before, reason, data = smart(session, name, bus)
    own = 0
    if before and before["errorLogEntries"] is not None:
        again, _, _ = smart(session, name, bus)
        if again and again["errorLogEntries"] is not None:
            own = max(0, again["errorLogEntries"] - before["errorLogEntries"])
            before = again
    with NAMING:  # the drives share the looker
        looker.remember(collector.identity_values(data))
        session.identifiers |= looker.identifiers
        # The SCSI layer cuts a SATA name to 16 characters; the drive gives the whole one.
        model = clean_model(looker,
                            data.get("model_name") if isinstance(data.get("model_name"), str) else drive["model"])
    entry = {"device": name, "model": model, "capacityBytes": size, "bus": bus,
             "mode": "full" if full else "beside" if others else "quick", "blockBytes": block}
    label = title_of(entry, t)

    scan, stalled = None, False
    if size and not cancelled():
        scan = Scan(session, str(session.path(f"/dev/{name}")), size, block, full, others)
        asked = None
        while not scan.done.is_set():
            now = session.clock()
            if cancelled() and asked is None:
                asked = now
                scan.stop.set()
            if asked is not None and now - asked >= CANCEL_SECONDS:
                break
            if asked is None and now - scan.beat >= STALL_SECONDS:
                scan.stop.set()
                stalled = True
                break
            part = scan.bytes / scan.total
            left = (now - started) * (1 - part) / part if part else None
            if others:
                left = None  # it ends with the other checks
            if left is not None and not full:
                left = min(left, max(0, QUICK_SECONDS - (now - scan.started)))
            text = t("drives.reading", drive=label)
            if left is not None:
                text += "\n" + t("drives.left", time=duration(left, t))
            progress(text, part)
            session.sleep(0.2)

    after = None
    # A drive that stopped answering would only keep smartctl waiting.
    if before and not stalled:
        after, _, _ = smart(session, name, bus)
    increased = increases(before, after, own)
    speeds = speed_values(list(scan.speeds) if scan else [], block)
    errors = scan.errors if scan else 0
    failing = any(s and (s["smartPassed"] is False or s["criticalWarning"]) for s in (before, after))

    why = None
    if errors:
        status, why = "failed", "readErrors"
    elif stalled:
        status, why = "attention", "noResponse"
    elif cancelled():
        status = "cancelled"
    elif not size:
        status, why = "error", "noCapacity"
    elif scan.problem:
        status, why = "error", scan.problem
    elif increased or failing or speeds["slowSegments"]:
        status = "attention"
        why = "smartIncreased" if increased else "smartFailing" if failing else "slow"
    else:
        status = "passed"
    entry.update(status=status, seconds=int(session.clock() - started))
    if why:
        entry["reason"] = why
    entry.update(
        direct=scan.direct if scan else None,
        segmentsPlanned=len(scan.segments) if scan else None, segmentsRead=len(scan.speeds) if scan else None,
        bytesRead=scan.bytes if scan else 0,
        coveragePercent=round(100 * scan.bytes / size, 2) if scan else 0,
        stoppedBy=scan.stopped_by if scan else None, stoppedResponding=stalled,
        readErrors=errors, errorLbas=list(scan.error_lbas) if scan else [],
        slowReads=scan.slow_reads if scan else 0, slowReadLbas=list(scan.slow_lbas) if scan else [],
        maxReadMs=round(scan.max_seconds * 1000) if scan else None,
        slowSegmentsReadAgain=scan.reread if scan and others else None, **speeds,
        smart={"before": before, "after": after, "increased": increased, "reason": reason})
    return entry


def overall(entries, stopped):
    statuses = {e["status"] for e in entries}
    if "failed" in statuses:
        return "failed"
    if stopped:
        return "cancelled"
    for status in ("attention", "error", "cancelled"):
        if status in statuses:
            return status
    return "passed"


def together(chosen, check, progress):
    """check(drive, progress) for all drives at once. They do not slow each other down as places on one drive do."""
    parts = dict.fromkeys((d["device"] for d in chosen), 0)

    def one(drive):
        def tell(text, part=0):
            parts[drive["device"]] = part
            progress(text, sum(parts.values()) / len(chosen))
        return check(drive, tell)

    with concurrent.futures.ThreadPoolExecutor(max_workers=len(chosen)) as pool:
        return list(pool.map(one, chosen))


def run(session, t, progress, cancelled, targets=None, others=None):
    """targets: {device: full}. Without it every drive is sampled.

    others: an Event, set when the checks that run beside this one have ended. The drives are then read all at
    once, over as many places as the time allows."""
    started = session.clock()
    try:
        found, hidden = find_drives(session)
    except (collector.Unavailable, OSError, ValueError):
        return {"status": "error", "reason": "listFailed", "seconds": 0}
    if not found:
        return {"status": "unsupported", "reason": "noDrive", "seconds": 0, "drives": [], "notChecked": hidden}
    previous = session.records.get(KEY, {}).get("drives", [])
    entries = {e["device"]: e for e in previous if e["device"] in {d["device"] for d in found}}
    chosen = [d for d in found if targets is None or d["device"] in targets]
    stopped, ready = False, []
    if others and not cancelled():
        ready = together(chosen, lambda drive, tell: check_drive(session, t, drive, False, tell, cancelled, others),
                         progress)
    for at, drive in enumerate(chosen):
        if not ready and cancelled():
            stopped = True
            break
        full = bool(targets and targets[drive["device"]])
        entry = ready[at] if ready else check_drive(
            session, t, drive, full, lambda text, part=0: progress(text, (at + part) / len(chosen)), cancelled)
        old = entries.get(entry["device"])
        # Errors that were found stay, until the whole surface was read again without one.
        complete = (entry["status"] in ("passed", "attention") and not entry.get("stoppedBy")
                    and entry["bytesRead"] == entry["capacityBytes"])
        if not (old and old["status"] == "failed" and entry["status"] != "failed" and not complete):
            entries[entry["device"]] = entry
        stopped = cancelled()
    listed = [entries[d["device"]] for d in found if d["device"] in entries]
    result = {"status": overall(listed, stopped), "seconds": int(session.clock() - started),
              "drives": listed, "notChecked": hidden}
    if result["status"] == "error":
        result["reason"] = next(e["reason"] for e in listed if e["status"] == "error")
    return result


def after(record):
    """First what keeps the data, then drives that were not seen, then what SMART could not tell."""
    def reads(entry):
        found = entry.get("smart") or {}
        return [s for s in (found.get("before"), found.get("after")) if s]

    def risky(entry):
        # The reason names only one thing, so what SMART said is looked at on its own.
        return (entry.get("stoppedResponding") or entry.get("reason") in (
                    "noResponse", "readErrors", "gone", "openFailed", "readFailed", "noCapacity", "smartFailing")
                or any(s.get("smartPassed") is False or s.get("criticalWarning") for s in reads(entry))
                or any(key in LOSING for key in (entry.get("smart") or {}).get("increased") or []))

    def unread(entry):
        return entry.get("status") != "cancelled" and not any(
            value is not None for s in reads(entry) for value in s.values())

    entries = record.get("drives") or []
    keys = ["drives.nextKeep"] if any(risky(e) for e in entries) else []
    if record.get("status") == "cancelled":
        return keys
    if record.get("notChecked"):
        keys.append("drives.nextHidden")
    elif record.get("reason") == "noDrive":
        keys.append("drives.nextNone")
    elif record.get("reason") == "listFailed":
        keys.append("drives.nextList")
    if any(unread(e) and not risky(e) for e in entries):
        keys.append("drives.nextSmart")
    return keys[:2]


def lines(record, t):
    rows = []
    if record.get("reason") == "noDrive":
        rows.append((t("drives.noDrive"), "", ""))
    for entry in record.get("drives", []):
        tone = {"passed": "good", "attention": "warning", "failed": "danger"}.get(entry["status"], "")
        rows.append((title_of(entry, t), t("status." + entry["status"]), tone))
        if entry.get("reason") in ("noResponse", "noCapacity", "gone", "openFailed", "readFailed", "smartFailing"):
            rows.append((t("drives." + entry["reason"]), "", tone or "warning"))
        rows.append((t("drives.read." + entry["mode"]),
                     f"{collector.readable_bytes(entry['bytesRead'])} ({entry['coveragePercent']:g}%)", ""))
        if entry["mode"] == "beside":
            rows.append((t("drives.besideAbout"), "", "dim"))
        if entry["stoppedBy"] == "tooManyErrors" or entry["stoppedBy"] and entry["mode"] != "beside":
            rows.append((t("drives." + entry["stoppedBy"]), "", "warning"))
        if entry["readErrors"]:
            rows.append((t("drives.errors"), t("drives.errorsAt", n=entry["readErrors"], lba=entry["errorLbas"][0]),
                         "danger"))
        if entry["medianMbPerSec"] is not None:
            rows.append((t("drives.speed"),
                         t("drives.speedValue", median=entry["medianMbPerSec"], low=entry["minMbPerSec"]), ""))
        if entry["slowSegments"]:
            rows.append((t("drives.slowSegments"), str(entry["slowSegments"]), "warning"))
        if entry["slowReads"]:
            rows.append((t("drives.slowReads"), str(entry["slowReads"]), "warning"))
        health = entry["smart"]["after"] or entry["smart"]["before"]
        if not health:
            rows.append(("SMART", t("drives.noSmart"), "dim"))
            continue
        for key in COUNTERS:
            if key in entry["smart"]["increased"]:
                rows.append((t("drives." + key), t("drives.increased", a=entry["smart"]["before"][key],
                                                   b=entry["smart"]["after"][key]), "warning"))
            elif health[key] and key != "errorLogEntries":
                rows.append((t("drives." + key), str(health[key]), "warning"))
        if health["temperatureC"] is not None:
            rows.append((t("drives.temperature"), f"{health['temperatureC']:g} °C", ""))
    if record.get("notChecked"):
        rows.append((t("drives.hidden"), str(record["notChecked"]), "warning"))
    return rows


class DrivesPage(Page):
    """Each drive with its two ways of reading it."""

    def __init__(self, app, session):
        super().__init__(app)
        self.session = session
        try:
            self.drives, self.hidden = find_drives(session)
        except (collector.Unavailable, OSError, ValueError):
            self.drives, self.hidden = None, 0
        for drive in self.drives or []:
            drive["model"] = clean_model(drive["collector"], drive["model"])

    def title(self):
        return self.t("drives.title")

    def body(self):
        widgets = [Label(self.t("drives.about"), 14, "dim")]
        record = self.session.records.get(KEY)
        if not self.drives:
            widgets.append(Label(self.t("drives.noDrive" if self.drives == [] else "drives.listFailed"),
                                 tone="warning"))
        entries = {e["device"]: e for e in (record or {}).get("drives", [])}
        for drive in self.drives or []:
            name = drive["device"]
            widgets.append(Label(title_of(drive, self.t), 16, "", 2))
            entry = entries.get(name)
            speed = entry and entry["medianMbPerSec"] or (100 if drive["rotational"] else 400)
            full = self.t("drives.fullAbout", time=duration((drive["capacityBytes"] or 0) / speed / 1e6, self.t))
            for mode, detail in (("quick", self.t("drives.quickAbout")), ("full", full)):
                widgets.append(Row(self.t("drives." + mode), "", "", detail, f"{name}.{mode}",
                                   lambda n=name, m=mode: self.start(n, m == "full")))
        if record and record["status"] != "error":
            widgets.append(Label(self.t("status." + record["status"]), 20,
                                 {"passed": "good", "attention": "warning", "failed": "danger"}
                                 .get(record["status"], "")))
            widgets += [Row(name, value, tone) for name, value, tone in lines(record, self.t)]
        # Without a result, what this page itself could not list is the thing to look at.
        seen = record
        if not self.drives and "drives" not in (record or {}):
            seen = {"reason": "listFailed"} if self.drives is None else {"reason": "noDrive", "notChecked": self.hidden}
        return widgets + next_steps(sys.modules[__name__], seen, self.t)

    def start(self, device, full):
        module = sys.modules[__name__]
        self.app.open(JobPage(self.app, self.title(),
                              lambda progress, cancelled: run(self.session, self.t, progress, cancelled, {device: full}),
                              lambda record, problem: self.session.record(module, record or {"status": "error"})))


def page(app, session):
    return DrivesPage(app, session)


TEXT = {
    "drives.title": ("内蔵ドライブの読み取り検査", "Read check of the drives"),
    "drives.about": ("内蔵ドライブを読むだけで、書き込みません。抜き取りは一部の場所だけを読みます。",
                     "Only reads the drives in this PC; nothing is written. A sample reads only some places."),
    "drives.quick": ("抜き取りで調べる", "Check a sample"),
    "drives.quickAbout": ("先頭・中央・末尾を含む場所を、1 台あたり 1 分ほど読みます。",
                          "Reads places from start to end, about 1 minute for each drive."),
    "drives.full": ("全面を調べる", "Check the whole drive"),
    "drives.fullAbout": ("すべての場所を読みます。目安は {time}です。途中で中止できます。",
                         "Reads every place. Roughly {time}. You can stop it."),
    "drives.seconds": ("1 分ほど", "about 1 minute"),
    "drives.minutes": ("およそ {n} 分", "about {n} minutes"),
    "drives.hours": ("およそ {n} 時間", "about {n} hours"),
    "drives.smart": ("ドライブの記録（SMART）を読んでいます", "Reading the drive's own record (SMART)"),
    "drives.reading": ("読み取り中: {drive}", "Reading: {drive}"),
    "drives.left": ("残り {time}", "Time left: {time}"),
    "drives.noModel": ("型番不明", "Unknown model"),
    "drives.noDrive": ("検査できる内蔵ドライブが見つかりません。",
                       "No drive that can be checked was found inside this PC."),
    "drives.listFailed": ("ドライブの一覧を読めませんでした。", "Could not read the list of drives."),
    "drives.read.quick": ("抜き取りで読んだ量", "Read as a sample"),
    "drives.read.beside": ("ほかの検査の間に読んだ量", "Read during the other checks"),
    "drives.besideAbout": ("CPU とメモリの検査の間に読みました。速さは少し低めに出ることがあります。",
                           "Read while the CPU and the memory were checked. The speed can come out a little lower."),
    "drives.read.full": ("全面の読み取りで読んだ量", "Read of the whole drive"),
    "drives.timeLimit": ("時間の上限で抜き取りを終えました。", "The sample ended at its time limit."),
    "drives.tooManyErrors": ("エラーが多いので、途中でやめました。", "Stopped early: too many errors."),
    "drives.errors": ("読み取りエラー", "Read errors"),
    "drives.errorsAt": ("{n} か所（最初は LBA {lba}）", "{n} (first at LBA {lba})"),
    "drives.speed": ("読み取りの速さ", "Read speed"),
    "drives.speedValue": ("中央値 {median} MB/s・最低 {low} MB/s", "median {median} MB/s, lowest {low} MB/s"),
    "drives.slowSegments": ("極端に遅い区間", "Very slow places"),
    "drives.slowReads": ("1 秒以上かかった読み取り", "Reads that took 1 second or more"),
    "drives.noResponse": ("応答がありませんでした。", "The drive stopped answering."),
    "drives.noCapacity": ("容量が読めませんでした。", "The size of the drive could not be read."),
    "drives.gone": ("途中でドライブが見えなくなりました。", "The drive disappeared while being read."),
    "drives.openFailed": ("ドライブを開けませんでした。", "Could not open the drive."),
    "drives.readFailed": ("読み取りを続けられませんでした。", "Reading could not go on."),
    "drives.smartFailing": ("ドライブ自身が不調を知らせています。", "The drive itself reports a problem."),
    "drives.noSmart": ("読めませんでした", "Not available"),
    "drives.reallocatedSectors": ("代わりの場所に移した区画", "Reallocated sectors"),
    "drives.pendingSectors": ("読み直し待ちの区画", "Pending sectors"),
    "drives.offlineUncorrectable": ("直せなかった区画", "Uncorrectable sectors"),
    "drives.crcErrors": ("通信の誤り（CRC）", "Link errors (CRC)"),
    "drives.mediaErrors": ("記録面のエラー", "Media errors"),
    "drives.errorLogEntries": ("エラー記録の件数", "Error log entries"),
    "drives.increased": ("検査中に増加 {a} → {b}", "Rose during the check: {a} to {b}"),
    "drives.temperature": ("温度", "Temperature"),
    "drives.hidden": ("見えても読めないドライブ（調べていません）", "Drives that cannot be read (not checked)"),
    "drives.nextKeep": ("大切なデータがある場合は再検査を控え、バックアップの有無を確認してください。",
                        "If the data matters, pause further tests and check whether you have a backup."),
    "drives.nextHidden": ("調べられない機器があるため、設定を変えずに BIOS のドライブ一覧を確認してください。",
                          "Some devices could not be checked, so review the BIOS drive list without changing "
                          "settings."),
    "drives.nextNone": ("搭載の有無を販売元に確かめ、設定を変えずに BIOS のドライブ一覧を見てください。",
                        "Ask the seller if a drive is included and check the BIOS drive list without changing "
                        "settings."),
    "drives.nextList": ("一覧を取得できなかったため、設定を変えずに BIOS のドライブ一覧を見てください。",
                        "The drive list was unavailable, so check the BIOS drive list without changing settings."),
    "drives.nextSmart": ("SMART を確認できない場合は、メーカーの資料で対応する検査方法を調べてください。",
                         "If SMART is unavailable, check the manufacturer's documentation for supported drive "
                         "tests."),
}
