import json
from pathlib import Path
import tempfile
import unittest

import inputs
import modules
import pages
import screen
import session as sessions
import ui

keyboard = modules.load(("keyboard",))[0]


class Case(unittest.TestCase):
    def setUp(self):
        self.now = 100.0
        self.open()

    def open(self, size=(1366, 768), language="ja"):
        words = ui.Words(language)
        words.add(pages.TEXT)
        words.add(keyboard.TEXT)
        self.app = ui.App(screen.MemoryScreen(*size), None, words)
        self.session = sessions.Session(clock=lambda: self.now)
        self.home = pages.HomePage(self.app, self.session, [keyboard])
        self.app.open(self.home)
        self.app.open(keyboard.page(self.app, self.session))
        self.page = self.app.page
        self.app.draw()

    def key(self, code, down=1, name=""):
        self.app.handle(("key", name, code, down))

    def tap(self, *codes):
        for code in codes:
            self.key(code)
            self.key(code, 0)

    def click(self, id):
        box = next(b for w, b in self.app.hits if w.id == id)
        self.app.handle(("to", box[0] + 3, box[1] + 3))
        self.app.handle(("press",))
        self.app.handle(("release",))
        self.app.draw()

    def test_layouts_have_every_key_once(self):
        for layout, count in (("jis109", 109), ("us104", 104), ("macUs", 77), ("macJis", 79)):
            codes = [k[0] for k in keyboard.LAYOUTS[layout]]
            self.assertEqual((len(codes), len(set(codes))), (count, count))
            names = [keyboard.key_name(layout, c) for c in codes]
            self.assertEqual(len(set(names)), count)
        self.assertTrue(keyboard.JIS_ONLY <= {k[0] for k in keyboard.LAYOUTS["jis109"]})

    def test_keys_do_not_overlap(self):
        for keys in keyboard.LAYOUTS.values():
            boxes = [(x, y, x + w, y + h) for _, _, x, y, w, h in keys]
            for i, a in enumerate(boxes):
                self.assertLessEqual(a[2], keyboard.WIDE)
                self.assertLessEqual(a[3], keyboard.TALL)
                for b in boxes[i + 1:]:
                    self.assertFalse(a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3], (a, b))

    def test_mac_choices_and_jis_keys(self):
        self.click("layout")
        self.click("layout")
        self.assertEqual(self.page.layout, "macJis")
        self.tap(123)
        self.assertEqual(self.page.record("stopped")["pressCounts"], {"英数": 1})
        self.tap(93, 93)
        self.assertEqual(self.page.record("stopped")["pressCounts"], {"英数": 1, "かな": 2})
        self.tap(122, 94, 125, 126, 464, 124)
        self.assertEqual(self.page.record("allWorked")["pressCounts"],
                         {"英数": 2, "かな": 3, "LCmd": 1, "RCmd": 1, "Fn": 1, "¥": 1})
        self.click("layout")
        self.assertEqual(self.page.layout, "macUs")
        self.tap(123)
        self.assertEqual(self.page.layout, "macJis")

    def test_apple_suggestion_keyboard_sources_and_extra_keys(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "id").mkdir()
            source = self.app.inputs = inputs.Inputs((1366, 768), root)
            other = inputs.Device()
            other.kind = "keyboard"
            for vendor, name in (("05ac", "Keyboard"), ("0000", "Apple SPI Keyboard"), ("0000", "Apple BCM Keyboard")):
                (root / "id/vendor").write_text(vendor)
                (root / "name").write_text(name)
                device = inputs.Device()
                device.kind = "keyboard"
                device.identify(root)
                source.devices = {3: ("event3", device), 4: ("event4", other)}
                for language, layout in (("ja", "macJis"), ("en", "macUs")):
                    self.app.words.language = language
                    page = keyboard.page(self.app, self.session)
                    self.assertEqual(page.layout, layout)
            for fd, code in ((3, 464), (3, 30), (4, 30), (4, 183)):
                page.raw(source.take(fd, 1, code, 1)[0])
            self.assertIn("#183", page.body()[3].text)
            record = page.record("stopped")
            self.assertEqual(record["pressCounts"]["A"], 2)
            self.assertEqual(record["devices"], [{**device.info(), "pressCounts": {"Fn": 1, "A": 1}},
                                                 {**other.info(), "pressCounts": {"A": 1, "#183": 1}}])

    def test_navigation_keys_are_tested_not_obeyed(self):
        for code, name in ((103, "up"), (28, "enter"), (1, "esc"), (88, "f12"), (15, "tab")):
            self.key(code, 1, name)
            self.key(code, 0, name)
        self.assertIs(self.app.page, self.page)
        self.assertEqual(sorted(self.page.presses), [1, 15, 28, 88, 103])

    def test_holding_esc_or_enter_ends_but_a_short_press_does_not(self):
        for code in keyboard.FINISH:
            self.open()
            self.key(code)
            self.now += keyboard.HOLD_S - 0.1
            self.app.draw()
            self.app.step()
            self.assertIs(self.app.page, self.page)
            self.now += 0.2
            self.app.draw()
            self.app.step()
            self.assertIsInstance(self.app.page, pages.MessagePage)
            # The key that is still down must not answer the question.
            self.key(code, 2, "enter")
            self.assertEqual(self.session.records, {})

    def test_another_held_key_does_not_end_and_is_marked_stuck(self):
        self.key(30)
        self.now += keyboard.STUCK_S - 0.1
        self.assertEqual(self.page.stuck_now(), set())
        self.now += 0.2
        self.app.draw()
        self.app.step()
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.page.stuck_now(), {30})
        self.key(30, 0)
        self.assertIsNone(self.page.refresh)
        self.assertEqual(self.page.record("stopped")["stuckKeys"], ["A"])

    def test_repeat_without_a_press_is_a_held_key(self):
        self.key(30, 2)
        self.now += keyboard.STUCK_S
        self.assertEqual(self.page.stuck_now(), {30})
        self.assertEqual(self.page.presses, {30: 1})

    def test_the_number_pad_counts_only_once_used(self):
        self.tap(30)
        record = self.page.record("someDead")
        self.assertEqual((record["keysTotal"], record["numpadUsed"]), (92, False))
        self.assertNotIn("Num 7", record["notPressed"])
        self.tap(71)
        record = self.page.record("someDead")
        self.assertEqual((record["keysTotal"], record["numpadUsed"], record["keysPressed"]), (109, True, 2))
        self.assertIn("Num 8", record["notPressed"])
        self.assertIn("無変", record["notPressed"])

    def test_a_japanese_key_switches_the_layout(self):
        self.open(language="en")
        self.assertEqual(self.page.layout, "us104")
        self.tap(124)
        self.assertEqual(self.page.layout, "jis109")

    def test_answers(self):
        for answer, status in (("allWorked", "passed"), ("someDead", "attention"), ("stopped", "cancelled")):
            self.open()
            self.tap(30, 30, 57)
            self.app.draw()
            self.click("finish")
            self.click(answer)
            self.assertIs(self.app.page, self.home)
            record = self.session.records["keyboard"]
            self.assertEqual((record["status"], record["by"], record["answer"]), (status, "person", answer))
            self.assertEqual(record["pressCounts"], {"A": 2, "Space": 1})
            json.dumps(record)
            self.assertTrue(keyboard.lines(record, self.app.words))

    def test_nothing_pressed_cannot_be_called_working_and_enter_only_goes_back(self):
        self.click("finish")
        self.assertNotIn("allWorked", [w.id for w, _ in self.app.hits])
        self.app.handle(("key", "enter", 28, 1))
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.session.records, {})

    def test_the_whole_board_fits(self):
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                self.open(size, language)
                for code in (30, 71):
                    self.key(code)
                self.now += keyboard.STUCK_S
                self.app.draw()
                self.assertEqual(self.app.most, 0, (size, language))
                for _, box in self.app.hits:
                    self.assertTrue(box and box[0] >= 0 and box[2] <= size[0], (size, language))
                self.click("finish")
                self.assertTrue(all(box and box[0] >= 0 for _, box in self.app.hits), (size, language))


if __name__ == "__main__":
    unittest.main()
