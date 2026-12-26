"""Regression cases for the inspection shell."""
from concurrent.futures import ThreadPoolExecutor
import time
import unittest
from unittest.mock import patch

import dashboard
import erase.pages
import modules.windows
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

    def test_charging_without_known_source(self):
        for name, kind, field, value in (("ac", "Mains", "online", "0"), ("BAT", "Battery", "status", "Charging")):
            power = self.s.path("/sys/class/power_supply")/name
            power.mkdir(parents=True)
            (power/"type").write_text(kind)
            (power/field).write_text(value)
        self.assertIsNone(self.s.power_supply()[1])

    def test_retry_hand(self):
        for status in ("cancelled", "error"):
            self.s.record(self.first, {"status": status})
            self.s.record(self.last, {"status": "unsupported"})
            self.assertEqual(self.home.pending(), [self.first])
            self.home.guide()
            guide = self.app.page
            self.assertEqual(guide.steps, [self.first])
            self.app.draw()
            press(self.app, "left", "enter")
            self.assertEqual(guide.skipped, {"first": "guide.skipped"})
            self.app.back()
            self.assertEqual(self.s.records["first"]["status"], status)

    def test_progress_counts(self):
        self.s.record(self.auto, {"status": "error"})
        self.s.record(self.first, {"status": "cancelled"})
        self.s.record(self.last, {"status": "failed", "seconds": 1})
        self.assertEqual(self.home.counts(), [(0, 1), (1, 2)])
        self.s.record(self.auto, {"status": "cancelled"})
        self.s.record(self.first, {"status": "error"})
        self.assertEqual(self.home.counts(), [(0, 1), (1, 2)])
        counts, _ = pages.ResultsPage(self.home).report()
        self.assertEqual(counts, {"status.error": 1, "status.cancelled": 1, "status.failed": 1})

    def test_primary(self):
        def check(name, keys, action):
            self.app.draw()
            button = next(w for w, _ in self.app.hits if getattr(w, "primary", False))
            self.assertEqual((self.app.focus, button.name, button.action), (button.id, name, action))
            self.assertEqual([w.id for w, _ in self.app.hits if w.id in ("all", "hand", "results")], keys)
            return self.app.nav[button.id]

        box = check("まとめて検査する", ["hand", "results"], self.home.start)
        self.s.record(self.auto, {"status": "passed"})
        self.assertEqual(check("続けて確かめる", ["all", "results"], self.home.guide), box)
        for m in (self.first, self.last):
            self.s.record(m, {"status": "passed"})
        self.assertEqual(check("USB に保存する", ["all", "results"], self.home.save), box)
        self.home.removed = True
        check("検査結果", ["all"], self.home.results)
        self.home.removed, self.s.saved = False, True
        self.assertEqual(check("検査結果", ["all"], self.home.results), box)
        press(self.app, "enter")
        self.assertIsInstance(self.app.page, pages.ResultsPage)

    def test_usb_ready(self):
        self.s.condition = None
        self.assertEqual(next(self.home.facts()), ("USB あり", "dim"))
        self.s.record(self.auto, {"status": "passed"})
        self.assertEqual(next(self.home.facts()), ("USB 未保存", "warning"))
        self.s.written.add("condition")
        self.s.saved = True
        self.assertEqual(next(self.home.facts()), ("USB 保存済み", "good"))
        self.s.records.clear()
        self.s.written.clear()
        self.app.words.language = "en"
        home = erase.pages.start(self.app, self.s, io=object())
        self.assertEqual(next(home.facts()), ("USB ready", "dim"))

    def test_windows(self):
        win = modules.windows
        app, s, h = make([win])
        self.addCleanup(s.folder.cleanup)
        s.record(win, {"status": "passed"})
        for language, text in (("ja", "読めた項目は満たす"), ("en", "Met where read")):
            app.words.language = language
            self.assertEqual(h.status(win), (text, ""))
            widgets = pages.ResultsPage(h).body()
            self.assertEqual(widgets[0].counts, [(text, "", 1)])
            self.assertEqual(widgets[-1].status[0], text)
            expected = app.words("windows.passed")
            self.assertIn("CPU", expected)
            self.assertEqual(pages.CheckPage(app, s, win).body()[1].status[0], expected)
            self.assertEqual(pages.status_key(s.records["windows"], win), "windows.passed")

    def test_summary(self):
        results = pages.ResultsPage(self.home)
        self.assertFalse(any(isinstance(w, dashboard.Totals) for w in results.body()))
        self.s.record(self.first, {"status": "passed", "by": "person"})
        summary, *rest = results.body()
        row = next(w for w in rest if w.id == "first")
        self.assertEqual(summary.counts, [(*row.status, 1)])
        self.assertEqual(row.status[1], "good")

    def test_reasons(self):
        self.auto.lines = lambda r, t: [("first", "value", ""), ("warn", "this", "warning"), ("bad", "more", "danger")]
        self.first.lines = lambda r, t: [("danger", "", "danger")]
        self.last.lines = lambda r, t: [("none", "no reason", "dim")]
        for module, status in ((self.auto, "attention"), (self.first, "failed"), (self.last, "attention")):
            self.s.record(module, {"status": status, "reason": "SECRET"})
        widgets = pages.ResultsPage(self.home).body()
        rows = [w for w in widgets if isinstance(w, dashboard.Tile)]
        self.assertEqual([w.reason for w in rows], ["danger", "warn  this", ""])
        self.assertGreater(rows[0].height(self.app, 500), rows[2].height(self.app, 500))

    def test_guide_heading(self):
        guide = pages.GuidePage(self.home)
        guide.advance()
        self.assertEqual(guide.title(), "2/2  続けて確かめる")
        self.assertEqual(guide.body()[0].title, self.app.words("last.title"))
