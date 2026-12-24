"""What the other side may ask of the erasing start (SPEC-USB-TOOLS.md, section 6, stage 4).

It can start one erasure that a person at this PC allowed, and fetch the records. Nothing starts a check."""
from erase import last4, pages as erase_pages
from pages import JobPage

from .operations import Shared
from .server import Refused

HISTORY = 32  # erasures of this start that are told
# What the person has to know or do besides the verdict: of the reasons and notes of a record.
WARNINGS = ("stillRunning", "passwordLeft", "readOnlyNotRestored")


def told(model, gigabytes, serial, method):
    """A drive as it is sent, with last4 of its serial number: never the whole one, the WWN or a name of /dev."""
    return {"model": model or None, "gb": gigabytes, "serialLast4": serial, "method": method}


def scanned(drive):
    facts, methods = drive["facts"], drive["plan"]["methods"]
    return told(facts.get("model"), erase_pages.gigabytes(facts), last4(facts.get("serial")),
                methods[0]["id"] if methods else None)


def finished(record):
    drive = record["drive"]
    return {"drive": told(drive["model"], erase_pages.gigabytes(drive), drive["serialLast4"], record["method"]),
            "verdict": record["verdict"], "at": record["at"],
            "warnings": [word for word in WARNINGS if word == record["reason"] or word in record["notes"]]}


class EraseOperations(Shared):
    MODE, OPS = "erase", ("hello", "status", "erase", "results", "file", "picture")

    def modules(self, language):
        return []

    def job(self, home):
        erasing = home.erasing
        if erasing and not erasing.finished:  # Whatever page is on top of the progress.
            what, job = "erase", erasing
        else:
            pages = [page for page, _, _ in self.app.pages if isinstance(page, JobPage) and not page.job.finished]
            if pages:
                what, job = "other", pages[-1].job
            elif home.job and not home.job.finished:
                return {"what": "other", "fraction": None, "text": self.app.words("erase.page.scanning")}
            else:
                return None
        fraction = job.fraction
        return {"what": what, "text": job.message,
                "fraction": None if fraction is None else min(1, max(0, fraction))}

    def op_status(self, request, state):
        def look():
            home = self.home()
            page, desk, job = self.app.page, home.desk, self.job(home)
            permit = None
            if isinstance(page, erase_pages.PermitPage) and page.allows(state.get("connection")):
                permit = {"id": page.id, "drive": scanned(page.drive),
                          "seconds": int(page.expires - self.app.clock())}
            erase = {"permit": permit,
                     "running": scanned(home.target) if job and job["what"] == "erase" else None,
                     "done": [finished(entry.record) for entry in desk.entries[-HISTORY:]]}
            return {"job": job, "busy": job is not None, "measured": False,
                    "saved": all(entry.saved for entry in desk.entries), "records": {},
                    "revision": self.session.revision, "erase": erase}
        return self.on_screen(look), None

    def op_erase(self, request, state):
        def erase():
            # All of this is one turn of the screen.
            page = self.app.page
            if not (isinstance(page, erase_pages.PermitPage) and page.matches(request.get("permit"))
                    and page.allows(state.get("connection"))):
                raise Refused("notAllowed")
            self.app.close(page)  # used up
            page.home.erase(page.drive, page.agreed)  # as the button on the screen

        self.on_screen(erase)
        return {}, None

    def op_results(self, request, state):
        state.pop("files", None)
        files = self.on_screen(lambda: self.home().desk.results())  # answered while erasing, too
        files.update(self.session.snapshot().screens)
        return self.offer(state, files)
