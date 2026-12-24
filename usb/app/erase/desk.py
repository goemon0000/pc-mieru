"""One start of the erase mode: the drives, what was done to them, and the saved records.

No page is involved, so another way to operate this PC can use it too."""
import threading

from session import serialize
from . import Stop, erase_drive, lines, release, scan


class Entry:
    """One erasure of this start."""

    def __init__(self, record):
        self.record, self.saved = record, False
        self.written = None  # (stamp of the file names, {extension: payload}) as saved. Only save() sets it.
        self.told = None  # the same, as told to who is connected before it was saved

    @property
    def running(self):
        """The drive may still be erasing by itself. Nothing later in this start proves that it ended."""
        return self.record["reason"] == "stillRunning"


def _who(drive):
    """The same drive in another place, or after it was looked for again."""
    return tuple(drive["facts"].get(key) for key in ("serial", "wwn", "bytes", "model"))


class Desk:
    def __init__(self, session, io, t):
        self.session, self.io, self.t = session, io, t
        self.drives, self.entries, self.busy = [], [], threading.Lock()
        self.tried = set()  # drives whose password this start could not remove
        # The name of this PC, for who connects. Read once, while nothing else talks to the drives.
        self.machine, self.named = {"vendor": None, "product": None}, False

    @property
    def ready(self):
        """Without knowing the drive this PC started from, nothing here may choose a drive."""
        return self.session.boot_disk is not None

    @property
    def running(self):
        return any(entry.running for entry in self.entries)

    def releasable(self, drive):
        return drive["plan"]["release"] and _who(drive) not in self.tried and not self.running

    def release(self, drive):
        """Tries to remove the password of a drive of the last scan. Once per start unless it worked: the
        drive counts the wrong attempts."""
        lock = self.alone()
        try:
            if _who(drive) in self.tried:
                raise Stop("tried")
            self.tried.add(_who(drive))
            try:
                result = release(self.session, drive, self.io)
            except Stop:  # Nothing was sent.
                self.tried.discard(_who(drive))
                raise
            if result == "disabled":
                self.tried.discard(_who(drive))
            return result
        finally:
            lock.release()

    def alone(self):
        """One thing at a time: a scan sends commands to the drives, and an erasure must not be disturbed.
        That includes one that a drive may be doing by itself, until this PC is started again."""
        if not self.ready or self.running or not self.busy.acquire(blocking=False):
            raise RuntimeError()
        return self.busy

    def scan(self):
        lock = self.alone()
        try:
            self.drives = []
            self.drives = scan(self.session, self.io)
            if not self.named:
                self.name()
        finally:
            lock.release()

    def name(self):
        self.named = True
        try:  # Imported here: erasing works without the parts of the connection.
            from link.operations import about_machine
            self.machine.update(about_machine(self.session))
        except Exception:  # The name is only shown; the list of drives matters.
            pass

    def changed(self):
        """For who is connected: the results are not what they were."""
        with self.session.naming:
            self.session.revision += 1

    def erase(self, drive, agreed=(), progress=lambda key, part=None: None, cancelled=lambda: False):
        """Erases a drive of the last scan and saves the record. A failed save keeps the record for another try."""
        lock = self.alone()
        try:
            record = erase_drive(self.session, drive, self.io, progress, cancelled, agreed)
            entry = Entry(record)
            self.entries.append(entry)
            self.session.saved = False
            self.changed()
        finally:
            lock.release()
        try:
            self.save()
        except Exception:  # The page shows that it is not saved.
            pass
        return entry

    def save(self):
        """Writes each record that is not on the USB drive yet, as data and as text to read."""
        for entry in self.entries:
            if not entry.saved:
                files = self.payloads(entry)
                entry.written = self.session.put_new("erase", files), files
                entry.saved = True
                self.changed()
        self.session.saved = True

    def payloads(self, entry):
        return {"json": serialize(entry.record), "txt": self.text(entry.record)}

    def results(self):
        """{file name: payload} of the records of this start: as saved, or under a name of their own if not saved yet."""
        files = {}
        for entry in list(self.entries):
            if not (entry.written or entry.told):  # The next question gets the same names. Saving gives the final one.
                entry.told = self.session.unique_stamp(), self.payloads(entry)
            stamp, payloads = entry.written or entry.told  # Another thread may have saved it meanwhile.
            files.update({f"pcm-erase-{stamp}.{extension}": data for extension, data in payloads.items()})
        return files

    def text(self, record):
        rows = [self.t("erase.page.record"), self.t("erase.page.at", at=record["at"])]
        rows += [f"{name}: {value}" if name else value for name, value, _ in lines(record, self.t)]
        return ("\n".join(rows) + "\n").encode("utf-8")
