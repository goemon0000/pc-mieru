import json
import signal
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import inputs
from modules import gamepad
import pages
import screen
import session
from tests.test_erase_pages import main
import ui


class Controllers(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.now = 1
        self.session = session.Session(root=folder.name, clock=lambda: self.now)
        self.file = self.session.path(inputs.LIZARD)
        self.file.parent.mkdir(parents=True)
        self.file.write_text("Y")
        words = ui.Words()
        words.add(pages.TEXT)
        words.add(gamepad.TEXT)
        self.source = inputs.Inputs((1280, 800), Path(folder.name))
        self.device = inputs.Gamepad([0x130, 0x131, 0x221], {0: (7, -100, 100), 1: (0, -100, 100), 2: (0, 0, 255)})
        self.source.devices[7] = "event7", self.device
        self.source.read = lambda timeout: []
        self.app = ui.App(screen.MemoryScreen(1280, 800), self.source, words, clock=lambda: self.now)
        self.home = pages.HomePage(self.app, self.session, [gamepad])
        self.app.open(self.home)
        self.page = gamepad.page(self.app, self.session)
        self.assertEqual(self.file.read_text(), "Y")

    def open(self):
        self.app.open(self.page)
        self.app.draw()
        self.assertEqual(self.file.read_text(), "N")

    def send(self, kind, code, value, fd=7):
        for event in self.source.take(fd, kind, code, value):
            self.app.handle(event)
        self.app.draw()

    def test_controller_alone_can_finish_and_answer(self):
        self.open()
        self.send(1, 0x131, 1)
        self.now += 1.99
        self.app.step()
        self.assertIs(self.app.page, self.page)
        self.now += .3
        self.app.step()
        self.app.step()
        self.assertIsInstance(self.app.page, pages.MessagePage)
        self.send(1, 0x131, 0)
        self.send(1, 0x221, 1)
        self.send(1, 0x130, 1)
        self.assertEqual(self.session.records["gamepad"]["answer"], "noProblem")
        self.assertIs(self.app.page, self.home)
        self.assertEqual(self.file.read_text(), "Y")

    def test_only_declared_controls_and_observed_ranges(self):
        other = inputs.Gamepad([0x130], {})
        self.source.devices[8] = "event8", other
        self.open()
        self.send(1, 0x130, 1, 8)
        self.assertIn("south", self.page.controllers[other].held)
        self.send(1, 0x130, 0, 8)
        self.assertFalse(self.page.controllers[other].held)
        self.send(3, 0, -90)
        self.send(3, 0, 65)
        self.send(3, 2, 255)
        self.app.handle(("key", "esc", 1, 1))
        self.app.draw()
        next(w for w, _ in self.app.hits if w.id == "somethingWrong").action()
        record = self.session.records["gamepad"]
        self.assertEqual((record["by"], record["status"]), ("person", "attention"))
        first, second = record["devices"]
        self.assertEqual(first["axes"]["x"], {"rest": .07, "min": -.9, "max": .65})
        self.assertEqual(first["axes"]["z"]["max"], 1)
        self.assertEqual(first["pressed"], [])
        self.assertEqual(second, {**other.info(), "buttons": ["south"], "pressed": ["south"], "axes": {}})
        json.dumps(record)
        self.assertTrue(gamepad.lines(record, self.app.words))

    def test_buttons_left_alone_are_only_partly_checked(self):
        self.open()
        for code in (0x130, 0x131):
            self.send(1, code, 1)
            self.send(1, code, 0)
        self.page.answer("noProblem")
        self.assertTrue(gamepad.partly(self.session.records["gamepad"]))
        self.assertEqual(self.home.status(gamepad), (self.app.words("status.partly"), ""))
        self.open()
        for code in (0x130, 0x131, 0x221):
            self.send(1, code, 1)
            self.send(1, code, 0)
        self.page.answer("noProblem")
        self.assertFalse(gamepad.partly(self.session.records["gamepad"]))

    def test_no_gamepad(self):
        self.source.devices.clear()
        self.session.records["gamepad"] = before = {"status": "passed"}
        self.open()
        self.assertIs(self.session.records["gamepad"], before)  # An earlier answer is kept.
        self.assertEqual(self.page.body()[0].text, self.app.words("gamepad.none"))
        self.app.back()
        self.assertEqual(self.file.read_text(), "Y")

    def test_click_and_close_from_below(self):
        parent = ui.Page(self.app)
        self.app.open(parent)
        self.open()
        box = next(b for w, b in self.app.hits if w.id == "finish")
        for event in (("to", box[0] + 1, box[1] + 1), ("press",), ("release",)):
            self.app.handle(event)
        self.assertIsInstance(self.app.page, pages.MessagePage)
        self.app.close(parent)
        self.assertEqual(self.file.read_text(), "Y")

    def test_restore_on_drawing_exception(self):
        self.open()
        self.app.dirty = True
        with patch.object(self.page, "body", side_effect=ValueError):
            with self.assertRaises(ValueError):
                self.app.run()
        self.assertEqual(self.file.read_text(), "Y")

    def test_restore_on_app_end_with_question_open(self):
        self.open()
        self.app.handle(("key", "enter", 28, 1))
        self.assertIsInstance(self.app.page, pages.MessagePage)
        self.app.done = True
        self.app.run()
        self.assertEqual(self.file.read_text(), "Y")

    def test_service_stop_restores_emulation_and_signal_handlers(self):
        previous = signal.getsignal(signal.SIGTERM)
        self.open()
        def stop(timeout):
            signal.getsignal(signal.SIGTERM)(signal.SIGTERM, None)
            self.assertTrue(self.app.done)
            return []
        self.source.read = stop
        self.app.run()
        self.assertIs(signal.getsignal(signal.SIGTERM), previous)
        self.assertEqual(self.file.read_text(), "Y")

    def test_reset_at_program_start(self):
        self.file.write_text("N")
        with patch.object(inputs, "LIZARD", str(self.file)), patch.object(main, "run_screen"), \
                patch.object(main, "cmdline_words", return_value={}):
            main.main()
        self.assertEqual(self.file.read_text(), "Y")

    def test_text_mode_resets_driver_before_starting_collector(self):
        self.file.write_text("N")
        with patch.object(inputs, "LIZARD", str(self.file)), patch.object(main, "start_text", side_effect=SystemExit), \
                patch.object(main, "cmdline_words", return_value={"mode": "text"}), patch.object(main, "run_screen") as run:
            with self.assertRaises(SystemExit):
                main.main()
        run.assert_not_called()
        self.assertEqual(self.file.read_text(), "Y")

    def test_no_driver_creates_no_file(self):
        self.file.unlink()
        self.app.open(self.page)
        self.app.back()
        self.assertFalse(self.file.exists())
