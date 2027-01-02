"""What the screens say to check next, where a check could not tell."""
import copy
import types
import unittest
from unittest.mock import patch

import modules
import pages
import ui
from modules import battery, camera, cpu, drives, faults, memory, sound, windows
from session import collector
from tests.test_app import fake_module, make

READ = {"before": None, "after": {"smartPassed": True}}


def drive(device="sda", status="passed", smart=READ, **more):
    return dict({"device": device, "status": status, "smart": smart, "stoppedResponding": False}, **more)


NONE = {"before": None, "after": None}
LOST = drive("sdb", "attention", NONE, reason="noResponse", stoppedResponding=True)

CASES = (
    (cpu, {"status": "error", "reason": "workerStopped", "temperatureReason": "noSensor", "batteryLossWh": 0.2,
           "drainedOnAc": None}, ["nextStopped"]),
    (cpu, {"status": "passed", "temperatureReason": "noSensor", "batteryLossWh": 0.2, "drainedOnAc": None},
     ["nextSensor", "nextCharger"]),
    (cpu, {"status": "passed", "temperatureReason": None, "batteryLossWh": None, "drainedOnAc": None}, []),
    (cpu, {"status": "passed", "temperatureReason": None, "batteryLossWh": 0.0, "drainedOnAc": False}, []),
    (cpu, {"status": "attention", "temperatureReason": None, "batteryLossWh": 0.2, "drainedOnAc": None}, []),
    (cpu, {"status": "failed", "temperatureReason": None, "batteryLossWh": 0.2, "drainedOnAc": None}, []),
    (cpu, {"status": "cancelled", "temperatureReason": "noSensor", "batteryLossWh": 0.2, "drainedOnAc": None}, []),
    (memory, {"status": "unsupported", "reason": "lowMemory", "bootTestPasses": None, "bootTestBadKb": None}, ["nextBoot"]),
    (memory, {"status": "error", "reason": "timeout", "bootTestPasses": 0, "bootTestBadKb": None}, ["nextBoot"]),
    (memory, {"status": "error", "reason": "commandFailed", "bootTestPasses": 4, "bootTestBadKb": None}, ["nextMaker"]),
    (memory, {"status": "unsupported", "reason": "noTool", "bootTestPasses": None, "bootTestBadKb": 0}, ["nextMaker"]),
    (memory, {"status": "passed", "bootTestPasses": None, "bootTestBadKb": None}, []),
    (drives, {"status": "passed", "drives": [drive()], "notChecked": 0}, []),
    (drives, {"status": "passed", "drives": [drive(smart={"before": {"x": 1}, "after": None})], "notChecked": 0}, []),
    (drives, {"status": "passed", "drives": [drive(smart=NONE), drive("sdb", smart=NONE)], "notChecked": 0}, ["nextSmart"]),
    (drives, {"status": "attention", "drives": [LOST], "notChecked": 0}, ["nextKeep"]),  # nothing about its SMART
    (drives, {"status": "attention", "drives": [drive(smart=NONE), LOST], "notChecked": 0}, ["nextKeep", "nextSmart"]),
    (drives, {"status": "attention", "drives": [drive(smart=NONE), LOST], "notChecked": 2}, ["nextKeep", "nextHidden"]),
    (drives, {"status": "attention", "drives": [drive(status="attention", reason="slow")], "notChecked": 0}, []),
    (drives, {"status": "attention", "drives": [drive(status="attention", reason="smartFailing")], "notChecked": 0},
     ["nextKeep"]),
    (drives, {"status": "cancelled", "drives": [drive(status="cancelled", smart=NONE)], "notChecked": 1}, []),
    (drives, {"status": "cancelled", "drives": [LOST, drive(status="cancelled", smart=NONE)], "notChecked": 1}, ["nextKeep"]),
    (drives, {"status": "passed", "drives": [drive(), drive("sdb", "cancelled", NONE)], "notChecked": 0}, []),
    (drives, {"status": "unsupported", "reason": "noDrive", "drives": [], "notChecked": 0}, ["nextNone"]),
    (drives, {"status": "unsupported", "reason": "noDrive", "drives": [], "notChecked": 1}, ["nextHidden"]),
    (drives, {"status": "error", "reason": "listFailed"}, ["nextList"]),
    (battery, {"status": "unsupported", "reason": "noBattery", "batteries": []}, ["nextFitted"]),
    (battery, {"status": "passed", "batteries": [{"fullPercentOfDesign": 90}, {"fullPercentOfDesign": None}]}, ["nextReport"]),
    (battery, {"status": "passed", "batteries": [{"fullPercentOfDesign": 90}]}, []),
    (battery, {"status": "error", "reason": "timeout"}, ["nextAgain"]),
    (battery, {"status": "cancelled", "batteries": [{"fullPercentOfDesign": None}]}, []),
    (windows, {"status": "unsupported", "uefiBoot": False, "items": {"tpm": "unknown"}}, ["nextUefi", "nextTpm"]),
    (windows, {"status": "unsupported", "uefiBoot": None, "items": {"tpm": "met", "cpuList": "unknown"}}, []),
    (windows, {"status": "attention", "uefiBoot": True, "items": {"tpm": "unmet"}}, []),
    (faults, {"status": "error", "reason": "emptyLog"}, ["nextAgain"]),
    (faults, {"status": "error", "reason": "commandFailed"}, ["nextAgain"]),
    (faults, {"status": "unsupported", "reason": "noCommand"}, []),
    (sound, {"status": "unsupported", "reason": "noSound"}, ["nextWindows"]),
    (sound, {"status": "cancelled", "answers": {}}, []),
    (camera, {"status": "unsupported", "reason": "noCamera"}, ["nextSwitch"]),
    (camera, {"status": "attention", "answer": "issue"}, []),
)


def texts(widgets):
    return [w.text for w in widgets if isinstance(w, ui.Label)]


class Next(unittest.TestCase):
    def open(self, module, record, size=(640, 480)):
        app, session, _ = make([module], size)
        self.addCleanup(session.folder.cleanup)
        session.records[module.KEY] = record
        return app, session

    def test_each_reason_has_its_step(self):
        for module, record, expected in CASES:
            with self.subTest(module.KEY, record=record):
                before = copy.deepcopy(record)
                keys = module.after(record)
                self.assertEqual(keys, [f"{module.KEY}.{key}" for key in expected])
                self.assertTrue(all(key in module.TEXT for key in keys))
                self.assertEqual(record, before)

    def test_drives_in_any_order_say_the_same(self):
        found = [drive(smart=NONE), LOST, drive("sdc")]
        for entries in (found, found[::-1]):
            self.assertEqual(drives.after({"status": "attention", "drives": entries, "notChecked": 0}),
                             ["drives.nextKeep", "drives.nextSmart"])

    def test_a_check_that_broke_or_did_not_run_says_nothing(self):
        for module in modules.load():
            if hasattr(module, "after"):
                for status in ("error", "cancelled"):
                    self.assertEqual(module.after({"status": status}), [], module.KEY)
                self.assertEqual(pages.next_steps(module, None, lambda key: key), [])

    def test_only_steps_that_change_nothing(self):
        # No advice to open the PC, install something, or change a setting.
        for module in modules.load():
            for key, pair in module.TEXT.items():
                if key.startswith(module.KEY + ".next") and hasattr(module, "after"):
                    for word in ("差し直", "インストール", "分解", "変更して", "install", "reseat", "turn off", "disable"):
                        self.assertNotIn(word, " ".join(pair).lower(), key)
                    if "BIOS" in pair[0] and module is not battery:
                        self.assertIn("変えずに", pair[0], key)
                        self.assertIn("without changing", pair[1], key)

    def test_an_error_page_shows_the_step_but_reads_no_values(self):
        app, session = self.open(faults, {"status": "error", "reason": "emptyLog", "seconds": 0})
        with patch.object(faults, "lines", side_effect=AssertionError):
            shown = texts(pages.CheckPage(app, session, faults).body())
        self.assertEqual(shown[-2:], [app.words("check.next"), app.words("faults.nextAgain")])

    def test_no_heading_without_a_step(self):
        demo = fake_module()
        for module, record in ((demo, {"status": "passed", "seconds": 1}), (faults, {"status": "error"})):
            app, session = self.open(module, record)
            self.assertNotIn(app.words("check.next"), texts(pages.CheckPage(app, session, module).body()))

    def test_the_memory_page_names_the_boot_entry_once(self):
        record = {"status": "unsupported", "reason": "lowMemory", "testedMb": None, "bootTestPasses": None,
                  "bootTestBadKb": None, "bootTestBadRanges": None, "eccCorrected": None}
        app, session = self.open(memory, record)
        for language in ("ja", "en"):
            app.words.language = language
            body = pages.CheckPage(app, session, memory).body()
            text = " ".join(texts(body) + [w.value for w in body if isinstance(w, ui.Row)])
            self.assertEqual(text.count("Memory test before start"), 1)
        record = dict(record, status="passed", reason=None)
        self.assertIn(app.words("memory.bootNotRun"), str(memory.lines(record, app.words)))

    def test_the_details_of_a_hand_check(self):
        for module, reason, key in ((sound, "noSound", "sound.nextWindows"), (camera, "noCamera", "camera.nextSwitch")):
            app, session = self.open(module, {"status": "unsupported", "reason": reason})
            page = pages.DetailsPage(types.SimpleNamespace(app=app, session=session), module)
            self.assertEqual(texts(page.body())[-1], app.words(key))

    def test_the_drives_page_without_a_result(self):
        for found, key in ((([], 0), "nextNone"), (([], 2), "nextHidden"),
                           (collector.Unavailable("unsupported"), "nextList")):
            app, session, _ = make([drives], (640, 480))
            self.addCleanup(session.folder.cleanup)
            with patch.object(drives, "find_drives", side_effect=[found] if isinstance(found, tuple) else found):
                page = drives.page(app, session)
            self.assertEqual(texts(page.body())[-1], app.words("drives." + key))
            self.assertNotIn("drives", session.records)
            # A drive that answered no more and then went away still needs its data looked after.
            session.records["drives"] = {"status": "attention", "drives": [dict(LOST, status="attention")], "notChecked": 0}
            with patch.object(drives, "lines", return_value=[]):
                self.assertEqual(texts(page.body())[-1], app.words("drives.nextKeep"))

    def test_the_longest_steps_can_be_read_to_the_end_on_a_small_screen(self):
        rows = [("値", "測れません", "")] * 9
        for module, record, expected in CASES:
            if not expected:
                continue
            for language in ("ja", "en"):
                with self.subTest(module.KEY, record=record, language=language):
                    app, session = self.open(module, record)
                    app.words.language = language
                    with patch.object(module, "lines", return_value=rows):
                        app.open(pages.CheckPage(app, session, module))
                        app.draw()
                        for _ in range(4):
                            app.handle(("key", "pagedown", 0, 1))
                        seen = []
                        draw = ui.Label.draw

                        def drawn(label, ui_app, box, focused):
                            seen.append((label.text, box))
                            draw(label, ui_app, box, focused)
                        with patch.object(ui.Label, "draw", drawn):
                            app.draw()
                    places = dict(seen)
                    last = app.words(f"{module.KEY}.{expected[-1]}")
                    self.assertIn(last, places)
                    self.assertLessEqual(places[last][3], app.screen.height)
                    self.assertLessEqual(places[last][2], app.screen.width)


if __name__ == "__main__":
    unittest.main()
