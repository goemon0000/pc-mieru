import json
from pathlib import Path
import tempfile
import unittest

import modules
import pages
import screen
import session as sessions
import ui

memory = modules.load(("memory",))[0]
Unavailable = sessions.collector.Unavailable

STAMP = "2026/12/24-10:00:00(UTC) "


def output(mismatches=0, status="PASS - please verify no corrected errors", extra=""):
    lines = ["Log: Commandline - stressapptest", extra,
             "Stats: Completed: 20000.00M in 5.01s 3992.02MB/s, with %d hardware incidents, 0 errors" % mismatches,
             "Stats: Found %d hardware incidents" % mismatches, "", "Status: " + status]
    return "".join(STAMP + line + "\n" for line in lines)


class Fake(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.now, self.calls, self.dmesg = 0.0, [], ""
        self.answers = lambda args: output()
        self.write("proc/cmdline", "boot=live quiet")
        self.meminfo(8 * 1024, 7 * 1024)
        for at in range(4):
            (self.root / f"sys/devices/system/cpu/cpu{at}").mkdir(parents=True)

    def write(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def meminfo(self, total, available, extra=""):
        self.write("proc/meminfo", f"MemTotal: {total * 1024} kB\nMemAvailable: {available * 1024} kB\n{extra}")

    def command(self, args, accepted=lambda code: code == 0):
        if args == ["dmesg"]:
            return self.dmesg
        self.calls.append(args)
        self.now += 8
        return self.answers(args)

    def run_check(self, cancelled=lambda: False):
        self.session = sessions.Session(root=self.root, command=self.command, clock=lambda: self.now)
        words = ui.Words()
        words.add(memory.TEXT)
        return memory.run(self.session, words, lambda text, part=None: None, cancelled)

    def test_passed(self):
        record = self.run_check()
        self.assertEqual((record["status"], record["mismatches"], record["runs"]), ("passed", 0, 38))
        self.assertEqual((record["totalMb"], record["testedMb"]), (8192, 7168 - 128 - 409))
        self.assertEqual(record["testedPercent"], 80.9)
        self.assertGreaterEqual(record["seconds"], 300)
        args = self.calls[0]
        self.assertEqual(args, ["stressapptest", "-W", "-s", "5", "-M", "6631", "-m", "4"])
        self.assertIsNone(record["bootTestBadKb"])
        self.assertIsNone(record["eccCorrected"])
        json.dumps(record, allow_nan=False)

    def test_a_small_pc_is_checked_in_a_smaller_amount(self):
        self.meminfo(480, 300)
        record = self.run_check()
        self.assertEqual((record["status"], record["testedMb"]), ("passed", 148))

    def test_too_little_memory(self):
        self.meminfo(480, 200)
        record = self.run_check()
        self.assertEqual((record["status"], record["reason"], record["testedMb"]), ("unsupported", "lowMemory", None))
        self.assertEqual(self.calls, [])

    def test_no_meminfo(self):
        self.write("proc/meminfo", "broken\n")
        self.assertEqual(self.run_check()["reason"], "noMemoryInfo")

    def test_a_mismatch_fails_even_beside_an_error_of_the_program(self):
        for status in ("FAIL - test discovered HW problems", "FAIL - test encountered procedural errors"):
            self.calls.clear()
            self.answers = lambda args: output(3, status)
            record = self.run_check()
            self.assertEqual((record["status"], record["mismatches"], len(self.calls)), ("failed", 3, 1))

    def test_a_run_that_did_not_test_is_not_a_pass(self):
        for text in (output(status="FAIL - test encountered procedural errors"), "Process Error: SECRET\n", "",
                     output(extra="Log: User exiting early (3 seconds remaining)")):
            self.answers = lambda args: text
            record = self.run_check()
            self.assertEqual((record["status"], record["reason"], record["mismatches"]),
                             ("error", "commandFailed", None), text)
            self.assertNotIn("SECRET", json.dumps(record))

    def test_no_tool_and_a_killed_tool(self):
        for why, expected in (("gone", ("unsupported", "noTool")), ("error", ("error", "commandFailed"))):
            def answer(args):
                raise Unavailable(why)
            self.answers = answer
            record = self.run_check()
            self.assertEqual((record["status"], record["reason"]), expected)

    def test_a_timeout_takes_less_memory(self):
        def answer(args):
            if int(args[args.index("-M") + 1]) > 2000:
                raise Unavailable("timeout")
            return output()
        self.answers = answer
        record = self.run_check()
        self.assertEqual((record["status"], record["testedMb"], record["timedOutRuns"]), ("passed", 1657, 2))

        def never(args):
            raise Unavailable("timeout")
        self.answers = never
        record = self.run_check()
        self.assertEqual((record["status"], record["reason"], record["testedMb"]), ("error", "timeout", None))

    def test_stopped_between_runs(self):
        record = self.run_check(lambda: len(self.calls) == 2)
        self.assertEqual((record["status"], record["runs"], len(self.calls)), ("cancelled", 2, 2))

    def test_startup_test_found_nothing(self):
        self.write("proc/cmdline", "boot=live memtest=4 quiet")
        self.meminfo(8192, 7168, "EarlyMemtestBad:       0 kB\n")
        record = self.run_check()
        self.assertEqual((record["status"], record["bootTestPasses"], record["bootTestBadKb"],
                          record["bootTestBadRanges"]), ("passed", 4, 0, 0))

    def test_startup_test_found_bad_memory(self):
        self.meminfo(8192, 7168, "EarlyMemtestBad:       8 kB\n")
        self.dmesg = ("[    0.000000] early_memtest: # of tests: 17\n"
                      "[    0.1]   5555555555555555 bad mem addr 0x0000000012345000 - 0x0000000012346000 reserved\n"
                      "[    0.2]   aaaaaaaaaaaaaaaa bad mem addr 0x0000000022345000 - 0x0000000022346000 reserved\n")
        record = self.run_check()
        self.assertEqual((record["status"], record["bootTestPasses"], record["bootTestBadKb"],
                          record["bootTestBadRanges"]), ("failed", 17, 8, 2))
        self.assertNotIn("12345", json.dumps(record))
        self.assertEqual(self.run_check(lambda: True)["status"], "failed")

    def ecc(self, ce, ue):
        self.write("sys/devices/system/edac/mc/mc0/ce_count", f"{ce}\n")
        self.write("sys/devices/system/edac/mc/mc0/ue_count", f"{ue}\n")

    def test_ecc_counts_are_compared(self):
        for ce, ue, status in ((5, 1, "passed"), (7, 1, "attention"), (5, 2, "failed")):
            self.ecc(5, 1)

            def answer(args):
                self.ecc(ce, ue)
                return output()
            self.answers = answer
            record = self.run_check()
            self.assertEqual((record["status"], record["eccCorrected"], record["eccUncorrected"]),
                             (status, ce - 5, ue - 1))

    def test_screens(self):
        self.meminfo(8192, 7168, "EarlyMemtestBad:       8 kB\n")
        self.ecc(0, 0)
        full = self.run_check()
        self.meminfo(480, 100)
        short = self.run_check()
        for record in (full, short):
            for size in ((640, 480), (1366, 768)):
                for language in ("ja", "en"):
                    words = ui.Words(language)
                    words.add(pages.TEXT)
                    words.add(memory.TEXT)
                    app = ui.App(screen.MemoryScreen(*size), None, words)
                    session = sessions.Session()
                    session.record(memory, record)
                    app.open(pages.CheckPage(app, session, memory))
                    app.draw()
        words = ui.Words()
        words.add(memory.TEXT)
        shown = dict((name, value) for name, value, tone in memory.lines(full, words))
        self.assertEqual(shown["調べた範囲"], "メモリ 8.0 GB のうち 6.5 GB を 5 分調べました")


if __name__ == "__main__":
    unittest.main()
