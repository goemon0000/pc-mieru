"""One connection from "start" to "end": the network and the server live and die with its thread."""
import threading

from .network import Network, Problem
from .operations import Operations, about_machine
from .server import Server

MISSES = 5  # checks in a row without the network before it ends: a cable that slips out for a moment is forgiven


class Link:
    """state: off, starting, on, stopping. problem: the word for why it ended by itself.

    operations: what may be asked for. machine: the name of this PC if it is known already, so that no drive
    is asked here. Other keywords go to Server."""

    def __init__(self, app, session, network=None, pause=2, operations=Operations, machine=None, **options):
        self.app, self.session, self.network = app, session, network or Network(session)
        self.pause, self.options, self.operations = pause, options, operations
        self.state, self.problem, self.server, self.thread = "off", None, None, None
        self.ending, self.wake, self.renewing = threading.Event(), threading.Event(), False
        self.wifi, self.layout = None, None  # the wireless network of this connection; the keyboard chosen for passwords
        self.lock, self.machine = threading.Lock(), machine  # lock: for state, which two threads change

    @property
    def connection(self):
        """The number of the connection that is open now, or None."""
        server = self.server
        if self.state != "on" or server is None or server.closed:
            return None
        return server.connection

    def start(self, wifi=None):
        """wifi: the wireless network to use; without it, the wired one."""
        if self.state != "off":
            return
        self.wifi = wifi
        self.state, self.problem, self.renewing = "starting", None, False
        self.ending, self.wake = threading.Event(), threading.Event()
        self.thread = threading.Thread(target=self.work, daemon=True)
        self.thread.start()

    def end(self):
        with self.lock:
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
        return Server(self.session.command, self.operations(self.app, self.session, self.machine), address, prefix,
                      changed=changed, **options)

    def check(self):
        try:
            return self.network.check()
        except Exception:  # A command that failed once says nothing about the network.
            return "lost"

    def work(self):
        ending, wake, problem, misses = self.ending, self.wake, None, 0
        try:
            if self.machine is None:  # Here and not when asked: the other side waits 15 seconds for an answer.
                self.machine = about_machine(self.session)
            found = None if ending.is_set() else self.network.start(ending.is_set, self.wifi)
            if found:
                self.server = self.listen(*found)
            while found and not ending.is_set():
                with self.lock:
                    if not ending.is_set():
                        self.state = "on"
                self.redraw()
                wake.wait(self.pause)
                wake.clear()
                if ending.is_set():
                    break
                if self.server.locked.is_set():
                    problem = "locked"
                    break
                word = self.check()
                if word == "moved":
                    found, word, self.renewing = (found[0], self.network.address, self.network.prefix), None, True
                misses = misses + 1 if word == "lost" else 0
                if word and (word != "lost" or misses >= MISSES):
                    problem = "wifiLost" if word == "lost" and self.wifi else word
                    break
                if self.renewing and not misses:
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
                with self.lock:
                    self.server, self.problem, self.state = None, None if ending.is_set() else problem, "off"
                self.redraw()
