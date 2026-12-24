"""What one start of the USB edition knows: the PC, the results, and how they are saved."""
import copy
import datetime as dt
import importlib.util
import json
from pathlib import Path
import sys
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
        self.written = {}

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
        self.condition = collector.Collector(self.root, self.command, self.boot_disk).collect(progress=progress)
        self.saved = False
        return self.condition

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
        """Writes to the USB drive that this PC started from. Saving again replaces the files of this start."""
        if self.identity is None:
            raise ValueError()
        if self.condition:
            medium.save(self.condition_document(), self.identity, step, overwrite="condition" in self.written)
            self.written["condition"] = True
        if self.records:
            name = self.written.get("checkup") or f"pcm-checkup-{self.now().strftime('%Y%m%d-%H%M%S')}.json"
            medium.save_payload(serialize(self.checkup_document()), name, self.identity, step,
                                overwrite="checkup" in self.written)
            self.written["checkup"] = name
        self.saved = True


def serialize(document):
    payload = (json.dumps(document, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode("utf-8")
    if len(payload) > 1024 * 1024:
        raise ValueError()
    return payload
