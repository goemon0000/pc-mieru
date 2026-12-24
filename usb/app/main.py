"""Starts the USB edition in the mode of the boot menu: screen, text, or erase."""
import os
from pathlib import Path
import sys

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
        inputs = Inputs((screen.width, screen.height))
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
        app.draw()
        medium.display("Screen ready")
        if "autopoweroff" in options and options.get("mode") != "erase":
            home.run_all(after=lambda: (medium.display("Saved" if session.saved else "Could not save"), power_off()))
        app.run()
    finally:
        if hasattr(app, "link"):
            app.link.close()  # no network and no server without the screen
        screen.close()


def main():
    options = cmdline_words(Path("/proc/cmdline").read_text())
    if options.get("mode") == "text":
        start_text()
    try:
        run_screen(options)
    except Exception as exc:
        # Only the kind of error: a message could hold a name of this PC.
        medium.display(f"The screen did not start ({type(exc).__name__})")
        if options.get("mode") == "erase":
            medium.display("The erase program ended. Do not take the drive for erased")
            input()
        else:
            start_text()


if __name__ == "__main__":
    main()
