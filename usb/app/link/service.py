"""One connection from "start" to "end": the network and the server live and die with its thread."""
import threading

from .network import Network, Problem
from .operations import Operations
from .server import Server


class Link:
    """state: off, starting, on, stopping. problem: the word for why it ended by itself.

    Other keywords go to Server."""

    def __init__(self, app, session, network=None, pause=2, **options):
        self.app, self.session, self.network = app, session, network or Network(session)
        self.pause, self.options = pause, options
        self.state, self.problem, self.server, self.thread = "off", None, None, None
        self.ending, self.wake, self.renewing = threading.Event(), threading.Event(), False

    def start(self):
        if self.state != "off":
            return
        self.state, self.problem, self.renewing = "starting", None, False
        self.ending, self.wake = threading.Event(), threading.Event()
        self.thread = threading.Thread(target=self.work, daemon=True)
        self.thread.start()

    def end(self):
        if self.state != "off":
            self.state = "stopping"
            self.ending.set()
            self.wake.set()

    def renew(self):
        """A new code, port and key; who is connected is cut."""
        if self.state == "on":
            self.renewing = True
            self.wake.set()

    def close(self):
        """End, and wait until the network is down."""
        self.end()
        if self.thread:
            self.thread.join(20)

    def redraw(self):
        self.app.post(lambda: setattr(self.app, "dirty", True))

    def listen(self, card, address, prefix):
        def changed():
            if self.server and self.server.locked.is_set():
                self.wake.set()
            self.redraw()

        options = {"device": card, **self.options}
        return Server(self.session.command, Operations(self.app, self.session), address, prefix,
                      changed=changed, **options)

    def work(self):
        ending, wake, problem = self.ending, self.wake, None
        try:
            found = self.network.start(ending.is_set)
            if found:
                self.server = self.listen(*found)
            while found and not ending.is_set():
                self.state = "on"
                self.redraw()
                wake.wait(self.pause)
                wake.clear()
                if ending.is_set():
                    break
                if self.server.locked.is_set():
                    problem = "locked"
                    break
                problem = self.network.check()
                if problem:
                    break
                if self.renewing:
                    self.renewing = False
                    self.server.close()
                    self.server = self.listen(*found)
        except Problem as exc:
            problem = exc.word
        except Exception:  # A command that is missing or failed; its text is not shown.
            problem = "failed"
        finally:
            try:
                if self.server:
                    self.server.close()
                self.network.stop()
            finally:
                self.server, self.problem, self.state = None, None if ending.is_set() else problem, "off"
                self.redraw()
