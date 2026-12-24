import json
import types
import unittest
from unittest.mock import patch

import inputs
import modules
import pages
import screen
import session as sessions
import ui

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


def make(found, size=(1366, 768), identity=("8:1", "sda")):
    words = ui.Words()
    words.add(pages.TEXT)
    for module in found:
        words.add(module.TEXT)
    app = ui.App(screen.MemoryScreen(*size), None, words)
    session = sessions.Session(identity=identity)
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
        self.files[name] = json.loads(payload)

    def test_run_all_saves_the_summary_and_the_details(self):
        found = [fake_module("one"), fake_module("two", "raise", "memory"), fake_module("hand", auto=False)]
        app, session, home = make(found)
        press(app, "enter")
        settle(app)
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

    def test_a_failed_save_is_not_called_saved(self):
        app, session, home = make([fake_module()])
        with patch.object(sessions.medium, "save_payload", side_effect=OSError):
            press(app, "enter")
            settle(app)
        self.assertEqual(home.note[0], "home.saveFailed")
        self.assertFalse(session.saved)

    def test_one_check_and_back(self):
        app, session, home = make([fake_module()])
        press(app, "down", "down", "enter")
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
        press(app, "down", "down", "enter", "enter")
        job = app.page
        press(app, "esc")
        self.assertIs(app.page, job)
        settle(app)
        self.assertEqual(session.records["demo"]["status"], "cancelled")
        self.assertIsInstance(app.page, pages.CheckPage)

    def test_a_check_that_breaks_is_shown_without_values(self):
        app, session, _ = make([fake_module(status="raise")])
        press(app, "down", "down", "enter", "enter")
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
            self.assertTrue(all(font.getlength(line) <= 200 for line in lines))


class Rules(unittest.TestCase):
    def test_modules_follow_the_contract(self):
        for module in modules.load():
            with self.subTest(module.__name__):
                self.assertEqual("modules." + module.KEY, module.__name__)
                self.assertIn(module.KIND, (None, "cpu", "memory", "storage", "system", "gpu"))
                self.assertIsInstance(module.AUTO, bool)
                for word in ("title", "about"):
                    self.assertIn(f"{module.KEY}.{word}", module.TEXT)
                self.assertTrue(all(key.startswith(module.KEY + ".") for key in module.TEXT))
                self.assertTrue(callable(module.lines))
                self.assertTrue(callable(module.run) if module.AUTO else True)

    def test_texts_promise_nothing(self):
        for table in [ui.COMMON, pages.TEXT] + [m.TEXT for m in modules.load()]:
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


if __name__ == "__main__":
    unittest.main()
