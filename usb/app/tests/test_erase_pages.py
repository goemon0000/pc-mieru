import importlib.util
import json
from pathlib import Path
import threading
import types
from unittest.mock import MagicMock, patch

import erase
import erase.pages as erase_pages
import inputs
import pages
import screen
import session as sessions
import ui
from tests.test_app import press, settle
from tests.test_erase_run import SERIAL, Base

# "import main" is the text program: session.py takes it under that name.
SPEC = importlib.util.spec_from_file_location("app_main", Path(__file__).resolve().parent.parent / "main.py")
main = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(main)


class Waiting(BaseException):
    """The program waits for a signal, which is where it stays."""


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

    def hold(self):
        """The drive stays busy until the returned event is set. Returns with the button "Erase" enabled."""
        gate = threading.Event()
        self.addCleanup(gate.set)
        real = erase_pages.Desk.erase

        def slow(desk, *args, **more):
            gate.wait(20)
            return real(desk, *args, **more)
        held = patch.object(erase_pages.Desk, "erase", slow)
        held.start()
        self.addCleanup(held.stop)
        self.open()
        self.choose()
        press(self.app, "2", "5", "6")
        return gate

    def click(self, name, times=1):
        """Clicks where the button is now, without a drawing between the clicks."""
        box = next(box for widget, box in self.app.hits if widget.id == name)
        self.app.handle(("to", (box[0] + box[2]) // 2, (box[1] + box[3]) // 2))
        for _ in range(times):
            self.app.handle(("press",))
            self.app.handle(("release",))

    def finish(self, gate):
        gate.set()
        self.home.erasing.thread.join(20)
        self.app.step()

    def test_a_double_click_on_erase_does_not_stop_it(self):
        gate = self.hold()
        self.click("erase", 2)
        page = self.app.page
        self.assertIsInstance(page, erase_pages.ErasePage)
        self.app.draw()
        # Two more clicks at the same place, each on what is drawn there.
        for _ in range(2):
            self.app.handle(("press",))
            self.app.handle(("release",))
            self.app.draw()
        self.assertIs(self.app.page, page)
        self.assertFalse(page.job.stop.is_set())
        self.finish(gate)
        self.assertIsInstance(self.app.page, erase_pages.RecordPage)
        self.assertEqual([entry.record["verdict"] for entry in self.home.desk.entries], ["completed"])

    def test_stopping_is_asked_first(self):
        gate = self.hold()
        self.click("erase")
        page = self.app.page
        press(self.app, "esc")
        self.assertIsInstance(self.app.page, erase_pages.StopPage)
        press(self.app, "enter")
        self.assertIs(self.app.page, page)
        press(self.app, "enter")
        self.assertIsInstance(self.app.page, erase_pages.StopPage)
        self.assertFalse(page.job.stop.is_set())
        self.widget("stop").action()
        self.assertIs(self.app.page, page)
        self.assertTrue(page.job.stop.is_set())
        self.assertFalse(self.widget("cancel").enabled)
        press(self.app, "esc")
        self.assertIs(self.app.page, page)
        self.finish(gate)
        self.assertEqual([entry.record["verdict"] for entry in self.home.desk.entries], ["cancelled"])

    def test_an_erasure_that_ends_during_the_question_shows_its_record(self):
        gate = self.hold()
        self.click("erase")
        press(self.app, "esc")
        self.finish(gate)
        self.assertEqual([type(page) for page, _, _ in self.app.pages], [erase_pages.DrivesPage, erase_pages.RecordPage])

    def test_an_old_button_erases_nothing(self):
        self.open()
        self.choose()
        press(self.app, "2", "5", "6")
        page = self.app.page
        # The digit is not drawn yet when the click arrives.
        self.app.handle(("key", "6", 0, 1))
        self.click("erase")
        self.assertIs(self.app.page, page)
        press(self.app, "backspace")
        with patch.object(self.home, "erase") as erased:
            page.erase()
            page.erase()
        self.assertEqual(erased.call_count, 1)
        self.assertEqual(self.wrote(), [])

    def test_no_picture_shows_the_serial_number(self):
        for name in ("esc", "f12"):
            self.open()
            taken = []
            self.app.capture = taken.append
            self.choose()
            self.app.handle(("key", name, 0, 1))
            self.app.handle(("key", "f12", 0, 1))
            self.assertEqual((taken, self.app.notice[0]), ([], ""))
        press(self.app, "esc")
        self.app.handle(("key", "f12", 0, 1))
        self.assertEqual(self.app.notice[0], "ui.pictureSaving")

    def test_a_broken_screen_waits_for_the_erasure(self):
        gate, said = self.hold(), []
        self.full = True
        self.click("erase")

        def say(text):
            said.append((text, gate.is_set()))
            self.full = False
            gate.set()
        erase_pages.outlast(self.home, say)
        self.assertIn("Do not turn the power off", said[0][0])
        self.assertFalse(said[0][1])
        self.assertIn("256 GB: Completed (record saved)", said[-1][0])
        self.assertEqual(len(self.files), 2)
        self.assertTrue(all(text.isascii() and SERIAL not in text for text, _ in said))

    def test_a_broken_screen_saves_a_record_that_was_not_saved(self):
        self.open()
        self.full = True
        self.erase_all()
        self.assertEqual(self.files, {})
        self.full, said = False, []
        erase_pages.outlast(self.home, said.append)
        self.assertIn("(record saved)", said[-1])
        self.assertEqual(len(self.files), 2)

    def test_the_program_waits_for_the_erasure_when_the_screen_breaks(self):
        order = []

        class Broken(screen.MemoryScreen):
            def __init__(self):
                super().__init__(640, 480)

            def close(self):
                order.append("closed")
        for mode, expected in (("erase", ["closed", "waited", "closed"]), ("screen", ["closed"])):
            order.clear()
            with patch.object(screen, "Framebuffer", Broken), patch.object(inputs, "Inputs"), \
                    patch.object(main.medium, "live_medium", side_effect=OSError), \
                    patch.object(main.medium, "display"), patch.object(ui.App, "run", side_effect=ValueError), \
                    patch.object(erase_pages, "real_io"), \
                    patch.object(erase_pages, "outlast", lambda home, say: order.append("waited")):
                with self.assertRaises(ValueError):
                    main.run_screen({"mode": mode})
            self.assertEqual(order, expected)

    def ended(self, mode="erase", broken_close=False):
        """What the console says when the screen breaks after what the test did, and the signals that are ignored."""
        said, ignored = [], []

        class Broken(screen.MemoryScreen):
            def __init__(self):
                super().__init__(640, 480)
                self.closed = 0

            def close(self):
                self.closed += 1
                if broken_close and self.closed == 1:
                    raise OSError("SECRET")
        signals = types.SimpleNamespace(SIGINT=2, SIGQUIT=3, SIGTSTP=20, SIGHUP=1, SIG_IGN="ignore",
                                        signal=lambda number, what: ignored.append((number, what)),
                                        pause=MagicMock(side_effect=Waiting))
        outlast = erase_pages.outlast
        with patch.object(main, "Path") as path, patch.object(main, "signal", signals), \
                patch.object(screen, "Framebuffer", Broken), patch.object(inputs, "Inputs"), \
                patch.object(main.medium, "live_medium", side_effect=OSError), \
                patch.object(main.medium, "display", said.append), \
                patch.object(ui.App, "run", side_effect=ValueError("SECRET")), \
                patch.object(erase_pages, "real_io"), \
                patch.object(erase_pages, "outlast", lambda home, say: outlast(self.home, say)), \
                patch.object(main, "start_text", side_effect=SystemExit):
            path.return_value.read_text.return_value = f"quiet pcmieru.mode={mode}"
            with self.assertRaises(Waiting if mode == "erase" else SystemExit):
                main.main()
        return "\n".join(said), ignored

    def test_the_console_never_offers_the_power_button_while_a_drive_may_be_busy(self):
        for behaviour, busy in (("hang", True), ("ok", False)):
            for broken_close in (False, True):
                with self.subTest(behaviour, broken_close=broken_close):
                    self.files.clear()
                    self.setUp()
                    self.fake.does = {"block": behaviour}
                    self.open()
                    self.erase_all()
                    said, _ = self.ended(broken_close=broken_close)
                    self.assertEqual("hold its power button" in said, not busy)
                    self.assertEqual(said.count(erase.TEXT["erase.reason.stillRunning"][1]), int(busy))
                    self.assertIn("256 GB", said)
                    self.assertTrue(said.isascii())
                    self.assertNotIn("SECRET", said)

    def test_the_console_waits_for_the_erasure_that_goes_on(self):
        gate = self.hold()
        self.click("erase")
        threading.Timer(0.3, gate.set).start()
        said, _ = self.ended()
        self.assertLess(said.index("Still erasing"), said.index("Completed (record saved)"))
        self.assertLess(said.index("Completed (record saved)"), said.index("hold its power button"))

    def test_only_the_erasing_start_stays_in_the_broken_program(self):
        self.open()
        said, ignored = self.ended()
        self.assertIn("hold its power button", said)
        self.assertEqual(ignored, [(number, "ignore") for number in (2, 3, 20, 1)])
        said, ignored = self.ended("screen")
        self.assertIn("The screen did not start", said)
        self.assertEqual(ignored, [])

    def test_an_erasure_that_cannot_be_asked_about_counts_as_going_on(self):
        self.open()
        with patch.object(erase_pages, "outlast", side_effect=OSError):
            said, _ = self.ended()
        self.assertNotIn("hold its power button", said)

    def test_the_console_tells_the_password_that_was_left(self):
        self.fake.ata["sanitize"] = 0
        self.fake.does, self.fake.disable_works = {"secure": "fail"}, False
        self.open()
        self.erase_all()
        said = []
        erase_pages.outlast(self.home, said.append)
        self.assertIn(erase.TEXT["erase.note.passwordLeft"][1], said)
        self.assertIn("pcmieru", "\n".join(said))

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
        for gone, words in ((True, "home.usbGone"), (False, "home.saveFailed")):
            with patch.object(pages, "usb_gone", return_value=gone):
                self.widget("save").action()
                settle(self.app)
                self.assertIn(pages.TEXT[words][0], self.words())
        self.full = False
        self.widget("save").action()
        settle(self.app)
        self.assertEqual(len(self.files), 2)
        self.assertTrue(self.session.saved)
        self.assertIn(erase_pages.TEXT["erase.page.saved"][0], self.words())
        self.assertNotIn(pages.TEXT["home.saveFailed"][0], self.words())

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
        self.app.draw()
        self.assertIn("電源を切らないでください", self.words())
        self.assertFalse(self.widget("again").enabled)
        self.assertIsNone(self.widget("drive0").action)
        self.assertIn(erase_pages.TEXT["erase.page.cannot"][0], self.words())
        calls = len(self.fake.calls)
        for action in (self.home.desk.scan, lambda: self.home.desk.erase(self.home.desk.drives[0])):
            with self.assertRaises(RuntimeError):
                action()
        self.assertEqual(len(self.fake.calls), calls)
        self.home.power()
        self.assertIn("電源を切らないでください", self.words())
        self.assertFalse(self.widget("yes").primary)

    def test_the_record_says_that_the_usb_drive_is_gone(self):
        for gone, words in ((True, "home.usbGone"), (False, "home.saveFailed")):
            self.open()
            self.full = True
            with patch.object(pages, "usb_gone", return_value=gone):
                self.erase_all()
                self.assertIsInstance(self.app.page, erase_pages.RecordPage)
                self.assertIn(pages.TEXT[words][0], self.words())

    def test_looking_again_twice_is_looking_once(self):
        self.open()
        self.app.focus = "again"
        with patch.object(self.home.desk, "scan", wraps=self.home.desk.scan) as scan:
            for _ in range(2):  # the second key arrives before the button is drawn as disabled
                self.app.handle(("key", "enter", 0, 1))
            settle(self.app)
        self.assertEqual(scan.call_count, 1)
        self.assertEqual(self.home.note, ("", ""))
        self.assertIsNotNone(self.widget("drive0"))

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

    # --- the password that an interrupted erasure left

    def lock(self):
        self.fake.enabled, self.fake.ata["128"] = True, 0x04

    def sent(self):
        return [call.split()[3] for call in self.fake.calls if "--security-" in call]

    def released(self):
        """Ends the release that was started, and the scan after it."""
        self.app.pages[1][0].job.thread.join(20)
        self.app.step()
        self.home.job.thread.join(20)
        self.app.step()
        self.app.draw()

    def said(self, key):
        return erase_pages.TEXT[key][self.app.words.language == "en"]

    def test_a_locked_drive_is_freed_from_the_list(self):
        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                with self.subTest((language, size)):
                    self.fake.calls.clear()
                    self.lock()
                    self.open(size)
                    self.app.words.language = language
                    self.app.draw()
                    self.assertIn(self.said("erase.page.canRelease"), self.widget("drive0").detail)
                    self.choose()
                    self.assertIsInstance(self.app.page, erase_pages.ReleasePage)
                    self.assertIn(self.said("erase.page.releaseAbout"), self.words())
                    self.assertTrue(self.app.page.private)
                    self.fits(size)
                    press(self.app, "enter")  # Enter goes back and sends nothing.
                    self.assertIs(self.app.page, self.home)
                    self.assertEqual(self.sent(), [])
                    self.choose()
                    self.widget("release").action()
                    self.released()
                    self.assertIsInstance(self.app.page, erase_pages.ReleasedPage)
                    self.assertIn(self.said("erase.page.released"), self.words())
                    self.fits(size)
                    press(self.app, "enter")
                    self.assertIs(self.app.page, self.home)
                    self.assertEqual(self.home.desk.drives[0]["plan"]["refusals"], [])
                    self.choose()
                    self.assertIsInstance(self.app.page, erase_pages.ConfirmPage)
                    self.assertIsNone(self.widget("release"))
                    self.assertEqual(self.sent(), ["--security-unlock", "--security-disable"])

    def fits(self, size):
        for widget, box in self.app.hits:
            if box:
                self.assertGreaterEqual(box[0], 0, (size, widget.id))
                self.assertLessEqual(box[2], size[0], (size, widget.id))

    def test_a_password_without_a_lock_is_removed_from_the_confirmation(self):
        self.fake.enabled = True
        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                self.open(size)
                self.app.words.language = language
                self.choose()
                self.assertIsInstance(self.app.page, erase_pages.ConfirmPage)
                self.fits(size)
                self.assertIn("release", [widget.id for widget, box in self.app.hits])
        press(self.app, "enter")  # Enter still goes back.
        self.assertIs(self.app.page, self.home)
        self.choose()
        self.widget("release").action()
        self.app.draw()
        self.widget("release").action()
        self.released()
        press(self.app, "esc")
        self.assertIs(self.app.page, self.home)
        self.assertEqual(self.sent(), ["--security-disable"])

    def test_a_password_that_stays_is_not_tried_again(self):
        self.lock()
        self.fake.foreign = True
        self.open()
        self.choose()
        old = self.app.page
        self.widget("release").action()
        old.release()  # the button of a page that is gone
        self.released()
        self.assertIn(self.said("erase.page.stillSet"), self.words())
        press(self.app, "esc")
        row = self.widget("drive0")
        self.assertIsNone(row.action)
        self.assertIn(self.said("erase.page.triedRelease"), row.detail)
        self.widget("again").action()
        settle(self.app)
        self.app.draw()
        self.assertIsNone(self.widget("drive0").action)
        with self.assertRaises(erase.Stop):
            self.home.desk.release(self.home.desk.drives[0])
        self.assertEqual(self.sent(), ["--security-unlock"])

    def test_a_release_that_cannot_be_confirmed(self):
        self.lock()
        self.open()
        self.choose()
        with patch.object(erase_pages.Desk, "release", side_effect=OSError("SECRET")):
            self.widget("release").action()
            self.released()
        self.assertIn(self.said("erase.page.releaseUnknown"), self.words())
        self.assertNotIn("SECRET", self.words())

    def test_a_drive_that_changed_is_left_alone(self):
        self.lock()
        self.open()
        self.choose()
        self.fake.serial = "FAKE-OTHER-0000"
        self.widget("release").action()
        self.released()
        self.assertIn(self.said("erase.page.releaseNot"), self.words())
        self.assertEqual(self.sent(), [])
        press(self.app, "esc")  # Nothing was sent, so the drive that is there now may be tried.
        self.choose()
        self.assertIsInstance(self.app.page, erase_pages.ReleasePage)

    def test_a_frozen_locked_drive_cannot_be_chosen(self):
        self.lock()
        self.fake.ata["128"] |= 0x08
        self.open()
        self.assertIsNone(self.widget("drive0").action)

    def test_nothing_else_happens_while_the_password_is_removed(self):
        gate = threading.Event()
        self.addCleanup(gate.set)
        real = erase_pages.Desk.release
        self.lock()

        def slow(desk, drive):
            lock = desk.alone()
            try:
                gate.wait(20)
            finally:
                lock.release()
            return real(desk, drive)
        for size in ((640, 480), (1366, 768)):
            with patch.object(erase_pages.Desk, "release", slow):
                self.open(size)
                self.choose()
                self.widget("release").action()
                self.app.draw()
                page = self.app.page
                self.assertIsInstance(page, erase_pages.ReleasingPage)
                press(self.app, "esc", "enter")
                self.assertIs(self.app.page, page)
                self.assertEqual(page.buttons(), [])
                self.assertEqual(self.app.hits, [])
                for what in (self.home.desk.scan, lambda: self.home.desk.erase(self.home.desk.drives[0])):
                    with self.assertRaises(RuntimeError):
                        what()
                gate.set()
                self.released()
                self.lock()
                gate.clear()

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

