"""What one start of the USB edition knows: the PC, the results, and how they are saved."""
import copy
import datetime as dt
import importlib.util
import io
import json
from pathlib import Path
import sys
import threading
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "collector"))

import collector  # noqa: E402

# collector/main.py is the only code that writes to the USB drive. Loaded by path: this folder has a main.py too.
_spec = importlib.util.spec_from_file_location("medium", HERE.parent / "collector/main.py")
medium = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(medium)

FORMAT = "pcm-checkup/1"
# Our status -> outcome and verdict of checks[] in pcm-condition/1, which PCMieru for Windows reads.
STATUSES = {"passed": ("completed", "ok"), "attention": ("completed", "caution"), "failed": ("completed", "check"),
            "unsupported": ("completed", "unavailable"), "cancelled": ("stopped", "unavailable"),
            "error": ("failed", "unavailable")}
# Pictures of the screen kept in memory for the mothership. The oldest go first; 512 MB is the smallest PC.
PICTURE_BYTES, PICTURE_COUNT = 16 * 1024 * 1024, 150


def cmdline_words(cmdline):
    """The kernel arguments pcmieru.* as a dict. A bare word has the value ''."""
    found = {}
    for word in cmdline.split():
        if word.startswith("pcmieru."):
            name, _, value = word[len("pcmieru."):].partition("=")
            found[name] = value
    return found


class Beside:
    """A check on its own thread while others run. quiet: seconds to leave the PC at rest first."""

    def __init__(self, session, module, t, cancelled, quiet):
        self.session, self.module, self.t, self.cancelled, self.quiet = session, module, t, cancelled, quiet
        self.others, self.ended = threading.Event(), threading.Event()
        self.text, self.part, self.record = "", 0, {"status": "error"}
        threading.Thread(target=self.work, daemon=True).start()

    def tell(self, text, part=None):
        self.text, self.part = text, part or 0
        self.session.steps[self.module.KEY] = (text, part, None)

    def work(self):
        try:
            begin = self.session.clock()
            while (not self.others.is_set() and not self.cancelled()
                   and self.session.clock() - begin < self.quiet):
                self.session.sleep(0.2)
            self.session.steps[self.module.KEY] = ("", None, None)
            self.record = self.module.run(self.session, self.t, self.tell, self.cancelled, others=self.others)
        except Exception:
            pass
        finally:
            self.session.steps[self.module.KEY] = ("", None, self.record)
            self.ended.set()

    def finish(self, progress):
        """Says that the other checks have ended, and waits for the result."""
        self.others.set()
        while not self.ended.wait(0.2):
            progress(self.text, self.part)
        return self.record

PORTABLE = {"8", "9", "10", "11", "14", "30", "31", "32"}  # SMBIOS chassis types


class Session:
    """root, command, sleep, clock and now are replaced in tests, so a module never needs the real PC."""

    def __init__(self, root=Path("/"), command=collector.run, boot_disk=None, identity=None,
                 sleep=time.sleep, clock=time.monotonic, now=lambda: dt.datetime.now(dt.timezone.utc)):
        self.root, self.command, self.boot_disk, self.identity = Path(root), command, boot_disk, identity
        self.sleep, self.clock, self.now = sleep, clock, now
        self.condition, self.records, self.kinds, self.saved = None, {}, {}, True
        self.failed = False  # the latest save did not write everything
        self.version = (HERE.parent / "collector/VERSION").read_text(encoding="ascii").strip()
        self.names, self.written = {}, set()  # kind -> file name of this start; names that are on the USB drive
        self.newest = None
        self.screens = {}  # file name -> PNG of the pictures of this start
        self.steps = {}  # current run only: key -> (progress text, fraction, completed record)
        self.revision = 0  # counts the changes of the results
        self.naming = threading.Lock()  # for newest and screens; never held during a write
        self.identifiers = set()  # serial numbers and addresses of this PC, normalized; only in memory, to keep them out of files
        self.outputs = {}  # name in the file name -> (extension, function(session) -> bytes)
        self.wifi_notes = []  # how joining the latest Wi-Fi network went; no names, addresses of radios or passwords
        self.language = "ja"  # of the screen, and so of the text and picture for a sale
        self.writing = threading.Lock()  # a screenshot must not switch the USB drive to read-only during a save

    def path(self, name):
        return self.root / name.lstrip("/")

    def portable(self):
        """Whether this is a PC with its own keyboard, touchpad and speakers."""
        return self.read("/sys/class/dmi/id/chassis_type") in PORTABLE

    def read(self, name, default=None):
        """A small text file of /sys or /proc, or default."""
        try:
            return self.path(name).read_text(encoding="utf-8", errors="replace").strip()
        except OSError:
            return default

    def power_supply(self):
        battery, external = [], None
        charging = discharging = False
        for supply in self.path("/sys/class/power_supply").glob("*"):
            base = "/sys/class/power_supply/" + supply.name + "/"
            if self.read(base + "scope") == "Device":
                continue
            kind = self.read(base + "type", "")
            if kind == "Battery" and self.read(base + "present") != "0":
                status = self.read(base + "status")
                charging |= status == "Charging"
                discharging |= status == "Discharging"
                value = self.read(base + "capacity", "")
                if value.isdecimal() and len(value) <= 3 and int(value) <= 100:
                    battery.append(int(value))
            elif kind == "Mains" or kind.startswith("USB"):
                online = self.read(base + "online")
                if online in ("1", "2"):
                    external = True
                elif kind == "Mains" and online == "0" and external is None:
                    external = False
        # An offline USB port says nothing about power through a different connector.
        if charging and not external:
            external = None
        elif external is None and discharging:
            external = False
        return battery, external

    def stamp(self):
        return self.now().strftime("%Y-%m-%dT%H:%M:%SZ")

    def record(self, module, record):
        """Keeps the result of a module. The latest run of a check is the one that counts."""
        if record.get("status") not in STATUSES:
            raise ValueError(module.KEY)
        self.records[module.KEY] = {**record, "finishedAtUtc": self.stamp()}
        self.kinds[module.KEY] = getattr(module, "KIND", None)
        self.saved = False
        self.revision += 1

    def measure(self, progress=lambda text: None):
        measurement = collector.Collector(self.root, self.command, self.boot_disk)
        self.condition = measurement.collect(progress=progress)
        self.identifiers = measurement.identifiers
        self.saved = False
        self.revision += 1
        return self.condition

    def run_all(self, modules, t, progress, cancelled):
        """Measures and runs the checks one after another. Saves when the USB drive is known.

        No page is involved, so another way to operate this PC can call it too."""
        self.steps = {}
        if not self.condition:
            progress(t("measure.running"))
            self.measure()
        beside = {}  # KEY -> the check that already runs while the ones before it do
        try:
            for at, module in enumerate(modules):
                if cancelled():
                    break
                for other in modules[at + 1:]:
                    if module.KEY in getattr(other, "BESIDE", ()) and other.KEY not in beside:
                        beside[other.KEY] = Beside(self, other, t, cancelled, getattr(module, "QUIET_SECONDS", 0))
                name = f"{at + 1}/{len(modules)}  {t(module.KEY + '.title')}"
                running = [b for b in beside.values() if b.module is not module]

                def tell(text, part=None):
                    if module.KEY not in self.steps or not self.steps[module.KEY][2]:
                        self.steps[module.KEY] = (text, part, None)
                    rest = [f"{t(b.module.KEY + '.title')}: {b.part:.0%}" for b in running if not b.ended.is_set()]
                    progress("\n".join([name, text, *rest]), (at + (part or 0)) / len(modules))

                progress(name, at / len(modules))
                if module.KEY in beside:
                    record = beside.pop(module.KEY).finish(tell)
                else:
                    try:
                        self.steps[module.KEY] = ("", None, None)
                        record = module.run(self, t, tell, cancelled)
                    except Exception:  # One broken check must not lose the results of the others.
                        record = {"status": "error"}
                    if running:  # a condition of the check, for whoever looks at its values later
                        record["beside"] = [b.module.KEY for b in running]
                self.record(module, record)
                self.steps[module.KEY] = ("", None, record)
        finally:
            for other in beside.values():  # after a stop: what it found until then still counts
                self.record(other.module, other.finish(lambda text, part=None: None))
        if self.identity is not None:
            self.save()

    def condition_document(self):
        """The measurement with a short entry for each finished check."""
        document = copy.deepcopy(self.condition)
        for key, record in self.records.items():
            if self.kinds[key]:
                outcome, verdict = STATUSES[record["status"]]
                document["checks"].append({
                    "kind": self.kinds[key], "outcome": outcome, "verdict": verdict,
                    "finishedAtUtc": record["finishedAtUtc"], "durationSec": int(record.get("seconds", 0)),
                    "appVersion": self.version})
        return document

    def checkup_document(self):
        """The details of the checks. No names, serial numbers or addresses belong in a record."""
        return {"format": FORMAT, "producer": {"app": "PCMieruUsb", "version": self.version, "environment": "usbLive"},
                "measuredAtUtc": self.condition["measuredAtUtc"] if self.condition else self.stamp(),
                "clockTrusted": False, "checks": self.records}

    def producers(self):
        """(kind, extension, function that makes the bytes) of the results as they are, the measurement first."""
        found = []
        if self.condition:
            found.append(("condition", "json", lambda: medium.serialize(self.condition_document())))
        if self.records:
            found.append(("checkup", "json", lambda: serialize(self.checkup_document())))
        return found + [(name, extension, lambda build=build: build(self))
                        for name, (extension, build) in self.outputs.items()]

    def payloads(self):
        """{kind: (extension, bytes)}. A file that cannot be made is left out."""
        found = {}
        for kind, extension, make in self.producers():
            try:
                found[kind] = (extension, make())
            except Exception:
                pass
        return found

    def snapshot(self):
        """The results as they are now, to make files on another thread while checks go on. Names are shared."""
        other = copy.copy(self)
        other.records, other.kinds = dict(self.records), dict(self.kinds)
        with self.naming:
            other.screens = dict(self.screens)
        return other

    def file_name(self, kind, extension):
        """The same for the USB drive and the mothership."""
        if kind == "condition":  # as collector/main.py names it
            stamp = self.condition["measuredAtUtc"].replace("-", "").replace(":", "").replace("T", "-")
            return f"pcm-condition-{stamp.removesuffix('Z')}.{extension}"
        return self.names.setdefault(kind, f"pcm-{kind}-{self.now().strftime('%Y%m%d-%H%M%S')}.{extension}")

    def save(self, step=lambda name: None):
        """Writes to the USB drive that this PC started from. Saving again replaces the files of this start.

        The measurement goes first. An output that cannot be made does not keep the later ones from being written,
        but then the whole save counts as failed."""
        if self.identity is None:
            raise ValueError()
        problem = None
        self.saved, self.failed = False, True  # Until all is written, also when it was saved before.
        with self.writing:
            for kind, extension, make in self.producers():
                try:
                    self.put(kind, extension, make(), step)
                except Exception as exc:
                    if kind not in self.outputs:
                        raise
                    problem = exc
        if problem:
            raise problem
        self.saved, self.failed = True, False

    def put(self, kind, extension, payload, step=lambda name: None):
        """Writes one file of this start, or replaces it."""
        name = self.file_name(kind, extension)
        medium.save_payload(payload, name, self.identity, step, overwrite=name in self.written)
        self.written.add(name)

    def unique_stamp(self):
        """A time for a file name that no earlier new file of this start has."""
        with self.naming:
            self.newest = max(self.now(), self.newest + dt.timedelta(seconds=1)) if self.newest else self.now()
            return self.newest.strftime("%Y%m%d-%H%M%S")

    def put_new(self, kind, files, step=lambda name: None):
        """Writes {extension: payload} as new files with one name, which no earlier file of this start has, and
        returns the stamp in that name.

        A failed write uses up its name, so the next try does not meet the half that was written."""
        if self.identity is None:
            raise ValueError()
        with self.writing:
            stamp = self.unique_stamp()
            for extension, payload in files.items():
                medium.save_payload(payload, f"pcm-{kind}-{stamp}.{extension}", self.identity, step)
        return stamp

    def save_screen(self, image):
        """A picture of the screen: kept for the mothership, then written as a new file."""
        data = io.BytesIO()
        image.save(data, "PNG")
        payload, name = data.getvalue(), f"pcm-screen-{self.unique_stamp()}.png"
        with self.naming:
            self.screens[name] = payload
            while len(self.screens) > PICTURE_COUNT or sum(map(len, self.screens.values())) > PICTURE_BYTES:
                del self.screens[next(iter(self.screens))]
            self.revision += 1
        if self.identity is None:
            raise ValueError()
        with self.writing:
            medium.save_payload(payload, name, self.identity)


def serialize(document):
    payload = (json.dumps(document, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode("utf-8")
    if len(payload) > 1024 * 1024:
        raise ValueError()
    return payload
