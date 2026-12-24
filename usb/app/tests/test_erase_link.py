"""What the other side can do with the erasing start: one erasure that was allowed here, and nothing else."""
import json
import queue
import threading
import time
import types
import unittest
from unittest.mock import patch

import erase.pages as erase_pages
import pages
import session as sessions
import ui
from erase import last4
from erase.desk import Entry
from link.erasing import EraseOperations
from link.operations import Operations
from link.server import Refused
from link.service import Link
from tests import test_erase_pages as screens
from tests.test_app import make, press, settle
from tests.test_erase_run import SERIAL

NOTHING = {"vendor": None, "product": None}


class OtherSide(screens.Base):
    """The screen of the erasing start, and requests as a connection thread makes them."""
    keep, open = screens.Screens.keep, screens.Screens.open
    widget, choose, words = screens.Screens.widget, screens.Screens.choose, screens.Screens.words
    wrote, hold, click, finish = screens.Screens.wrote, screens.Screens.hold, screens.Screens.click, screens.Screens.finish

    def setUp(self):
        super().setUp()
        self.files, self.full = {}, False
        for target in (patch.object(sessions.medium, "save_payload", self.keep),
                       patch.object(erase_pages, "gigabytes", lambda facts: 256)):
            target.start()
            self.addCleanup(target.stop)
        self.session.identity = ("8:240", "sdz")

    def connect(self):
        """A stand-in for the connection: only its number matters to the screen."""
        self.now = 1000.0
        self.app.clock = lambda: self.now
        self.app.link = types.SimpleNamespace(connection=1, close=lambda: None, end=lambda: None)
        self.ops = EraseOperations(self.app, self.session, NOTHING)

    def ask(self, op, connection=1, state=None, **fields):
        answer = []
        state = {"connection": connection} if state is None else state

        def call():
            try:
                answer.append(self.ops({**fields, "id": 1, "op": op}, state))
            except Exception as exc:
                answer.append(exc)
        thread = threading.Thread(target=call, daemon=True)
        thread.start()
        end = time.monotonic() + 10
        while thread.is_alive() and time.monotonic() < end:
            self.app.step()
            thread.join(0.01)
        self.app.step()
        if isinstance(answer[0], Exception):
            raise answer[0]
        return answer[0]

    def status(self, connection=1):
        return self.ask("status", connection)[0]

    def refused(self, word, op, connection=1, **fields):
        with self.assertRaisesRegex(Refused, f"^{word}$"):
            self.ask(op, connection, **fields)

    def allow(self):
        self.open()
        self.connect()
        self.choose()
        press(self.app, "2", "5", "6")
        self.widget("allow").action()
        self.app.draw()
        self.assertIsInstance(self.app.page, erase_pages.PermitPage)
        return self.app.page

    def nothing_starts(self, ident, connection=1):
        with patch.object(erase_pages.DrivesPage, "erase") as erased:
            self.refused("notAllowed", "erase", connection, permit=ident)
        self.assertEqual(erased.call_count, 0)
        self.assertEqual(self.wrote(), [])

    def test_the_one_allowed_erasure_starts_once(self):
        page = self.allow()
        self.assertEqual(self.wrote(), [])
        permit = self.status()["erase"]["permit"]
        self.assertRegex(permit["id"], r"\A[0-9a-f]{32}\Z")
        self.assertEqual(permit, {"id": page.id, "seconds": 7200,
                                  "drive": {"model": page.drive["facts"]["model"], "gb": 256,
                                            "serialLast4": "9Z8Y", "method": page.drive["plan"]["methods"][0]["id"]}})
        page.agreed = ("agreed here",)
        with patch.object(erase_pages.DrivesPage, "erase") as erased:
            self.assertEqual(self.ask("erase", permit=page.id), ({}, None))
            self.refused("notAllowed", "erase", permit=page.id)
        self.assertEqual([call.args for call in erased.call_args_list], [(page.drive, ("agreed here",))])
        self.assertIs(self.app.page, self.home)
        self.assertIsNone(self.status()["erase"]["permit"])

    def test_without_a_permission_nothing_starts(self):
        self.open()
        self.connect()
        self.nothing_starts("0" * 32)
        self.choose()
        press(self.app, "2", "5", "6")
        self.assertIsInstance(self.app.page, erase_pages.ConfirmPage)
        self.nothing_starts("0" * 32)
        self.assertIsNone(self.status()["erase"]["permit"])

    def test_the_id_must_be_that_of_the_permission(self):
        page = self.allow()
        for ident in (None, 5, "", "0" * 32, page.id[:-1], page.id.upper() + " ", "\udcff"):
            self.nothing_starts(ident)
        self.assertIs(self.app.page, page)

    def test_the_permission_ends_after_two_hours(self):
        page = self.allow()
        self.now += erase_pages.PERMIT_SECONDS
        self.nothing_starts(page.id)

    def test_the_screen_closes_an_old_permission_and_says_why(self):
        for change, reason in ((lambda: setattr(self, "now", self.now + 7200), "erase.permit.expired"),
                               (lambda: setattr(self.app.link, "connection", None), "erase.permit.disconnected"),
                               (lambda: setattr(self.app.link, "connection", 2), "erase.permit.disconnected")):
            self.setUp()
            self.allow()
            change()
            self.app.dirty = True
            self.app.step()
            self.app.step()
            self.assertIsInstance(self.app.page, pages.MessagePage)
            self.assertEqual(self.words(), self.app.words(reason))
            self.assertEqual([type(one) for one, _, _ in self.app.pages], [erase_pages.DrivesPage, pages.MessagePage])

    def test_another_connection_has_no_permission(self):
        page = self.allow()
        self.nothing_starts(page.id, 2)  # an old request of another connection
        self.app.link.connection = 2  # connected again before the screen noticed
        self.nothing_starts(page.id, 2)
        page = self.allow()
        self.app.link.connection = 2
        self.nothing_starts(page.id, 1)  # it arrived before the connection ended
        page = self.allow()
        self.app.link.connection = None
        self.nothing_starts(page.id, None)

    def test_a_cancelled_permission_is_gone(self):
        for name in ("esc", "enter"):
            self.setUp()
            page = self.allow()
            press(self.app, name)
            self.assertIs(self.app.page, self.home)
            self.nothing_starts(page.id)

    def test_only_the_page_on_top_is_a_permission(self):
        page = self.allow()
        self.app.open(pages.MessagePage(self.app, "x", "y"))
        self.nothing_starts(page.id)
        self.assertIsNone(self.status()["erase"]["permit"])

    def test_the_button_needs_a_connection_and_the_same_as_erasing(self):
        self.open()
        self.choose()
        self.assertIsNone(self.widget("allow"))  # there is no connection
        self.connect()
        self.app.link.connection = None
        self.assertIsNone(self.widget("allow"))
        self.app.link.connection = 1
        self.assertFalse(self.widget("allow").enabled)
        page = self.app.page
        page.allow()
        self.assertIs(self.app.page, page)
        press(self.app, "2", "5", "6")
        button = self.widget("allow")
        self.assertTrue(button.enabled)
        self.app.link.connection = None  # gone between the drawing and the click
        button.action()
        self.assertIs(self.app.page, page)
        self.app.link.connection = 1
        self.app.open(pages.MessagePage(self.app, "x", "y"))
        button.action()  # a button of a page that is covered
        self.assertIsInstance(self.app.page, pages.MessagePage)

    def test_a_disconnection_does_not_stop_the_erasure(self):
        gate = threading.Event()
        self.addCleanup(gate.set)
        real = erase_pages.Desk.erase

        def slow(desk, drive, agreed=(), *rest):
            gate.wait(20)
            return real(desk, drive, agreed, *rest)
        with patch.object(erase_pages.Desk, "erase", slow):
            page = self.allow()
            before = self.session.revision
            self.ask("erase", permit=page.id)
            self.app.link.connection = None
            self.app.step()
            self.app.link.connection = 2
            running = self.status(2)
            self.assertEqual((running["job"]["what"], running["busy"], running["erase"]["running"]["serialLast4"],
                              running["erase"]["done"]), ("erase", True, "9Z8Y", []))
            press(self.app, "esc")  # the question before stopping covers the progress
            self.assertEqual(self.status(2)["job"]["what"], "erase")
            press(self.app, "enter")
            self.assertEqual(self.ask("results", 2)[0], {"files": []})
            self.nothing_starts_while_busy(page.id)
            self.finish(gate)
        entry = self.home.desk.entries[0]
        self.assertEqual((entry.record["verdict"], entry.saved), ("completed", True))
        self.home.job.thread.join(20)  # the drives are looked for again
        self.app.step()
        done = self.status(2)
        self.assertEqual((done["job"], done["busy"], done["measured"], done["saved"], done["records"]),
                         (None, False, False, True, {}))
        self.assertGreater(done["revision"], before)
        self.assertIsNone(done["erase"]["running"])
        self.assertEqual(done["erase"]["done"], [{"drive": {"model": entry.record["drive"]["model"], "gb": 256,
                                                            "serialLast4": "9Z8Y", "method": entry.record["method"]},
                                                  "verdict": "completed", "at": entry.record["at"], "warnings": []}])

    def nothing_starts_while_busy(self, ident):
        with patch.object(erase_pages.DrivesPage, "erase") as erased:
            self.refused("notAllowed", "erase", 2, permit=ident)
        self.assertEqual(erased.call_count, 0)

    def test_a_record_saved_while_it_is_being_asked_for_keeps_its_name(self):
        page = self.allow()
        self.full = True
        self.ask("erase", permit=page.id)
        self.home.erasing.thread.join(20)
        self.app.step()
        self.full = False
        stamp = self.session.unique_stamp

        def meanwhile():
            with patch.object(self.session, "unique_stamp", stamp):
                self.home.desk.save()
            return "20000101-000000"

        with patch.object(self.session, "unique_stamp", meanwhile):
            told = self.home.desk.results()
        self.assertEqual(sorted(told), sorted(self.files))
        self.assertEqual(self.home.desk.results(), told)

    def test_the_results_are_the_records_and_the_pictures(self):
        page = self.allow()
        self.full = True
        self.ask("erase", permit=page.id)
        self.home.erasing.thread.join(20)
        self.app.step()
        self.assertFalse(self.status()["saved"])
        state = {"connection": 1}
        unsaved = self.ask("results", state=state)[0]["files"]
        self.assertEqual(sorted(one["name"][-4:] for one in unsaved), [".txt", "json"])
        self.assertEqual(self.ask("results", state=state)[0]["files"], unsaved)  # not another copy each time
        self.assertTrue(all(one["name"].startswith("pcm-erase-") for one in unsaved))
        self.full = False
        before = self.session.revision
        self.home.desk.save()
        self.assertGreater(self.session.revision, before)
        self.session.screens["pcm-screen-20260101-000000.png"] = b"picture"
        self.app.words.language = "en"  # what was saved is sent, not made again
        files = self.ask("results", state=state)[0]["files"]
        self.assertEqual(sorted(one["name"] for one in files),
                         sorted([*self.files, "pcm-screen-20260101-000000.png"]))
        for one in files:
            data = self.ask("file", state=state, name=one["name"])[1]
            if one["name"] in self.files:
                self.assertEqual(data, self.files[one["name"]])
            self.assertNotIn(SERIAL.encode(), data)
        self.assertNotIn(SERIAL, json.dumps([self.status(), files]))
        self.assertNotIn("/dev", json.dumps(self.status()))

    def test_a_request_that_the_screen_did_not_begin_never_starts_anything(self):
        page = self.allow()
        self.ops.patience = 0.05
        with patch.object(erase_pages.DrivesPage, "erase") as erased:
            with self.assertRaisesRegex(Refused, "^busy$"):  # The screen takes no step meanwhile.
                self.ops({"id": 1, "op": "erase", "permit": page.id}, {"connection": 1})
            self.app.step()
            self.assertEqual(erased.call_count, 0)
            self.assertIs(self.app.page, page)
            self.ops.patience = 10
            self.ask("erase", permit=page.id)
            self.assertEqual(erased.call_count, 1)

    def test_a_request_that_began_is_never_said_to_be_refused(self):
        def broken(home, *rest):
            raise ValueError()

        def slow(home, *rest):
            time.sleep(1)
        for act, problem in ((broken, ValueError), (slow, queue.Empty)):
            self.setUp()
            page = self.allow()
            self.ops.patience = 0.5
            with patch.object(erase_pages.DrivesPage, "erase", act), self.assertRaises(problem):
                self.ask("erase", permit=page.id)

    def test_what_the_person_has_to_know_is_told_with_the_verdict(self):
        self.open()
        self.connect()
        for reason, notes, wanted in ((None, [], []), ("stillRunning", ["passwordLeft"], ["stillRunning", "passwordLeft"]),
                                      ("passwordLeft", ["passwordLeft"], ["passwordLeft"]),
                                      ("error", ["hpa", "readOnlyNotRestored"], ["readOnlyNotRestored"])):
            record = {"drive": {"model": "Example Disk", "bytes": 0, "serialLast4": None}, "method": None,
                      "verdict": "incomplete", "at": "2026-01-01T00:00:00Z", "reason": reason, "notes": notes}
            self.home.desk.entries = [Entry(record)]
            self.assertEqual(self.status()["erase"]["done"][0]["warnings"], wanted)

    def test_a_very_short_serial_number_is_not_told(self):
        self.assertEqual([last4(serial) for serial in (None, "", "AB12", "AB123")], [None, None, None, "B123"])

    def test_no_picture_is_taken_while_waiting_for_the_other_side(self):
        self.allow()
        self.refused("private", "picture")

    def test_nothing_of_a_drive_that_is_waiting_tells_who_it_is(self):
        page = self.allow()
        told = json.dumps(self.status())
        for key in ("serial", "wwn", "dev"):
            value = page.drive["facts"].get(key)
            if value:
                self.assertNotIn(str(value), told)

    def test_each_start_has_only_its_own_requests(self):
        self.open()
        self.connect()
        for op in ("start", "cancel", "unknown", "modules", "__init__"):
            self.refused("unknown", op, what="all")
            self.assertFalse(hasattr(self.ops, "op_" + op))
        hello = self.ask("hello", language="en")[0]
        self.assertEqual((hello["mode"], hello["modules"], hello["vendor"], hello["product"]), ("erase", [], None, None))
        app, session, _ = make([])
        check = Operations(app, session, NOTHING)
        with self.assertRaisesRegex(Refused, "^unknown$"):
            check({"id": 1, "op": "erase", "permit": "0" * 32}, {"connection": 1})
        self.assertFalse(hasattr(check, "op_erase"))

    def test_the_name_of_this_pc_is_read_once_by_the_first_look(self):
        read = []

        def name(session):
            read.append(self.home_desk().busy.locked())
            return {"vendor": "Example", "product": "Model 1"}
        desks = []
        real = erase_pages.Desk.__init__

        def init(desk, *args):
            real(desk, *args)
            desks.append(desk)
        self.home_desk = lambda: desks[-1]
        with patch("link.operations.about_machine", name), patch.object(erase_pages.Desk, "__init__", init):
            self.open()
            self.home.look()
            settle(self.app)
        self.assertEqual(read, [True])
        self.assertEqual(self.home.desk.machine, {"vendor": "Example", "product": "Model 1"})
        with patch("link.operations.about_machine", side_effect=OSError):
            self.open()
        self.assertEqual(self.home.desk.machine, NOTHING)
        self.assertIsNotNone(self.widget("drive0").action)

    def test_the_connection_screen_of_the_erasing_start(self):
        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                self.setUp()
                self.open(size)
                self.app.words.language = language
                row = self.widget("link")
                with patch.object(Link, "start"):
                    row.action()
                link = self.app.link
                self.addCleanup(link.close)
                self.assertIs(link.operations, EraseOperations)
                self.assertIs(link.machine, self.home.desk.machine)
                self.assertIsNone(link.connection)
                self.app.draw()
                self.assertIn(self.app.words("link.aboutErase"), self.words())
                press(self.app, "esc")
                self.assertIs(self.app.page, self.home)
                link.state = "on"
                link.server = types.SimpleNamespace(closed=False, connection=7)
                self.assertEqual(link.connection, 7)
                self.choose()
                press(self.app, "2", "5", "6")
                self.app.draw()
                self.fits(size, {"back", "allow", "erase"})
                self.widget("allow").action()
                self.app.draw()
                self.fits(size, {"back"})
                link.state = "stopping"  # ending: the server may not be closed yet
                self.assertIsNone(link.connection)
                link.state, link.server.closed = "on", True
                self.assertIsNone(link.connection)
                link.server, link.state = None, "off"

    def test_the_four_buttons_of_the_confirmation_fit(self):
        self.fake.enabled = True  # a password that can be removed: one button more
        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                self.open(size)
                self.connect()
                self.app.words.language = language
                self.choose()
                press(self.app, "2", "5", "6")
                self.app.draw()
                self.fits(size, {"back", "release", "allow", "erase"})

    def fits(self, size, wanted):
        shown = {widget.id: box for widget, box in self.app.hits if box}
        self.assertLessEqual(wanted, set(shown))
        boxes = sorted(shown[name] for name in wanted)
        for left, right in zip(boxes, boxes[1:]):
            self.assertLessEqual(left[2], right[0], (size, self.app.words.language))
        for name, box in shown.items():
            self.assertGreaterEqual(box[0], 0, (size, self.app.words.language, name))
            self.assertLessEqual(box[2], size[0], (size, self.app.words.language, name))

    def test_a_broken_connection_part_does_not_stop_erasing(self):
        self.open()
        with patch("link.service.Link", side_effect=OSError("SECRET")):
            self.widget("link").action()
        self.app.draw()
        self.assertIs(self.app.page, self.home)
        self.assertIn(self.app.words("erase.page.noLink"), self.words())
        with patch.dict("sys.modules", {"modules.link": None}), patch("modules.link", None, create=True):
            import modules
            del modules.link
            self.open()
        self.assertIsNone(self.widget("link"))
        self.choose()
        press(self.app, "2", "5", "6")
        self.assertIsNone(self.widget("allow"))
        self.assertTrue(self.widget("erase").enabled)

    def test_a_broken_screen_ends_the_connection_first_and_waits_anyway(self):
        main = screens.main
        for broken in (False, True):
            order = []

            def act(word):
                order.append(word)
                if broken:
                    raise OSError("SECRET")

            class Broken(screens.screen.MemoryScreen):
                def __init__(self):
                    super().__init__(640, 480)

                def close(self):
                    order.append("closed")

            def run(app):
                app.link = types.SimpleNamespace(end=lambda: act("end"), close=lambda: act("close"))
                raise ValueError("the screen")
            options = {"mode": "erase"}
            with patch.object(screens.screen, "Framebuffer", Broken), patch.object(screens.inputs, "Inputs"), \
                    patch.object(main.medium, "live_medium", side_effect=OSError), \
                    patch.object(main.medium, "display"), patch.object(ui.App, "run", run), \
                    patch.object(erase_pages, "real_io"), \
                    patch.object(erase_pages, "outlast", lambda home, say: order.append("waited") or False):
                with self.assertRaisesRegex(ValueError, "the screen"):
                    main.run_screen(options)
            self.assertEqual(order, ["end", "closed", "waited", "close", "closed"])
            self.assertFalse(options["erasing"])


if __name__ == "__main__":
    unittest.main()
