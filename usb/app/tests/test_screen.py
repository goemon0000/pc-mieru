import json
import unittest

import modules
import pages
import screen
import session as sessions
import ui

module = modules.load(("screen",))[0]


class Case(unittest.TestCase):
    def open(self, size=(1366, 768), language="ja"):
        words = ui.Words(language)
        words.add(pages.TEXT)
        words.add(module.TEXT)
        self.screen = screen.MemoryScreen(*size)
        self.app = ui.App(self.screen, None, words)
        self.session = sessions.Session(clock=lambda: 5.0)
        self.home = pages.HomePage(self.app, self.session, [module])
        self.app.open(self.home)
        self.app.open(module.page(self.app, self.session))
        self.intro = self.app.page
        self.app.draw()

    def send(self, *event):
        self.app.handle(event)
        self.app.draw()

    def start(self):
        self.send("key", "enter", 28, 1)

    def test_every_color_fills_the_screen_then_the_question(self):
        for size in ((640, 480), (1366, 768)):
            self.open(size)
            self.start()
            for at, (_, color) in enumerate(module.COLORS):
                self.assertEqual(self.screen.image.getextrema(), tuple((c, c) for c in color), at)
                self.send("press") if at % 2 else self.send("key", "", 30, 1)
                self.send("release")
            self.assertIsInstance(self.app.page, pages.MessagePage)
            self.assertEqual(self.session.records, {})

    def test_held_keys_and_mouse_moves_do_not_skip(self):
        self.open()
        self.start()
        self.send("key", "", 30, 2)
        self.send("key", "", 30, 0)
        self.send("move", 10, 10)
        self.assertEqual(self.app.page.at, 0)

    def test_esc_goes_back_without_a_result(self):
        self.open()
        self.start()
        self.send("key", "esc", 1, 1)
        self.assertIs(self.app.page, self.intro)
        self.assertEqual(self.session.records, {})

    def test_answers(self):
        for answer, status in (("noneFound", "passed"), ("somethingSeen", "attention"), ("stopped", "cancelled")):
            for language in ("ja", "en"):
                self.open((640, 480), language)
                self.start()
                for _ in module.COLORS:
                    self.send("press")
                widget, box = next((w, b) for w, b in self.app.hits if w.id == answer)
                self.assertGreaterEqual(min(b[0] for _, b in self.app.hits), 0)
                widget.action()
                self.assertIs(self.app.page, self.home)
                record = self.session.records["screen"]
                self.assertEqual((record["status"], record["by"], record["widthPixels"]), (status, "person", 640))
                json.dumps(record)
                self.assertTrue(module.lines(record, self.app.words))


if __name__ == "__main__":
    unittest.main()
