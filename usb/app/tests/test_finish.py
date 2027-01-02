"""The way out: what is recorded is saved once, and only a person turns the PC off."""
import threading
from unittest.mock import patch

from modules import listing, sound
import pages
import session as sessions
from tests import test_app
from tests.test_app import fake_module, make, press, settle
import unittest


class Finish(unittest.TestCase):
    def setUp(self):
        test_app.Flow.setUp(self)
        self.writes = []

    def keep(self, payload, name, identity, step=None, overwrite=False):
        self.writes.append(name)
        test_app.Flow.keep(self, payload, name, identity, step, overwrite)

    def start(self, *found, **given):
        app, session, home = make(list(found) or [fake_module()], **given)
        self.addCleanup(session.folder.cleanup)
        self.off = []
        app.power_off = lambda: self.off.append(True)
        return app, session, home

    def measured(self, **given):
        app, session, home = self.start(**given)
        session.condition, session.saved = session.collected, False
        return app, session, home

    def ids(self, app):
        return [b.id for b in app.page.buttons()]

    def test_before_anything_is_recorded(self):
        app, session, home = self.start()
        self.assertTrue(session.saved)
        self.assertEqual(home.finish_name(), app.words("finish.only"))
        home.power()
        app.draw()
        self.assertEqual(app.page.body()[0].text, app.words("finish.nothing"))
        self.assertEqual(self.ids(app), ["back", "yes"])
        press(app, "enter")
        self.assertEqual((self.off, self.writes), ([True], []))

    def test_save_then_a_person_turns_it_off(self):
        app, session, home = self.measured()
        self.assertEqual(home.finish_name(), app.words("finish.save"))
        home.power()
        app.draw()
        press(app, "enter")
        settle(app)
        app.draw()
        self.assertIsInstance(app.page, pages.FinishPage)
        self.assertEqual((app.page.state(), self.off), ("saved", []))
        self.assertEqual(app.page.body()[0].text, app.words("finish.saved"))
        self.assertEqual(home.finish_name(), app.words("finish.only"))
        count = len(self.writes)
        self.assertEqual(count, len(set(self.writes)))
        press(app, "esc")
        home.power()
        app.draw()
        self.assertEqual(self.ids(app), ["back", "yes"])
        press(app, "enter")
        self.assertEqual((self.off, len(self.writes)), ([True], count))

    def test_one_hand_check_alone_is_saved_and_no_check_is_started(self):
        hand = fake_module("hand", auto=False)
        app, session, home = self.start(fake_module(), hand)
        session.record(hand, {"status": "passed", "seconds": 1, "by": "person"})
        with patch.object(session, "run_all", side_effect=AssertionError), \
                patch.object(home, "start", side_effect=AssertionError):
            home.power()
            app.draw()
            self.assertEqual(app.page.state(), "unsaved")
            press(app, "enter")
            settle(app)
        self.assertEqual(app.page.state(), "saved")
        self.assertEqual(list(next(v for k, v in self.files.items() if k.startswith("pcm-checkup"))["checks"]), ["hand"])
        self.assertEqual(set(session.records), {"hand"})

    def test_one_file_that_fails_is_not_a_save(self):
        app, session, home = self.measured()
        session.outputs["bad"] = ("txt", lambda *given: 1 / 0)
        home.power()
        app.draw()
        for _ in range(2):
            press(app, "enter")
            settle(app)
            app.draw()
            self.assertEqual((app.page.state(), self.off), ("failed", []))
            self.assertEqual(app.page.body()[0].text, app.words("finish.failed"))
            self.assertEqual(self.ids(app), ["back", "discard", "save"])
        self.assertTrue(self.files)
        del session.outputs["bad"]
        press(app, "enter")
        settle(app)
        self.assertEqual(app.page.state(), "saved")

    def test_a_later_save_that_fails_is_no_longer_saved(self):
        app, session, home = self.measured()
        home.power()
        app.draw()
        press(app, "enter")
        settle(app)
        self.assertEqual(app.page.state(), "saved")
        press(app, "esc")
        app.words.add(listing.TEXT)
        sale = listing.ListingPage(app, session)
        app.open(sale)
        with patch.object(sessions.medium, "save_payload", side_effect=OSError("SECRET")):
            sale.save()
            settle(app)
        self.assertEqual(sale.note[0], "home.saveFailed")
        app.close(sale)
        self.assertEqual(home.finish_name(), app.words("finish.save"))
        home.open(fake_module())  # Another page clears the note of the home screen, not what happened.
        app.back()
        home.power()
        app.draw()
        self.assertEqual((app.page.state(), self.ids(app)), ("failed", ["back", "discard", "save"]))
        press(app, "enter")
        settle(app)
        self.assertEqual(app.page.state(), "saved")

    def test_the_drive_is_pulled_out_while_saving(self):
        app, session, home = self.measured()
        home.power()
        app.draw()

        def pulled(*given, **more):
            session.path("/sys/dev/block/8_1").rmdir()
            raise OSError("SECRET")
        with patch.object(sessions.medium, "save_payload", pulled):
            press(app, "enter")
            settle(app)
        app.draw()
        self.assertEqual(app.page.state(), "usbGone")
        self.assertEqual(self.ids(app), ["back", "discard"])
        press(app, "enter")  # The way back is chosen at first.
        self.assertEqual((app.page, self.off), (home, []))

    def test_started_without_a_usb_drive(self):
        app, session, home = self.measured(identity=None)
        self.assertEqual(home.finish_name(), app.words("finish.only"))
        home.power()
        app.draw()
        self.assertEqual((app.page.state(), self.ids(app)), ("noUsb", ["back", "discard"]))
        press(app, "enter")
        self.assertIs(app.page, home)

    def test_throwing_away_is_asked_and_enter_goes_back(self):
        app, session, home = self.measured()
        home.power()
        finish = app.page
        app.draw()
        press(app, "left", "enter")
        self.assertEqual(app.page.text, app.words("finish.discardAsk"))
        press(app, "enter")
        self.assertEqual((app.page, self.off, self.writes), (finish, [], []))
        press(app, "enter", "right", "enter")
        self.assertEqual((self.off, self.writes), ([True], []))

    def test_keys_during_a_save(self):
        app, session, home = self.measured()
        begun, go = threading.Event(), threading.Event()
        calls = []

        def save():
            calls.append(1)
            begun.set()
            go.wait(5)
            session.saved = True
            session.written.add("one")
        with patch.object(session, "save", save):
            home.power()
            app.draw()
            press(app, "enter")
            self.assertTrue(begun.wait(5))
            self.assertEqual(app.page.buttons(), [])  # A save cannot be stopped, so nothing says it can.
            press(app, "enter", "esc", "enter", "esc", "space")
            go.set()
            settle(app)
        self.assertEqual((calls, self.off, app.page.state()), ([1], [], "saved"))

    def test_the_mothership_cannot_stop_a_save_either(self):
        app, session, home = self.measured()
        go = threading.Event()
        with patch.object(session, "save", lambda: go.wait(5)):
            home.save()
            saving = app.page
            app.back()  # what its "cancel" does
            app.draw()
            self.assertEqual((app.page, saving.stopping, saving.job.stop.is_set()), (saving, False, False))
            go.set()
            settle(app)

    def test_back_to_the_same_place(self):
        found = [fake_module(key, auto=False) for key in ("one", "two", "three")]
        for module in found:
            module.GROUP = "hand"
        app, session, home = self.start(*found)
        session.condition, session.saved = session.collected, False
        home.guide()
        guide = app.page
        guide.advance(skip=True)
        app.draw()
        at, skipped = guide.at, set(guide.skipped)
        press(app, "left", "left", "enter")
        self.assertIsInstance(app.page, pages.FinishPage)
        press(app, "enter")  # Saves here, over the guide.
        settle(app)
        press(app, "esc")
        self.assertEqual((app.page, guide.at, set(guide.skipped), app.focus), (guide, at, skipped, "finish"))
        press(app, "esc")
        home.results()
        results = app.page
        app.draw()
        app.focus = "finish"
        press(app, "enter", "esc")
        self.assertEqual((app.page, app.focus), (results, "finish"))
        press(app, "esc")
        app.focus = "power"
        press(app, "enter", "esc")
        self.assertEqual((app.page, app.focus), (home, "power"))


class SoundAnswers(unittest.TestCase):
    def test_answers_not_recorded_yet_are_asked_about(self):
        app, session, home = make([sound])
        self.addCleanup(session.folder.cleanup)
        session.command = lambda *given, **more: ""
        page = sound.page(app, session)
        with patch.object(page, "opened"):
            app.open(page)
        page.answers = {"left": "skip"}
        self.assertTrue(page.back())
        page.answers = {"left": "yes"}
        page.picking = [("one",)]
        self.assertFalse(page.back())  # Closes the list first and asks nothing.
        self.assertIs(app.page, page)
        self.assertFalse(page.picking)
        for name in ("enter", "esc"):
            app.back()
            app.draw()
            self.assertIsInstance(app.page, pages.MessagePage)
            press(app, name)
            self.assertIs(app.page, page)
        self.assertEqual(page.answers, {"left": "yes"})
        app.back()
        app.draw()
        press(app, "right", "enter")
        self.assertIs(app.page, home)
        self.assertNotIn("sound", session.records)

    def test_back_from_the_list_of_devices_by_key(self):
        app, session, home = make([sound])
        self.addCleanup(session.folder.cleanup)
        page = sound.page(app, session)
        with patch.object(page, "opened"):
            app.open(page)
        page.outputs = [(0, 0, False), (1, 0, False)]
        app.draw()
        app.focus = "output"
        press(app, "enter")
        self.assertTrue(page.picking)
        app.handle(("key", "esc", 0, 1))
        app.step()  # The loop draws only when something asked for it.
        self.assertFalse(page.picking)
        self.assertIn("output", [widget.id for widget, _ in app.hits])
        app.focus = "output"
        app.handle(("key", "enter", 0, 1))
        self.assertTrue(page.picking)


if __name__ == "__main__":
    unittest.main()
