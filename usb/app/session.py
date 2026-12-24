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


def cmdline_words(cmdline):
    """The kernel arguments pcmieru.* as a dict. A bare word has the value ''."""
    found = {}
    for word in cmdline.split():
        if word.startswith("pcmieru."):
            name, _, value = word[len("pcmieru."):].partition("=")
            found[name] = value
    return found


class Session:
    """root, command, sleep, clock and now are replaced in tests, so a module never needs the real PC."""

    def __init__(self, root=Path("/"), command=collector.run, boot_disk=None, identity=None,
                 sleep=time.sleep, clock=time.monotonic, now=lambda: dt.datetime.now(dt.timezone.utc)):
        self.root, self.command, self.boot_disk, self.identity = Path(root), command, boot_disk, identity
        self.sleep, self.clock, self.now = sleep, clock, now
        self.condition, self.records, self.kinds, self.saved = None, {}, {}, True
        self.version = (HERE.parent / "collector/VERSION").read_text(encoding="ascii").strip()
        self.written, self.newest = {}, None
        self.identifiers = set()  # serial numbers and addresses of this PC, normalized; only in memory, to keep them out of files
        self.outputs = {}  # name in the file name -> (extension, function(session) -> bytes)
        self.language = "ja"  # of the screen, and so of the text and picture for a sale
        self.writing = threading.Lock()  # a screenshot must not switch the USB drive to read-only during a save

    def path(self, name):
        return self.root / name.lstrip("/")

    def read(self, name, default=None):
        """A small text file of /sys or /proc, or default."""
        try:
            return self.path(name).read_text(encoding="utf-8", errors="replace").strip()
        except OSError:
            return default

    def stamp(self):
        return self.now().strftime("%Y-%m-%dT%H:%M:%SZ")

    def record(self, module, record):
        """Keeps the result of a module. The latest run of a check is the one that counts."""
        if record.get("status") not in STATUSES:
            raise ValueError(module.KEY)
        self.records[module.KEY] = {**record, "finishedAtUtc": self.stamp()}
        self.kinds[module.KEY] = getattr(module, "KIND", None)
        self.saved = False

    def measure(self, progress=lambda text: None):
        measurement = collector.Collector(self.root, self.command, self.boot_disk)
        self.condition = measurement.collect(progress=progress)
        self.identifiers = measurement.identifiers
        self.saved = False
        return self.condition

    def run_all(self, modules, t, progress, cancelled):
        """Measures and runs the checks one after another. Saves when the USB drive is known.

        No page is involved, so another way to operate this PC can call it too."""
        if not self.condition:
            progress(t("measure.running"))
            self.measure()
        for at, module in enumerate(modules):
            if cancelled():
                break
            name = f"{at + 1}/{len(modules)}  {t(module.KEY + '.title')}"
            progress(name, at / len(modules))
            try:
                record = module.run(self, t, lambda text, part=None: progress(f"{name}\n{text}", (at + (part or 0)) / len(modules)),
                                    cancelled)
            except Exception:  # One broken check must not lose the results of the others.
                record = {"status": "error"}
            self.record(module, record)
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

    def save(self, step=lambda name: None):
        """Writes to the USB drive that this PC started from. Saving again replaces the files of this start.

        The measurement goes first. A file that cannot be made does not keep the later ones from being written,
        but then the whole save counts as failed."""
        if self.identity is None:
            raise ValueError()
        problem = None
        with self.writing:
            if self.condition:
                medium.save(self.condition_document(), self.identity, step, overwrite="condition" in self.written)
                self.written["condition"] = True
            if self.records:
                self.put("checkup", "json", serialize(self.checkup_document()), step)
            for name, (extension, build) in self.outputs.items():
                try:
                    self.put(name, extension, build(self), step)
                except Exception as exc:
                    problem = exc
        if problem:
            raise problem
        self.saved = True

    def put(self, kind, extension, payload, step=lambda name: None):
        """Writes one file of this start, or replaces it."""
        name = self.written.get(kind) or f"pcm-{kind}-{self.now().strftime('%Y%m%d-%H%M%S')}.{extension}"
        medium.save_payload(payload, name, self.identity, step, overwrite=kind in self.written)
        self.written[kind] = name

    def put_new(self, kind, files, step=lambda name: None):
        """Writes {extension: payload} as new files with one name, which no earlier file of this start has.

        A failed write uses up its name, so the next try does not meet the half that was written."""
        if self.identity is None:
            raise ValueError()
        with self.writing:
            at = max(self.now(), self.newest + dt.timedelta(seconds=1)) if self.newest else self.now()
            self.newest = at
            for extension, payload in files.items():
                medium.save_payload(payload, f"pcm-{kind}-{at.strftime('%Y%m%d-%H%M%S')}.{extension}", self.identity, step)

    def save_screen(self, image):
        """A picture of the screen as a new file."""
        data = io.BytesIO()
        image.save(data, "PNG")
        self.put_new("screen", {"png": data.getvalue()})


def serialize(document):
    payload = (json.dumps(document, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode("utf-8")
    if len(payload) > 1024 * 1024:
        raise ValueError()
    return payload
