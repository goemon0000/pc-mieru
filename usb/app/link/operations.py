"""What the other side may ask for, and nothing else (SPEC-USB-TOOLS.md, section 6).

Called on the thread of a connection. Pages and the session are touched only through app.post."""
import hashlib
import io
import queue
import threading

import collector
from pages import CheckPage, JobPage

from .server import Refused

LARGEST = 8 * 1024 * 1024  # of one file, as the other side accepts it


def described(name, data):
    return {"name": name, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}


def about_machine(session):
    """Maker and model name, with the filtering of identifiers of the measurement.

    It asks every drive for its serial number, so a drive that does not answer makes this slow."""
    reader = collector.Collector(session.root, session.command, session.boot_disk)
    reader.prepare()
    found = reader.system()
    return {"vendor": found["manufacturer"].get("value"), "product": found["product"].get("value")}


class Shared:
    """What both starts answer. Each names its own OPS, and has no method for those of the other.

    machine: what about_machine returned, read before anyone can connect."""
    MODE, OPS = None, ()

    def __init__(self, app, session, machine, patience=10):
        self.app, self.session, self.machine, self.patience = app, session, machine, patience

    def __call__(self, request, state):
        op = request["op"]
        if op not in self.OPS:
            raise Refused("unknown")
        return getattr(self, "op_" + op)(request, state)

    def on_screen(self, call):
        """Runs call on the thread of the screen and returns what it returns.

        A call that the screen did not begin in time never runs, and "busy" says so. One that began and gave no
        answer raises something else: what it did is not known."""
        answer, begun = queue.Queue(), threading.Lock()  # The one who takes the lock decides; it is never released.

        def work():
            if not begun.acquire(blocking=False):
                return
            try:
                answer.put((call(), None))
            except Exception as exc:
                answer.put((None, exc))

        self.app.post(work)
        try:
            result, problem = answer.get(timeout=self.patience)
        except queue.Empty:
            if begun.acquire(blocking=False):
                raise Refused("busy") from None
            raise
        if problem:
            raise problem
        return result

    def home(self):
        return self.app.pages[0][0]

    def op_hello(self, request, state):
        language = request.get("language")
        if language not in ("ja", "en"):
            raise Refused("invalid")
        modules = self.modules(0 if language == "ja" else 1)
        return {"mode": self.MODE, "version": self.session.version, **self.machine, "modules": modules}, None

    def offer(self, state, files):
        state["files"] = {name: data for name, data in files.items() if len(data) <= LARGEST}
        return {"files": [described(name, data) for name, data in state["files"].items()]}, None

    def op_file(self, request, state):
        name = request.get("name")
        data = state.get("files", {}).get(name) if isinstance(name, str) else None
        if data is None:
            raise Refused("notFound")
        return described(name, data), data

    def op_picture(self, request, state):
        def take():
            if self.app.dirty:  # The image may still be that of the page before.
                self.app.draw()
            # The mark belongs to the image, not to the page on top.
            image, secret = self.app.image, self.app.secret
            if secret:
                raise Refused("private")
            return image

        data = io.BytesIO()
        self.on_screen(take).save(data, "PNG")
        data = data.getvalue()
        return described(f"pcm-screen-{self.session.unique_stamp()}.png", data), data


class Operations(Shared):
    """The checking start: nothing here erases anything."""
    MODE, OPS = "check", ("hello", "status", "start", "cancel", "results", "file", "picture")

    def modules(self, language):
        return [{"key": m.KEY, "title": m.TEXT[m.KEY + ".title"][language], "auto": bool(getattr(m, "AUTO", False))}
                for m in self.on_screen(lambda: list(self.home().modules))]

    def may_start(self):
        """Only from the first screen or the connection screen: a person may be busy with another page."""
        return self.app.page is self.home() or getattr(self.app.page, "remote_start", False)

    def what(self, name):
        """The word for a job, found by the title of its page."""
        words = self.app.words
        known = {words("home.all"): "all", words("measure.running"): "measure",
                 **{words(m.KEY + ".title"): m.KEY for m in self.home().modules}}
        return known.get(name, "other")

    def op_status(self, request, state):
        def look():
            session, page, job = self.session, self.app.page, None
            if isinstance(page, JobPage):
                fraction = page.job.fraction
                job = {"what": self.what(page.name), "text": page.job.message,
                       "fraction": None if fraction is None else min(1, max(0, fraction))}
            return {"job": job, "busy": not self.may_start(), "measured": bool(session.condition),
                    "saved": session.saved and bool(session.written), "revision": session.revision,
                    "records": {key: record["status"] for key, record in session.records.items()}}
        return self.on_screen(look), None

    def op_start(self, request, state):
        what = request.get("what")

        def start():
            home = self.home()
            module = next((m for m in home.modules if m.KEY == what and getattr(m, "AUTO", False)), None)
            if what != "all" and module is None:
                raise Refused("invalid")
            if not self.may_start():
                raise Refused("busy")
            if module:
                CheckPage(self.app, self.session, module).start()
            else:
                home.run_all()
        self.on_screen(start)
        return {}, None

    def op_cancel(self, request, state):
        def cancel():
            if isinstance(self.app.page, JobPage):
                self.app.back()  # as the button on the screen: the job is asked to end
        self.on_screen(cancel)
        return {}, None

    def op_results(self, request, state):
        def take():
            if isinstance(self.app.page, JobPage):
                raise Refused("busy")
            if not self.session.condition:
                raise Refused("notMeasured")
            return self.session.snapshot()

        state.pop("files", None)
        # Made on this thread: a drive that does not answer can take many seconds.
        results = self.on_screen(take)
        files = {results.file_name(kind, extension): payload
                 for kind, (extension, payload) in results.payloads().items()}
        files.update(results.screens)
        return self.offer(state, files)
