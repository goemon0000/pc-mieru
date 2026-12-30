"""The USB side of pcmieru-link/1 on loopback, for tests/PcMieru.Link.Tests/RealServerTests.cs.

Real: link/server, operations and service, the pages, the session, the measurement and the sale outputs.
Stand-ins: the screen, the wired network, the checks, every command but openssl, and the USB drive.
With --erase it is the erasing start. Its only drive is a few MiB in memory (Fake in usb/app/tests), and every
program but openssl and everything in /dev is refused.

usage: real_server.py FOLDER_OF_OPENSSL [--check | --erase]. Prints {"port","code"}, then answers each word of stdin."""
import functools
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import time
import types

os.environ["PATH"] = sys.argv[1] + os.pathsep + os.environ["PATH"]
sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "usb" / "app"))

import session as sessions  # noqa: E402  first: it adds the folder of the collector
import collector  # noqa: E402
from link import server as servers, service  # noqa: E402
import modules.link  # noqa: E402
import modules.listing  # noqa: E402
import pages  # noqa: E402
import screen  # noqa: E402
import ui  # noqa: E402

DMI = ("Handle 0x0001, DMI type 1, 27 bytes\nSystem Information\n"
       "\tManufacturer: Example Maker\n\tProduct Name: Example Model\n")


def command(args):
    if args[0] == "openssl":
        return collector.run(args)
    if args == ["dmidecode"]:
        return DMI
    raise collector.Unavailable("unsupported")


class Network:
    address = "127.0.0.1"

    def start(self, cancelled, wifi=None):
        return None, self.address, 8

    def check(self):
        return None

    def stop(self):
        pass


def check_module(key, auto, gate):
    def run(session, t, progress, cancelled):
        progress("working", 0.25)
        while not gate.wait(0.02):
            if cancelled():
                return {"status": "cancelled", "seconds": 1}
        return {"status": "passed", "seconds": 2}

    return types.SimpleNamespace(KEY=key, KIND="cpu", AUTO=auto, run=run, lines=lambda record, t: [],
                                 TEXT={key + ".title": ("見本 " + key, "Sample " + key), key + ".about": ("説明", "About")})


def checking(folder, gate, keep):
    """The pages of the checking start, with the connection screen on top."""
    found = [check_module("demo", True, gate), check_module("hand", False, gate), modules.link]
    words = ui.Words()
    words.add(pages.TEXT)
    for module in found + [modules.listing]:
        words.add(module.TEXT)
    app = ui.App(screen.MemoryScreen(1366, 768), None, words)
    (folder / "sys/dev/block/8_1").mkdir(parents=True)
    sessions.medium.save_payload = keep
    session = sessions.Session(folder, command, identity=("8_1", "sda"))
    session.outputs.update(modules.listing.OUTPUTS)
    home = pages.HomePage(app, session, found)
    app.open(home)
    app.link = service.Link(app, session, Network(), pause=0.2, run_dir=str(folder))
    app.open(modules.link.page(app, session))
    return app, session, {}


def erasing(folder, gate, keep):
    """The same of the erasing start. The gate holds an erasure before its first command to the drive."""
    import subprocess
    from erase import pages as erase_pages
    from tests import test_erase_run

    run, popen = subprocess.run, subprocess.Popen
    # Its setUp makes the drive, and refuses real programs and devices from here to the end of this process.
    drive = test_erase_run.Base("run")
    drive.setUp()

    def only_openssl(real):
        def guard(args, *more, **options):
            if args[0] != "openssl":
                raise AssertionError("real command")
            return real(args, *more, **options)
        return guard

    subprocess.run, subprocess.Popen = only_openssl(run), only_openssl(popen)
    sessions.medium.save_payload = keep
    erase_pages.gigabytes = lambda facts: 256  # the drive is too small for a size in GB
    erase = erase_pages.Desk.erase

    def held(desk, *args, **options):
        gate.wait()
        return erase(desk, *args, **options)

    erase_pages.Desk.erase = held
    session = drive.session
    session.command, session.identity = command, ("8:240", "sdz")
    words = ui.Words()
    words.add(pages.TEXT)
    app = ui.App(screen.MemoryScreen(1366, 768), None, words)
    home = erase_pages.start(app, session, drive.fake)
    app.open(home)
    while home.refresh:
        app.step()
        time.sleep(0.005)
    # The page itself chooses what may be asked for; only the network is another.
    service.Link = functools.partial(service.Link, network=Network(), pause=0.2, run_dir=str(folder))
    home.connect()

    def press(name):
        page = app.page
        next(w for w in page.body() + page.buttons() if getattr(w, "id", None) == name).action()

    def confirm():
        press("drive0")
        for digit in "256":
            app.handle(("key", digit, 0, 1))

    def allow():
        confirm()
        press("allow")
        if not isinstance(app.page, erase_pages.PermitPage):
            raise RuntimeError("no permission")

    return app, session, {"confirm": confirm, "allow": allow, "back": app.back}


def main(folder, start):
    gate, saved = threading.Event(), {}

    def keep(payload, name, identity, step=None, overwrite=False):  # the USB drive
        if name in saved and not overwrite:
            raise FileExistsError()
        saved[name] = payload

    app, session, presses = start(folder, gate, keep)
    link = app.link
    app.draw()
    link.start()

    def on_screen(call):
        done, problem = threading.Event(), []

        def work():
            try:
                call()
            except Exception as exc:
                problem.append(exc)
            done.set()

        app.post(work)
        if not done.wait(60):
            raise TimeoutError()
        if problem:
            raise problem[0]

    def cut():
        with link.server.lock:
            for handle in link.server.open:
                servers.shut(handle)

    words_of_stdin = {
        "hold": gate.clear,
        "release": gate.set,
        "home": lambda: on_screen(lambda: app.close(app.pages[1][0])),
        "shot": lambda: on_screen(lambda: (app.draw(), session.save_screen(app.image))),
        "cut": cut,
        "end": link.close,
        **{word: functools.partial(on_screen, call) for word, call in presses.items()},
    }
    finished = threading.Event()

    def control():
        try:
            while link.server is None or link.state != "on":
                if link.problem:
                    return
                time.sleep(0.02)
            print(json.dumps({"port": link.server.port, "code": link.server.code}), flush=True)
            for line in sys.stdin:
                words_of_stdin[line.strip()]()
                print(json.dumps({"done": line.strip()}), flush=True)
        finally:
            finished.set()

    threading.Thread(target=control, daemon=True).start()
    try:
        while not finished.is_set():
            app.step()
            time.sleep(0.005)
    finally:
        gate.set()
        link.end()
        while link.thread.is_alive():
            app.step()
            time.sleep(0.005)
    return 1 if link.problem else 0


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="pcmieru-real-server-") as temporary:
        if "--check" in sys.argv:
            ui.Fonts(1).get(16)
            collector.run(["openssl", "version"])
            sys.exit(0)
        sys.exit(main(Path(temporary), erasing if "--erase" in sys.argv else checking))
