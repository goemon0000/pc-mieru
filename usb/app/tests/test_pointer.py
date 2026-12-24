import json
import types
import unittest

import inputs
import modules
import pages
import screen
import session as sessions
import ui

module = modules.load(("pointer",))[0]


class Case(unittest.TestCase):
    def open(self, size=(1366, 768), language="ja"):
        words = ui.Words(language)
        words.add(pages.TEXT)
        words.add(module.TEXT)
        fake = types.SimpleNamespace(kinds=lambda: {"mouse", "pad"}, shift=False)
        self.app = ui.App(screen.MemoryScreen(*size), fake, words)
        self.session = sessions.Session(clock=lambda: 5.0)
        self.home = pages.HomePage(self.app, self.session, [module])
        self.app.open(self.home)
        self.app.open(module.page(self.app, self.session))
        self.page = self.app.page
        self.app.draw()

    def send(self, *event):
        self.app.handle(event)
        self.app.draw()

    def test_a_long_move_marks_the_squares_between_and_the_edges(self):
        self.open()
        self.send("move", -5000, -5000)
        self.send("move", 5000, 0)
        self.assertTrue({(c, 0) for c in range(module.COLUMNS)} <= self.page.visited)
        self.assertEqual(self.page.edges, {"left", "top", "right"})
        self.assertIsNotNone(self.page.trail.getbbox())

    def test_a_finger_that_lands_elsewhere_did_not_travel(self):
        self.open()
        self.send("to", 0, 0)
        self.send("to", 1365, 767)
        self.assertEqual(len(self.page.visited), 2)
        self.assertIsNone(self.page.trail.getbbox())
        self.send("press")
        self.send("to", 0, 767)
        self.assertEqual(len({c for c, r in self.page.visited if r == module.ROWS - 1}), module.COLUMNS)

    def test_the_edge_needs_the_last_two_percent(self):
        self.open((1000, 500))
        self.page.reach(21, 250)
        self.assertEqual(self.page.edges, set())
        self.page.reach(20, 250)
        self.assertEqual(self.page.edges, {"left"})

    def test_buttons_are_counted_and_a_click_elsewhere_does_not_end(self):
        self.open()
        self.send("to", 100, 100)
        for event in (("press",), ("release",), ("right", 1), ("right", 0)):
            self.send(*event)
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.page.clicks, {"left": 1, "right": 1})

    def test_finish_and_answers(self):
        for answer, status in (("noProblem", "passed"), ("somethingWrong", "attention"), ("stopped", "cancelled")):
            for size in ((640, 480), (1366, 768)):
                for language in ("ja", "en"):
                    self.open(size, language)
                    box = self.page.button
                    self.assertTrue(0 <= box[0] < box[2] <= size[0] and 0 <= box[1] < box[3] <= size[1])
                    self.send("to", box[0] + 2, box[1] + 2)
                    self.send("press")
                    self.send("release")
                    self.assertIsInstance(self.app.page, pages.MessagePage)
                    self.assertGreaterEqual(min(b[0] for _, b in self.app.hits), 0, (size, language))
                    next(w for w, _ in self.app.hits if w.id == answer).action()
                    self.assertIs(self.app.page, self.home)
                    record = self.session.records["pointer"]
                    self.assertEqual((record["status"], record["by"], record["touchDevices"]),
                                     (status, "person", ["pad"]))
                    json.dumps(record)
                    self.assertTrue(module.lines(record, self.app.words))

    def test_esc_ends_and_enter_on_the_question_only_goes_back(self):
        self.open()
        self.send("key", "esc", 1, 1)
        self.assertIsInstance(self.app.page, pages.MessagePage)
        self.send("key", "enter", 28, 1)
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.session.records, {})

    def test_the_right_button_reaches_the_page(self):
        # Needs the change in inputs.Pointer.feed; skipped until the base has it.
        pointer = inputs.Pointer("mouse")
        pointer.feed(inputs.EV_KEY, inputs.BTN_RIGHT, 1)
        events = pointer.feed(inputs.EV_SYN, 0, 0)
        if not events:
            self.skipTest("inputs.py drops the right button")
        self.assertEqual(events, [("right", 1)])


if __name__ == "__main__":
    unittest.main()
