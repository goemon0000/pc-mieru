import json
from unittest.mock import patch

import erase
import erase.pages as erase_pages
import pages
import screen
import session as sessions
import ui
from tests.test_app import press, settle
from tests.test_erase_run import SERIAL, Base


class Screens(Base):
    def setUp(self):
        super().setUp()
        self.files, self.full = {}, False
        for target in (patch.object(sessions.medium, "save_payload", self.keep),
                       patch.object(sessions.medium, "serialize", sessions.serialize)):
            target.start()
            self.addCleanup(target.stop)
        self.session.identity = ("8:240", "sdz")
        # The page shows whole GB, so the small drive of these tests says it is larger.
        gigabytes = patch.object(erase_pages, "gigabytes", lambda facts: 256)
        gigabytes.start()
        self.addCleanup(gigabytes.stop)

    def keep(self, payload, name, identity, step=None, overwrite=False):
        if self.full:
            raise OSError("SECRET full")
        self.assertNotIn(name, self.files)
        self.assertFalse(overwrite)
        self.files[name] = payload

    def open(self, size=(1366, 768)):
        words = ui.Words()
        words.add(pages.TEXT)
        self.app = ui.App(screen.MemoryScreen(*size), None, words)
        self.app.power_off = lambda: self.fail("powered off")
        self.home = erase_pages.start(self.app, self.session, self.fake)
        self.app.open(self.home)
        self.app.draw()
        if self.home.job:
            settle(self.app)
        self.app.draw()

    def widget(self, name):
        page = self.app.page
        return next((w for w in page.body() + page.buttons() if getattr(w, "id", None) == name), None)

    def choose(self):
        self.widget("drive0").action()
        self.app.draw()

    def words(self):
        found = []
        for widget in self.app.page.body():
            found += [str(getattr(widget, name)) for name in ("text", "name", "value", "detail") if hasattr(widget, name)]
        return "\n".join(found)

    def wrote(self):
        """Whether any command that changes a drive was given."""
        return [call for call in self.fake.calls if "--Istdout" not in call and "--sanitize-status" not in call]

    def erase_all(self):
        self.choose()
        press(self.app, "2", "5", "6")
        self.widget("erase").action()
        settle(self.app)
        while self.home.job.thread.is_alive():
            self.home.job.thread.join(5)
        self.app.step()

    def test_enter_alone_never_erases(self):
        self.open()
        self.choose()
        self.assertIsInstance(self.app.page, erase_pages.ConfirmPage)
        for _ in range(4):
            for name in ("enter", "space", "tab"):
                press(self.app, name)
                if self.app.page is self.home:
                    self.choose()
        self.assertEqual(self.wrote(), [])
        self.assertEqual(self.session.records, {})

    def test_the_size_must_be_typed(self):
        self.open()
        self.choose()
        self.assertIn(SERIAL, self.words())
        self.assertTrue(self.app.page.private)
        for typed, ready in (("2", False), ("5", False), ("6", True), ("6", False), ("backspace", True)):
            press(self.app, typed)
            self.assertEqual(self.widget("erase").enabled, ready, typed)
        # A key that hangs repeats; that is not typing.
        self.app.handle(("key", "backspace", 0, 2))
        self.assertTrue(self.widget("erase").enabled)
        self.assertFalse(self.widget("erase").primary)
        press(self.app, "esc")
        self.choose()
        self.assertFalse(self.widget("erase").enabled)

    def test_each_question_of_the_plan_must_be_answered(self):
        self.open()
        self.home.desk.drives[0]["plan"]["confirm"] = ["mainsPower"]
        self.choose()
        press(self.app, "2", "5", "6")
        self.assertFalse(self.widget("erase").enabled)
        self.widget("agree.mainsPower").action()
        self.assertTrue(self.widget("erase").enabled)
        self.widget("agree.mainsPower").action()
        self.assertFalse(self.widget("erase").enabled)
        self.widget("agree.mainsPower").action()
        given = []
        with patch.object(self.home, "erase", lambda drive, agreed: given.append((drive, agreed))):
            self.widget("erase").action()
        self.assertEqual(given, [(self.home.desk.drives[0], ("mainsPower",))])

    def test_erase_shows_and_saves_the_record(self):
        self.open()
        self.erase_all()
        self.assertIsInstance(self.app.page, erase_pages.RecordPage)
        self.assertIn("完了", self.words())
        self.assertIsNone(self.widget("save"))
        self.assertEqual(sorted(self.files), ["pcm-erase-20261224-000000.json", "pcm-erase-20261224-000000.txt"])
        record = json.loads(self.files["pcm-erase-20261224-000000.json"])
        self.assertEqual((record["format"], record["verdict"]), ("pcm-erase/1", "completed"))
        text = self.files["pcm-erase-20261224-000000.txt"].decode("utf-8")
        self.assertIn("PCミエル 消去記録", text)
        self.assertIn("2026-12-24T00:00:00Z", text)
        for payload in self.files.values():
            self.assertNotIn(SERIAL.encode(), payload)
        press(self.app, "esc")
        self.assertIs(self.app.page, self.home)
        self.assertIsNotNone(self.widget("record0"))
        # The drives were looked at again, and the drive can be chosen again.
        self.assertIsNotNone(self.widget("drive0").action)
        self.erase_all()
        self.assertEqual(len(self.files), 4)

    def test_a_record_that_was_not_saved_can_be_saved_later(self):
        self.open()
        self.full = True
        self.erase_all()
        self.assertEqual(self.files, {})
        self.assertFalse(self.session.saved)
        self.assertIn(erase_pages.TEXT["erase.page.notSaved"][0], self.words())
        self.widget("save").action()
        settle(self.app)
        self.assertEqual(self.home.note[0], "home.saveFailed")
        self.full = False
        self.widget("save").action()
        settle(self.app)
        self.assertEqual(len(self.files), 2)
        self.assertTrue(self.session.saved)
        self.assertIn(erase_pages.TEXT["erase.page.saved"][0], self.words())

    def test_a_drive_that_may_still_be_busy_is_left_alone(self):
        self.fake.does = {"block": "hang"}
        self.open()
        before = self.home.job
        self.choose()
        press(self.app, "2", "5", "6")
        self.widget("erase").action()
        settle(self.app)
        self.assertIn("電源を切らないでください", self.words())
        press(self.app, "esc")
        self.assertIs(self.home.job, before)  # not looked at again by itself
        self.home.power()
        self.assertIn("電源を切らないでください", self.words())
        self.assertFalse(self.widget("yes").primary)

    def test_an_error_is_not_an_erased_drive(self):
        self.open()
        with patch.object(self.home.desk, "erase", side_effect=OSError("SECRET")):
            self.erase_all()
        self.assertEqual(self.words(), erase_pages.TEXT["erase.page.broken"][0])
        self.assertEqual(self.home.desk.entries, [])

    def test_nothing_starts_without_knowing_the_usb_drive(self):
        self.session.boot_disk = None
        self.open()
        self.assertIsNone(self.home.job)
        self.assertIsNone(self.widget("drive0"))
        self.assertFalse(self.widget("again").enabled)
        self.assertIn("消去は始められません", self.words())
        for action in (self.home.desk.scan, lambda: self.home.desk.erase({})):
            with self.assertRaises(RuntimeError):
                action()
        self.assertEqual(self.fake.calls, [])

    def test_one_thing_at_a_time(self):
        self.open()
        drive = self.home.desk.drives[0]
        with self.home.desk.busy:
            for action in (self.home.desk.scan, lambda: self.home.desk.erase(drive)):
                with self.assertRaises(RuntimeError):
                    action()
        self.assertEqual(self.wrote(), [])

    def test_a_refused_drive_cannot_be_chosen(self):
        self.session.boot_disk = "sda"
        self.open()
        row = self.widget("drive0")
        self.assertIsNone(row.action)
        self.assertIn(erase.TEXT["erase.refuse.boot"][0], row.detail)

    def test_every_page_fits_small_screens(self):
        for size in ((640, 480), (800, 600), (1920, 1080)):
            for language in (0, 1):
                self.files, self.session.newest = {}, None
                self.open(size)
                if language:
                    self.home.language()
                for step in (lambda: None, self.choose, lambda: self.home.power()):
                    step()
                    self.app.draw()
                    for widget, box in self.app.hits:
                        if box:
                            self.assertGreaterEqual(box[0], 0, (size, language, widget.id))
                            self.assertLessEqual(box[2], size[0], (size, language, widget.id))
                    if self.app.page is not self.home:
                        self.app.back()

