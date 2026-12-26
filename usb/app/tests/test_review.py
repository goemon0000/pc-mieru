"""Regression cases for the inspection shell."""
from concurrent.futures import ThreadPoolExecutor
import time
import unittest
from unittest.mock import patch

import pages
import ui
from link.operations import Operations
from tests.test_app import fake_module, make, press, settle


def hand(key):
    module = fake_module(key, auto=False)
    module.GROUP = "hand"
    module.page = lambda app, session: ui.Page(app)
    return module


class Shell(unittest.TestCase):
    def setUp(self):
        self.auto, self.first, self.last = fake_module(), hand("first"), hand("last")
        self.app, self.s, self.home = make([self.auto, self.first, self.last])
        self.addCleanup(self.s.folder.cleanup)
        self.s.condition = self.s.collected
        self.remote = Operations(self.app, self.s, {})
        self.pool = ThreadPoolExecutor(1)
        self.addCleanup(self.pool.shutdown)

    def remote_call(self, call):
        future = self.pool.submit(call)
        while not future.done():
            time.sleep(.001)
            self.app.step()
        return future.result()

    def job_over_guide(self, name, at):
        self.home.guide()
        guide = self.app.page
        for _ in range(at):
            guide.advance()
        self.app.draw()
        self.assertFalse(self.remote.may_start())
        # Force a delivery over the guide without opening up the real start policy.
        self.s.identity = None
        with patch.object(self.remote, "may_start", return_value=True):
            self.remote_call(lambda: self.remote.op_start({"what": name}, {}))
        settle(self.app)
        self.assertIs(self.app.page, guide)
        self.assertEqual((guide.at, guide.skipped), (at, {m.KEY: "guide.skipped" for m in guide.steps[:at]}))

    def test_remote_middle(self):
        self.job_over_guide("all", 1)

    def test_remote_end(self):
        self.job_over_guide("demo", 2)

    def test_only_own_page(self):
        self.home.guide()
        guide = self.app.page
        self.home.open(self.first)
        self.app.back()
        self.assertEqual(guide.at, 0)
        self.app.draw()
        press(self.app, "enter")
        self.app.open(ui.Page(self.app))
        self.app.back()
        self.assertEqual(guide.at, 0)
        self.app.back()
        self.assertEqual(guide.at, 1)

    def changes(self, call):
        old = self.app.image
        self.remote_call(lambda: self.remote.on_screen(call))
        self.assertIsNot(old, self.app.image)
        self.assertFalse(self.app.dirty)
        self.app.step()
        before = self.app.image
        self.remote_call(lambda: self.remote.op_status({}, {}))
        self.assertIs(before, self.app.image)

    def test_posted_result(self):
        self.s.record(self.auto, {"status": "passed"})
        for page in (self.home, pages.ResultsPage(self.home)):
            if page is not self.home:
                self.app.open(page)
            self.app.draw()
            self.changes(lambda: self.s.record(self.auto, {"status": "unsupported"}))
            self.changes(lambda: self.s.record(self.auto, {"status": "passed"}))

    def test_posted_note(self):
        self.changes(lambda: setattr(self.home, "note", ("home.saveFailed", "danger")))
        self.home.results()
        self.app.draw()
        self.changes(lambda: setattr(self.home, "note", ("home.noUsb", "warning")))

    def test_posted_save(self):
        self.s.written.add("condition")
        self.s.saved = False
        self.app.draw()
        self.changes(lambda: setattr(self.s, "saved", True))
        self.home.results()
        self.app.draw()
        self.changes(lambda: setattr(self.s, "saved", False))
        self.assertIn("save", self.app.nav)

    def test_posted_language(self):
        self.changes(self.home.language)
        self.home.results()
        self.app.draw()
        self.changes(self.home.language)

    def test_old_saved_notice(self):
        self.home.note = "home.saved", "good"
        self.s.record(self.auto, {"status": "passed"})
        self.assertEqual(next(self.home.notes()).text, self.app.words("home.unsaved"))
        self.assertIn(self.app.words("home.unsaved"), [w.text for w in pages.ResultsPage(self.home).body()
                                                      if isinstance(w, ui.Label)])

    def test_remote_stop(self):
        with patch.object(pages, "Job") as worker:
            worker.return_value.message, worker.return_value.fraction = "", None
            job = pages.JobPage(self.app, "sample", None, None)
            self.app.open(job)
            self.app.draw()
            self.remote.on_screen = lambda call: call()
            self.remote.op_cancel({}, {})
            self.assertTrue(self.app.dirty)
            self.assertFalse(job.buttons()[0].enabled)

    def test_usb_power(self):
        def supply(name, **fields):
            path = self.s.path("/sys/class/power_supply")/name
            path.mkdir(parents=True, exist_ok=True)
            for key, value in fields.items():
                (path/key).write_text(value)

        supply("port", type="USB", online="0")
        self.assertIsNone(self.s.power_supply()[1])
        supply("port", online="1")
        self.assertIs(self.s.power_supply()[1], True)
        supply("port", type="USB_PD", online="2")
        supply("ac", type="Mains", online="0")
        self.assertIs(self.s.power_supply()[1], True)
        supply("port", scope="Device")
        self.assertIs(self.s.power_supply()[1], False)
        supply("ac", online="1")
        self.assertIs(self.s.power_supply()[1], True)

    def test_discharging(self):
        power = self.s.path("/sys/class/power_supply/BAT")
        power.mkdir(parents=True)
        (power/"type").write_text("Battery")
        (power/"status").write_text("Discharging")
        self.assertIs(self.s.power_supply()[1], False)
