import unittest
from unittest.mock import patch

from inputs import Event
from modules import looks
from tests.test_app import make, press


class LooksTest(unittest.TestCase):
    def setUp(self):
        self.app, self.s, self.home = make([looks])
        self.addCleanup(self.s.folder.cleanup)
        self.page = looks.page(self.app, self.s)
        self.app.open(self.page)

    def test_touch_and_gamepad_at_each_size(self):
        for size in ((1024, 768), (1366, 768), (1280, 800), (800, 1280)):
            app, session, _ = make([looks], size)
            self.addCleanup(session.folder.cleanup)
            page = looks.page(app, session)
            app.open(page)
            app.draw()
            app.handle(Event(None, "button", "down", 1))
            app.handle(Event(None, "button", "south", 1))
            app.draw()
            self.assertEqual(page.answers[looks.PARTS[0]], looks.MARKS[1])
            for _ in looks.PARTS[1:]:
                row, box = app.hits[0]
                app.handle(("to", box[0] + 4, box[1] + 4))
                app.handle(("press",))
                app.handle(("release",))
                app.draw()
            self.assertEqual(len(page.answers), len(looks.PARTS))
            self.assertEqual(page.answers[looks.PARTS[-1]], "yes")
            self.assertEqual(app.most, 0)
            app.back()

    def test_each_answer_by_key(self):
        for key in "12511112":
            self.app.handle(("key", key, 0, 1))
        self.assertEqual(len(self.page.answers), 8)
        self.app.draw()
        self.page.save()
        record = self.s.records["looks"]
        self.assertEqual(record["status"], "passed")
        self.assertEqual(record["by"], "person")
        self.assertEqual(list(record["answers"].values()), ["clear", "small", "skip"] + ["clear"] * 4 + ["no"])

    def test_damage_and_review(self):
        for mark in ("large", "crack"):
            self.page = looks.page(self.app, self.s)
            self.app.open(self.page)
            for i in range(8):
                self.page.body()[2].action()
            self.page.body()[1].action()
            self.page.answer(mark)
            self.page.save()
            record = self.s.records["looks"]
            self.assertEqual(record["status"], "attention")
            self.assertEqual(record["answers"][looks.PARTS[0]], mark)

    def test_back_and_exception_do_not_save_a_partial_answer(self):
        self.assertTrue(looks.present(self.s))
        self.page.answer("clear")
        for name in ("enter", "esc"):  # Both go on with the answers.
            press(self.app, "esc")
            self.assertIsNot(self.app.page, self.page)
            press(self.app, name)
            self.assertIs(self.app.page, self.page)
            self.assertEqual(self.page.answers, {looks.PARTS[0]: "clear"})
        press(self.app, "esc", "right", "enter")
        self.assertIs(self.app.page, self.home)
        self.assertNotIn("looks", self.s.records)
        # Nothing is answered yet, so nothing is asked.
        self.app.open(looks.page(self.app, self.s))
        press(self.app, "esc")
        self.assertIs(self.app.page, self.home)
        self.app.open(looks.page(self.app, self.s))
        with patch.object(self.app, "step", side_effect=ValueError):
            with self.assertRaises(ValueError):
                self.app.run()
        self.assertNotIn("looks", self.s.records)

    def test_all_skipped_is_cancelled(self):
        for _ in looks.PARTS:
            self.page.answer("skip")
        self.page.save()
        self.assertEqual(self.s.records["looks"]["status"], "cancelled")
