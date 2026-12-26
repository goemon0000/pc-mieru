"""Starts the USB edition in the mode of the boot menu: screen, text, or erase."""
import os
from pathlib import Path
import signal
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))

from session import Session, cmdline_words, medium  # noqa: E402

TEXT_PROGRAM = Path(__file__).resolve().parent.parent / "collector/main.py"


def start_text():
    """The text program needs nothing but a console, so it is also the way out when the screen fails."""
    os.execv(sys.executable, [sys.executable, "-B", str(TEXT_PROGRAM)])


def power_off():
    medium.run(["systemctl", "poweroff"])


def run_screen(options):
    from inputs import Inputs
    from pages import TEXT, HomePage
    from screen import Framebuffer
    from ui import App, Words
    import modules

    screen, app = Framebuffer(), None
    try:
        inputs = Inputs((screen.width, screen.height), rotation=screen.rotation)
        words = Words()
        words.add(TEXT)
        app = App(screen, inputs, words)
        app.power_off = power_off
        identity = disk = None
        try:
            device, disk, readonly = medium.live_medium()
            identity = (device, disk) if readonly else None
        except (OSError, ValueError):
            pass
        session = Session(boot_disk=disk, identity=identity)
        if identity:
            app.capture = session.save_screen
        if options.get("mode") == "erase":
            from erase import pages as erase_pages
            home = erase_pages.start(app, session)
        else:
            found = modules.load()
            for module in found:
                words.add(module.TEXT)
                session.outputs.update(getattr(module, "OUTPUTS", {}))
            home = HomePage(app, session, found)
        app.open(home)
        threading.Thread(target=home.watch_power, daemon=True).start()
        app.draw()
        medium.display("Screen ready")
        if "autopoweroff" in options and options.get("mode") != "erase":
            home.run_all(after=lambda: (medium.display("Saved" if session.saved else "Could not save"), power_off()))
        try:
            app.run()
        except Exception:
            if options.get("mode") == "erase":
                options["erasing"] = True  # until it is known to have ended
                try:  # Stop listening first. It does not wait, so that the console speaks at once.
                    app.link.end()
                except Exception:  # There is no connection, or it is broken: the erasure comes first.
                    pass
                try:
                    screen.close()
                except Exception:  # A broken screen must not end the wait for the erasure.
                    pass
                options["erasing"] = erase_pages.outlast(home, medium.display)
            raise
    finally:
        if hasattr(app, "link"):
            try:
                app.link.close()  # no network and no server without the screen
            except Exception:  # It must not replace the problem that ended the screen.
                pass
        screen.close()


def main():
    from inputs import LIZARD, lizard_mode
    lizard_mode(Path(LIZARD), True)  # A previous start may have died on the gamepad page.
    options = cmdline_words(Path("/proc/cmdline").read_text())
    if options.get("mode") == "text":
        start_text()
    if options.get("mode") == "erase":
        # Ctrl+C reaches this program when the screen has broken and the text console is back.
        for number in (signal.SIGINT, signal.SIGQUIT, signal.SIGTSTP, signal.SIGHUP):
            signal.signal(number, signal.SIG_IGN)
    try:
        run_screen(options)
    except Exception as exc:
        # Only the kind of error: a message could hold a name of this PC.
        if options.get("mode") != "erase":
            medium.display(f"The screen did not start ({type(exc).__name__})")
            start_text()
        medium.display(f"The screen stopped ({type(exc).__name__}). No erasing will start now")
        if not options.get("erasing"):
            medium.display("To turn this PC off, hold its power button")
        while True:
            signal.pause()


if __name__ == "__main__":
    main()
