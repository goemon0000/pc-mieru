import datetime
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import types
import unittest
from unittest.mock import patch

from PIL import Image

import erase.pages
import inputs
import modules
import pages
import screen
import session as sessions
import ui

# ConditionTests.cs reads the same file.
SAMPLE = Path(__file__).resolve().parents[3] / "tests/Shared/condition/parts/checks-from-usb.json"
BANNED = ("保証", "診断", "guarantee", "diagnos")


def fake_module(key="demo", status="passed", kind="cpu", auto=True):
    def run(session, t, progress, cancelled):
        progress(t(key + ".title"), 0.5)
        if status == "raise":
            raise OSError("SECRET")
        return {"status": status, "seconds": 2}
    return types.SimpleNamespace(KEY=key, KIND=kind, AUTO=auto, run=run,
                                 TEXT={key + ".title": ("見本", "Demo"), key + ".about": ("説明", "About")},
                                 lines=lambda record, t: [("時間", str(record["seconds"]), "")])


def make(found, size=(1366, 768), identity=("8_1", "sda")):
    words = ui.Words()
    words.add(pages.TEXT)
    for module in found:
        words.add(module.TEXT)
    app = ui.App(screen.MemoryScreen(*size), None, words)
    # A fake /sys with the USB drive of this start in it. Windows has no ":" in file names, hence "8_1".
    folder = tempfile.TemporaryDirectory()
    (Path(folder.name) / "sys/dev/block/8_1").mkdir(parents=True)
    session = sessions.Session(Path(folder.name), identity=identity)
    session.folder = folder
    session.collected = {"format": "pcm-condition/1", "measuredAtUtc": "2026-12-24T00:00:00Z", "checks": []}
    home = pages.HomePage(app, session, found)
    app.open(home)
    app.draw()
    return app, session, home


def press(app, *names):
    for name in names:
        app.handle(("key", name, 0, 1))
        app.draw()


def settle(app):
    while app.page.refresh:
        app.page.job.thread.join(5)
        app.step()


class Flow(unittest.TestCase):
    def setUp(self):
        def measure(session, progress=None):
            session.condition, session.saved = session.collected, False
        self.files = {}
        for target in (patch.object(sessions.Session, "measure", measure),
                       patch.object(sessions.medium, "save_payload", self.keep),
                       patch.object(sessions.medium, "serialize", sessions.serialize)):
            target.start()
            self.addCleanup(target.stop)

    def keep(self, payload, name, identity, step=None, overwrite=False):
        if name in self.files and not overwrite:
            raise FileExistsError()
        self.files[name] = json.loads(payload) if name.endswith("json") else payload

    def test_run_all_saves_the_summary_and_the_details(self):
        found = [fake_module("one"), fake_module("two", "raise", "memory"), fake_module("hand", auto=False)]
        app, session, home = make(found)
        press(app, "enter")
        settle(app)
        self.assertIsInstance(app.page, pages.ResultsPage)
        press(app, "esc")
        self.assertIs(app.page, home)
        self.assertEqual(home.note, ("home.saved", "good"))
        self.assertEqual({n[:14] for n in self.files}, {"pcm-condition-", "pcm-checkup-20"})
        condition = self.files["pcm-condition-20261224-000000.json"]
        self.assertEqual([(c["kind"], c["outcome"], c["verdict"]) for c in condition["checks"]],
                         [("cpu", "completed", "ok"), ("memory", "failed", "unavailable")])
        self.assertNotIn("SECRET", json.dumps(self.files))
        # The measurement itself stays clean, so saving again does not add the entries twice.
        session.record(found[2], {"status": "attention"})
        session.save()
        self.assertEqual(len(self.files), 2)
        self.assertEqual(len(self.files["pcm-condition-20261224-000000.json"]["checks"]), 3)

    def beside_modules(self, run, first="passed"):
        """cpu, memory, and drives that runs beside them."""
        found = [fake_module("cpu", first), fake_module("memory"), fake_module("drives", kind="storage")]
        found[2].BESIDE, found[2].run = ("cpu", "memory"), run
        return found

    def test_the_drives_are_read_while_the_others_run(self):
        begun, told, seen = threading.Event(), [], []

        def drives(session, t, progress, cancelled, others=None):
            progress("reading", 0.25)
            seen.append(others.is_set())
            begun.set()
            self.assertTrue(others.wait(5))
            return {"status": "attention"}
        found = self.beside_modules(drives)
        found[0].run = lambda session, t, progress, cancelled: (
            begun.wait(5), progress("working", 0.5), {"status": "passed"})[-1]
        app, session, home = make(found)
        session.run_all(found, app.words, lambda text, part=None: told.append((threading.current_thread(), text, part)),
                        lambda: False)
        self.assertEqual(seen, [False])
        self.assertEqual([(k, r["status"], r.get("beside")) for k, r in session.records.items()],
                         [("cpu", "passed", ["drives"]), ("memory", "passed", ["drives"]), ("drives", "attention", None)])
        self.assertEqual({thread for thread, _, _ in told}, {threading.current_thread()})
        self.assertIn("1/3  見本\nworking\n見本: 25%", [text for _, text, _ in told])
        parts = [part for _, _, part in told if part is not None]
        self.assertEqual(sorted(parts), parts)
        self.assertEqual(len(self.files), 2)

    def test_what_runs_beside_waits_for_the_rest_temperature(self):
        waited = []

        def drives(session, t, progress, cancelled, others=None):
            waited.append(session.clock())
            return {"status": "passed"}
        found = self.beside_modules(drives)
        now = [0.0]
        found[0].QUIET_SECONDS = 21
        done = threading.Event()
        found[0].run = lambda *args: (done.wait(5), {"status": "passed"})[-1]
        app, session, home = make(found)

        def sleep(seconds):
            now[0] += seconds
            if now[0] > 22:
                done.set()
        session.sleep, session.clock = sleep, lambda: now[0]
        session.run_all(found, app.words, lambda *args: None, lambda: False)
        self.assertGreaterEqual(waited[0], 21)

    def test_a_stop_keeps_what_the_drives_found(self):
        begun, stop = threading.Event(), []

        def drives(session, t, progress, cancelled, others=None):
            begun.set()
            while not cancelled():
                time.sleep(0.001)
            return {"status": "failed"}
        found = self.beside_modules(drives)
        found[0].run = lambda *args: (begun.wait(5), stop.append(1), {"status": "cancelled"})[-1]
        app, session, home = make(found)
        session.run_all(found, app.words, lambda *args: None, lambda: bool(stop))
        self.assertEqual({k: r["status"] for k, r in session.records.items()}, {"cpu": "cancelled", "drives": "failed"})
        self.assertEqual(len(self.files), 2)

    def test_a_broken_check_beside_the_others_loses_only_itself(self):
        def drives(session, t, progress, cancelled, others=None):
            raise KeyError("SECRET")
        found = self.beside_modules(drives, "raise")
        app, session, home = make(found)
        session.run_all(found, app.words, lambda *args: None, lambda: False)
        self.assertEqual([r["status"] for r in session.records.values()], ["error", "passed", "error"])
        self.assertNotIn("SECRET", json.dumps(self.files))

    def test_alone_it_runs_as_before(self):
        given = []
        found = self.beside_modules(lambda *args, **kw: given.append(kw) or {"status": "passed"})[2:]
        app, session, home = make(found)
        session.run_all(found, app.words, lambda *args: None, lambda: False)
        self.assertEqual(given, [{}])

    def test_checks_are_written_as_the_sample_that_the_windows_version_reads(self):
        session = sessions.Session(identity=("8:1", "sda"), now=lambda: datetime.datetime(2026, 12, 22, tzinfo=datetime.timezone.utc))
        session.version = "0.10.0"
        session.condition = {"format": "pcm-condition/1", "measuredAtUtc": "2026-12-22T00:00:00Z", "checks": []}
        for at, (status, kind) in enumerate(zip(sessions.STATUSES, ("cpu", "memory", "storage", "system", "gpu", "cpu"))):
            session.record(fake_module(f"c{at}", kind=kind), {"status": status, "seconds": 2.6})
        self.assertEqual(session.condition_document()["checks"], json.loads(SAMPLE.read_text(encoding="utf-8")))

    def test_a_failed_save_is_not_called_saved(self):
        app, session, home = make([fake_module()])
        with patch.object(sessions.medium, "save_payload", side_effect=OSError):
            press(app, "enter")
            settle(app)
        self.assertEqual(home.note[0], "home.saveFailed")
        self.assertFalse(session.saved)
        with patch.object(sessions.medium, "save_payload", side_effect=OSError):
            home.save()
            settle(app)
        self.assertEqual(home.note[0], "home.saveFailed")

    def test_one_broken_output_does_not_lose_the_others(self):
        app, session, home = make([fake_module()])

        def broken(session):
            raise KeyError("SECRET")
        session.outputs = {"broken": ("txt", broken), "listing": ("txt", lambda s: b"text")}
        press(app, "enter")
        settle(app)
        self.assertEqual(home.note[0], "home.saveFailed")
        self.assertFalse(session.saved)
        self.assertEqual(sorted(n.split("-")[1] for n in self.files), ["checkup", "condition", "listing"])
        del session.outputs["broken"]
        session.save()
        self.assertTrue(session.saved)
        self.assertEqual(len(self.files), 3)

    def picture(self, app, *keys):
        press(app, *keys)
        for thread in threading.enumerate():
            if thread is not threading.current_thread():
                thread.join(5)
        app.step()

    def test_pictures_of_the_screen(self):
        app, session, home = make([fake_module()])
        app.capture = session.save_screen
        app.draw()
        self.picture(app, "f12")
        self.assertEqual(app.notice, ("ui.pictureSaved", "good"))
        self.picture(app, "print")
        names = list(self.files)
        self.assertEqual(len(names), 2)
        self.assertTrue(all(n.startswith("pcm-screen-") for n in names))
        image = Image.open(io.BytesIO(self.files[names[0]]))
        self.assertEqual((image.format, image.size), ("PNG", (1366, 768)))
        # The place in the header does the same.
        app.notice = ("", "")
        app.draw()
        app.handle(("to", app.corner[0] + 5, app.corner[1] + 5))
        app.handle(("press",))
        self.picture(app)
        self.assertEqual(len(self.files), 2)
        app.handle(("release",))
        self.picture(app)
        self.assertEqual(len(self.files), 3)

    def test_no_picture_of_a_private_page(self):
        app, session, home = make([fake_module()])
        app.capture = session.save_screen
        home.private = True
        app.draw()
        self.picture(app, "f12")
        self.assertEqual(self.files, {})
        self.assertIsNone(app.corner)

    def test_a_failed_picture_is_not_called_saved(self):
        app, session, home = make([fake_module()])
        app.capture = session.save_screen
        with patch.object(sessions.medium, "save_payload", side_effect=OSError):
            self.picture(app, "f12")
        self.assertEqual(app.notice, ("ui.pictureFailed", "danger"))

    def test_a_pulled_usb_drive_is_named(self):
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                app, session, home = make([fake_module()], size)
                app.words.language = language
                app.capture = session.save_screen
                session.path("/sys/dev/block/8_1").rmdir()
                with patch.object(sessions.medium, "save_payload", side_effect=ValueError):
                    self.picture(app, "f12")
                    self.assertEqual(app.notice, ("home.usbGone", "danger"), (size, language))
                    # Too long for the header: below it, and the page starts further down.
                    band = app.hits[0][1]
                    app.notice = ("", "")
                    app.draw()
                    self.assertLess(app.hits[0][1][1], band[1], (size, language))
                    press(app, "enter")
                    settle(app)
                self.assertEqual(home.note, ("home.usbGone", "danger"), (size, language))
                with patch.object(sessions.medium, "save_payload", side_effect=ValueError):
                    home.save()
                    settle(app)
                self.assertEqual(home.note, ("home.usbGone", "danger"), (size, language))

    def test_a_picture_waits_for_a_save(self):
        session = sessions.Session(identity=("8:1", "sda"))
        with session.writing:
            thread = threading.Thread(target=session.save_screen, args=(Image.new("RGB", (4, 4)),))
            thread.start()
            thread.join(0.2)
            self.assertEqual(self.files, {})
        thread.join(5)
        self.assertEqual(len(self.files), 1)

    def test_one_check_and_back(self):
        app, session, home = make([fake_module()])
        press(app, "right", "enter")
        self.assertIsInstance(app.page, pages.CheckPage)
        press(app, "enter")
        settle(app)
        self.assertEqual(session.records["demo"]["status"], "passed")
        press(app, "esc")
        self.assertIs(app.page, home)
        press(app, "esc")
        self.assertIs(app.page, home)

    def test_stop_waits_for_the_job(self):
        module = fake_module()

        def run(session, t, progress, cancelled):
            while not cancelled():
                pass
            return {"status": "cancelled", "seconds": 1}
        module.run = run
        app, session, _ = make([module])
        press(app, "right", "enter", "enter")
        job = app.page
        press(app, "esc")
        self.assertIs(app.page, job)
        settle(app)
        self.assertEqual(session.records["demo"]["status"], "cancelled")
        self.assertIsInstance(app.page, pages.CheckPage)

    def test_a_check_that_breaks_is_shown_without_values(self):
        app, session, _ = make([fake_module(status="raise")])
        press(app, "right", "enter", "enter")
        settle(app)
        self.assertEqual(session.records["demo"]["status"], "error")
        self.assertIsInstance(app.page, pages.CheckPage)

    def test_mouse(self):
        app, session, _ = make([fake_module()])
        widget, box = next((w, b) for w, b in app.hits if w.id == "demo")
        app.handle(("to", box[0] + 5, box[1] + 5))
        app.handle(("press",))
        app.handle(("release",))
        self.assertIsInstance(app.page, pages.CheckPage)

    def test_a_click_before_the_next_drawing_presses_nothing(self):
        app, session, _ = make([fake_module()])
        widget, box = next((w, b) for w, b in app.hits if w.id == "demo")
        app.handle(("to", box[0] + 5, box[1] + 5))
        page = pages.MessagePage(app, "", "")
        app.open(page)
        app.handle(("press",))
        app.handle(("release",))
        self.assertIs(app.page, page)

    def test_an_unknown_status_is_refused(self):
        with self.assertRaises(ValueError):
            sessions.Session().record(fake_module(), {"status": "fine"})


class Look(unittest.TestCase):
    def test_every_page_fits_at_every_size_in_both_languages(self):
        for size in ((640, 480), (800, 600), (1024, 600), (1366, 768), (3840, 2160)):
            for language in ("ja", "en"):
                app, session, home = make(modules.load() + [fake_module()], size)
                app.words.language = language
                app.draw()
                for widget, box in app.hits:
                    if box:
                        self.assertGreaterEqual(box[0], 0, (size, language, widget.id))
                        self.assertLessEqual(box[2], size[0], (size, language, widget.id))

    def test_wrap_keeps_every_character(self):
        font = ui.Fonts(1).get(16)
        for text in ("内蔵ドライブには書き込みません。" * 5, "one two three four five six seven " * 4, "x" * 200):
            lines = ui.wrap(text, font, 200)
            self.assertEqual("".join(lines).replace(" ", ""), text.replace(" ", ""))
            self.assertTrue(all(font.getlength(line.rstrip(" ")) <= 200 for line in lines))


class Rules(unittest.TestCase):
    def test_home_names_the_boot_entry_that_erases(self):
        # Home says nothing is written here, so it must also say where erasing is, by its real menu name.
        grub = (Path(__file__).resolve().parents[2] / "build" / "grub.cfg").read_text(encoding="utf-8")
        self.assertIn("PCMieru USB - Erase drives'", grub)
        app, _, _ = make([fake_module()])
        for language, text in zip(("ja", "en"), pages.TEXT["home.about"]):
            self.assertIn("Erase drives", text)
            app.words.language = language
            with patch.object(ui.Label, "draw", autospec=True) as draw:
                app.draw()
            self.assertIn(text, [call.args[0].text for call in draw.call_args_list])  # it is on the screen

    def test_modules_follow_the_contract(self):
        for module in modules.load():
            with self.subTest(module.__name__):
                self.assertEqual("modules." + module.KEY, module.__name__)
                self.assertIn(module.KIND, (None, "cpu", "memory", "storage", "system", "gpu"))
                self.assertIsInstance(module.AUTO, bool)
                for word in ("title", "about"):
                    self.assertIn(f"{module.KEY}.{word}", module.TEXT)
                self.assertTrue(all(key.startswith(module.KEY + ".") for key in module.TEXT))
                self.assertIn(getattr(module, "GROUP", "check"), pages.GROUPS)
                self.assertTrue(callable(getattr(module, "run", None)) or callable(getattr(module, "page", None)))
                # A module with a result shows it; "All checks" needs a result.
                self.assertTrue(callable(getattr(module, "lines", None)) or not module.AUTO)
                for name, (extension, build) in getattr(module, "OUTPUTS", {}).items():
                    self.assertRegex(name, r"\A[a-z]+\Z")
                    self.assertIn(extension, ("json", "txt", "png"))
                    self.assertTrue(callable(build))

    def test_texts_promise_nothing(self):
        for table in [ui.COMMON, pages.TEXT, erase.TEXT, erase.pages.TEXT] + [m.TEXT for m in modules.load()]:
            for key, pair in table.items():
                self.assertEqual(len(pair), 2, key)
                self.assertTrue(all(pair), key)
                for word in BANNED:
                    self.assertNotIn(word, " ".join(pair).lower(), key)

    def test_kernel_arguments(self):
        self.assertEqual(sessions.cmdline_words("quiet pcmieru.mode=erase pcmieru.autopoweroff xpcmieru.mode=text"),
                         {"mode": "erase", "autopoweroff": ""})


class Devices(unittest.TestCase):
    def test_unknown_color_layout_is_refused(self):
        var = screen.VarInfo()
        var.bits = 32
        var.red.offset, var.green.offset, var.blue.offset = 16, 8, 0
        self.assertEqual(screen.raw_mode(var), "BGRX")
        var.red.offset = 20
        with self.assertRaises(OSError):
            screen.raw_mode(var)

    def feed(self, pointer, *events):
        out = []
        for event in events:
            out += pointer.feed(*event)
        return out

    def test_touchpad_tap_is_a_click_and_a_slide_is_not(self):
        now = [0.0]
        pad = inputs.Pointer("pad", (0, 1000), (0, 600), (1366, 768), lambda: now[0])
        down = ((3, 0, 500), (3, 1, 300), (1, 0x14A, 1), (0, 0, 0))
        up = ((1, 0x14A, 0), (0, 0, 0))
        self.assertEqual(self.feed(pad, *down), [])
        now[0] = 0.1
        self.assertEqual(self.feed(pad, *up), [("press",), ("release",)])
        self.feed(pad, *down)
        moved = self.feed(pad, (3, 0, 600), (0, 0, 0))
        self.assertEqual(moved[0][0], "move")
        self.assertGreater(moved[0][1], 0)
        self.assertEqual(self.feed(pad, *up), [])

    def test_touchscreen_moves_before_it_presses(self):
        touch = inputs.Pointer("screen", (0, 1000), (0, 1000), (101, 101))
        self.assertEqual(self.feed(touch, (1, 0x14A, 1), (3, 0, 1000), (3, 1, 500), (0, 0, 0)),
                         [("to", 100, 50), ("press",)])

    def test_right_button_is_not_a_left_press(self):
        mouse = inputs.Pointer("mouse")
        self.assertEqual(self.feed(mouse, (1, 0x111, 1), (0, 0, 0), (1, 0x111, 0), (0, 0, 0)), [("right", 1), ("right", 0)])

    def test_dropped_events_do_not_leave_a_key_held(self):
        with tempfile.TemporaryDirectory() as folder:
            source = inputs.Inputs((100, 100), Path(folder))
        source.devices[7] = ("event7", inputs.Pointer("mouse"))
        self.assertEqual(source.take(7, 1, 42, 1), [("key", "shift", 42, 1)])
        self.assertTrue(source.shift)
        source.take(7, 1, 30, 1)
        self.assertEqual(source.take(7, 0, inputs.SYN_DROPPED, 0), [])
        self.assertEqual(source.take(7, 1, 31, 1), [], "Half a report was used.")
        with patch.object(inputs, "_released", lambda fd, down: sorted(down - {30})):
            self.assertEqual(source.take(7, 0, 0, 0), [("key", "shift", 42, 0)])
        self.assertFalse(source.shift)
        self.assertEqual(source.take(7, 1, 30, 0), [("key", "a", 30, 0)])

    def test_what_a_person_saw_is_not_called_a_measurement(self):
        self.assertEqual(pages.status_key({"status": "passed", "by": "person"}), "status.seen")
        self.assertEqual(pages.status_key({"status": "passed"}), "status.passed")
        self.assertEqual(pages.status_key({"status": "attention", "by": "person"}), "status.attention")


if __name__ == "__main__":
    unittest.main()
