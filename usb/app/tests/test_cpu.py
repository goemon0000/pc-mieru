"""The CPU check against a fake /sys. Only short real calculations: never a lasting load."""
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import patch

import modules
import pages
import screen
import session as sessions
import ui

cpu = modules.load(("cpu",))[0]


class Fake:
    """A worker that only reports."""

    def __init__(self, output=b"done 5 0\n", code=0, hang=False):
        self.output, self.code, self.hang, self.returncode = output, code, hang, None
        self.stdin, self.killed = io.BytesIO(), False

    def poll(self):
        return self.returncode

    def kill(self):
        self.killed, self.hang, self.code = True, False, -9

    def communicate(self, timeout=None):
        if self.hang:
            raise subprocess.TimeoutExpired("worker", timeout)
        self.returncode = self.code
        return self.output, None


class Check(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)
        self.now, self.started, self.each = 0.0, [], lambda: None
        self.words = ui.Words()
        self.words.add(cpu.TEXT)
        self.change(IDLE_SECONDS=2, LOAD_SECONDS=8, COOL_SECONDS=2, SKIP_SAMPLES=1, EARLY_SAMPLES=2,
                    LATE_SAMPLES=3, logical_cpus=lambda: [0, 1])

    def change(self, **values):
        for name, value in values.items():
            patcher = patch.object(cpu, name, value)
            patcher.start()
            self.addCleanup(patcher.stop)

    def put(self, path, text):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(str(text), encoding="utf-8")

    def sleep(self, seconds):
        self.now += seconds
        self.each()

    def workers(self, *fakes):
        fakes = list(fakes)

        def spawn(number, expected, seconds):
            self.started.append(fakes.pop(0) if fakes else Fake())
            return self.started[-1]
        self.change(spawn=spawn)

    def run_check(self, cancelled=lambda: False, progress=lambda *a: None):
        session = sessions.Session(root=self.root, sleep=self.sleep, clock=lambda: self.now)
        record = cpu.run(session, self.words, progress, cancelled)
        json.dumps(record, allow_nan=False)
        return record

    def loading(self):
        return bool(self.started) and self.started[0].returncode is None

    def sensor(self, celsius, name="coretemp", critical=None):
        self.put("sys/class/hwmon/hwmon0/name", name)
        self.put("sys/class/hwmon/hwmon0/temp1_input", celsius * 1000)
        if critical:
            self.put("sys/class/hwmon/hwmon0/temp1_crit", critical * 1000)

    def clock(self, mhz):
        self.put("sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq", mhz * 1000)

    def test_passed_without_any_sensor(self):
        self.workers()
        record = self.run_check()
        self.assertEqual(record["status"], "passed")
        self.assertEqual((record["rounds"], record["workers"], record["seconds"]), (10, 2, 12))
        self.assertEqual((record["maxCelsius"], record["temperatureReason"]), (None, "noSensor"))
        for key in ("earlyMhz", "slowdownPercent", "coreThrottleEvents", "maxFanRpm", "onAc", "criticalCelsius"):
            self.assertIsNone(record[key], key)

    def test_values_are_recorded_and_nothing_identifying(self):
        self.sensor(45)
        self.put("sys/class/hwmon/hwmon0/temp1_label", "SECRET")
        self.put("sys/class/hwmon/hwmon1/name", "nct0000")
        self.put("sys/class/hwmon/hwmon1/fan1_input", 1500)
        self.put("sys/class/hwmon/hwmon1/temp1_input", 150000)  # not a CPU sensor
        self.put("sys/class/power_supply/AC/type", "Mains")
        self.put("sys/class/power_supply/AC/online", 1)
        self.put("sys/class/power_supply/AC/serial_number", "SECRET")
        self.clock(3000)
        self.workers()
        record = self.run_check()
        self.assertEqual(record["status"], "passed")
        self.assertEqual((record["idleCelsius"], record["maxCelsius"], record["endCelsius"]), (45, 45, 45))
        self.assertEqual((record["maxFanRpm"], record["onAc"], record["criticalCelsius"]), (1500, True, 100))
        self.assertEqual((record["earlyMhz"], record["lateMhz"], record["slowdownPercent"]), (3000, 3000, 0))
        self.assertEqual({s["phase"] for s in record["samples"]}, {"idle", "load", "cool"})
        self.assertNotIn("SECRET", json.dumps(record))

    def test_the_temperature_limit_stops_the_load(self):
        for critical, below, at in ((None, 96, 97), (90, 86, 87), (0, 96, 97)):
            with self.subTest(critical=critical):
                shutil.rmtree(self.root / "sys", ignore_errors=True)
                self.sensor(below, critical=critical)
                if critical == 0:
                    self.put("sys/class/hwmon/hwmon0/temp1_crit", 0)
                self.now, self.started = 0, []
                self.workers()
                self.assertEqual(self.run_check()["status"], "passed")
                self.now, self.started = 0, []
                self.each = lambda: self.loading() and self.sensor(at)
                record = self.run_check()
                self.each = lambda: None
                self.assertEqual((record["status"], record["stoppedForHeat"]), ("attention", True))
                self.assertLess(record["loadSeconds"], 8)
                self.assertTrue(all(p.returncode is not None for p in self.started))
                self.assertIn("上限に近づいた", str(cpu.lines(record, self.words)))

    def test_already_too_hot_calculates_nothing(self):
        self.sensor(99)
        self.workers()
        record = self.run_check()
        self.assertEqual((record["status"], record["rounds"], self.started), ("attention", 0, []))
        self.assertIn("計算していません", str(cpu.lines(record, self.words)))

    def test_thermal_zone_of_the_cpu_only(self):
        self.put("sys/class/thermal/thermal_zone0/type", "acpitz")
        self.put("sys/class/thermal/thermal_zone0/temp", 99000)
        self.workers()
        self.assertIsNone(self.run_check()["maxCelsius"])
        self.put("sys/class/thermal/thermal_zone1/type", "x86_pkg_temp")
        self.put("sys/class/thermal/thermal_zone1/temp", 80000)
        self.put("sys/class/thermal/thermal_zone1/trip_point_0_type", "critical")
        self.put("sys/class/thermal/thermal_zone1/trip_point_0_temp", 82000)
        self.started = []
        record = self.run_check()
        self.assertEqual((record["temperatureSource"], record["maxCelsius"], record["stoppedForHeat"]),
                         ("thermalZone", 80, True))

    def test_tdie_wins_over_tctl(self):
        self.sensor(99, "k10temp")
        self.put("sys/class/hwmon/hwmon0/temp1_label", "Tctl")
        self.put("sys/class/hwmon/hwmon0/temp2_input", 72000)
        self.put("sys/class/hwmon/hwmon0/temp2_label", "Tdie")
        self.workers()
        record = self.run_check()
        self.assertEqual((record["status"], record["maxCelsius"]), ("passed", 72))

    def test_broken_sensor_files(self):
        self.put("sys/class/hwmon/hwmon0/name", "coretemp")
        self.put("sys/class/hwmon/hwmon0/temp1_input", "garbage")
        self.put("sys/class/hwmon/hwmon0/temp2_input", 999999999)
        self.clock(0)
        self.put("proc/meminfo", "MemAvailable: nonsense kB\n")
        self.workers()
        record = self.run_check()
        self.assertEqual((record["status"], record["maxCelsius"], record["earlyMhz"]), ("passed", None, None))

    def test_a_large_slowdown_and_throttling_are_attention_not_failure(self):
        for late, expected in ((2200, "passed"), (2100, "attention")):
            self.now, self.started = 0, []
            self.clock(3000)
            self.workers()
            self.each = lambda: self.loading() and self.now >= 6 and self.clock(late)
            record = self.run_check()
            self.assertEqual(record["status"], expected, late)
        self.assertIn("ノートパソコンではよくある", str(cpu.lines(record, self.words)))
        count = "sys/devices/system/cpu/cpu0/thermal_throttle/core_throttle_count"
        self.put(count, 7)
        self.now, self.started = 0, []
        self.each = lambda: self.loading() and self.put(count, 9)
        record = self.run_check()
        self.assertEqual((record["status"], record["coreThrottleEvents"], record["packageThrottleEvents"]),
                         ("attention", 2, None))

    def test_fewer_workers_when_memory_is_short(self):
        self.put("proc/meminfo", f"MemTotal: 500000 kB\nMemAvailable: {cpu.WORKER_KB + 5} kB\n")
        self.workers()
        record = self.run_check()
        self.assertEqual((record["workers"], record["threads"]), (1, 2))

    def test_wrong_answers_and_crashes_fail_with_the_cpu(self):
        self.workers(Fake(), Fake(b"wrong\nwrong\ndone 9 2\n"))
        record = self.run_check()
        self.assertEqual((record["status"], record["computeErrors"], record["errorsByCpu"]),
                         ("failed", 2, [{"cpu": 1, "count": 2}]))
        self.assertIn("CPU 1: 2 回", str(cpu.lines(record, self.words)))
        # A worker that died keeps the wrong answers it had already reported.
        self.started = []
        self.workers(Fake(b"wrong\n", -11), Fake())
        record = self.run_check()
        self.assertEqual((record["status"], record["computeErrors"], record["crashes"]),
                         ("failed", 1, [{"cpu": 0, "signal": 11}]))

    def test_a_worker_stopped_from_outside_is_not_a_cpu_fault(self):
        for fake in (Fake(b"", -9), Fake(b"", 1), Fake(b"", 0), Fake(hang=True)):
            self.started = []
            self.change(STOP_SECONDS=0)
            self.workers(fake)
            record = self.run_check()
            self.assertEqual((record["status"], record["reason"]), ("error", "workerStopped"), fake.code)
        self.assertTrue(fake.killed)

    def test_cancel_at_any_time_leaves_no_worker(self):
        for when in (0, 4, 11):
            with self.subTest(when=when):
                self.now, self.started = 0, []
                self.workers()
                record = self.run_check(cancelled=lambda: self.now >= when)
                self.assertEqual(record["status"], "cancelled")
                self.assertLessEqual(self.now, when + 1)
                self.assertTrue(all(p.returncode is not None for p in self.started))
                self.assertEqual(len(self.started), 2 if when else 0)

    def test_an_exception_leaves_no_worker(self):
        self.workers()

        def progress(text, part):
            if self.started:
                raise RuntimeError()
        with self.assertRaises(RuntimeError):
            self.run_check(progress=progress)
        self.assertEqual([p.returncode for p in self.started], [0, 0])
        # A worker that cannot be started still ends the ones before it.
        self.started, first = [], Fake()
        self.change(spawn=lambda number, *a: first if number == 0 else (_ for _ in ()).throw(OSError()))
        with self.assertRaises(OSError):
            self.run_check()
        self.assertEqual(first.returncode, 0)

    def test_the_screen(self):
        self.sensor(99)
        self.put("sys/class/power_supply/AC/type", "Mains")
        self.put("sys/class/power_supply/AC/online", 0)
        self.workers()
        hot = self.run_check()
        self.sensor(60)
        self.clock(3000)
        self.put("sys/class/hwmon/hwmon0/fan1_input", 2000)
        self.workers(Fake(b"done 3 1\n"), Fake(b"", -11))
        self.each = lambda: self.loading() and self.now >= 6 and self.clock(1000)
        bad = self.run_check()
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                for record in (hot, bad):
                    words = ui.Words(language)
                    words.add(pages.TEXT)
                    words.add(cpu.TEXT)
                    app = ui.App(screen.MemoryScreen(*size), None, words)
                    session = sessions.Session()
                    session.record(cpu, record)
                    app.open(pages.CheckPage(app, session, cpu))
                    app.draw()
                    self.assertTrue(app.hits)


class RealWorker(unittest.TestCase):
    """One or a few rounds in a real process."""

    def report(self, expected):
        process = cpu.spawn(cpu.logical_cpus()[0], expected, 0)
        self.addCleanup(process.kill)
        return cpu.stop([(0, process)])[0]

    def test_the_same_answer_and_another(self):
        self.assertEqual(cpu.work(), cpu.work())
        right = self.report(cpu.work())
        self.assertEqual((right["wrong"], right["broken"], right["signal"]), (0, False, None))
        self.assertGreaterEqual(right["rounds"], 1)
        wrong = self.report("0" * 64)
        self.assertEqual(wrong["wrong"], wrong["rounds"])
        self.assertGreaterEqual(wrong["wrong"], 1)

    def test_a_worker_ends_when_its_pipe_closes(self):
        process = cpu.spawn(cpu.logical_cpus()[0], cpu.work(), 30)
        self.addCleanup(process.kill)
        start = time.monotonic()
        result = cpu.stop([(0, process)])[0]
        self.assertLess(time.monotonic() - start, cpu.STOP_SECONDS)
        self.assertEqual((process.returncode, result["broken"]), (0, False))

    @unittest.skipUnless(hasattr(os, "sched_setaffinity"), "Linux")
    def test_a_worker_is_nice_and_on_its_cpu(self):
        number = cpu.logical_cpus()[-1]
        process = cpu.spawn(number, cpu.work(), 30)
        self.addCleanup(process.kill)
        deadline = time.monotonic() + 3
        while os.sched_getaffinity(process.pid) != {number} and time.monotonic() < deadline:
            time.sleep(0.02)
        self.assertEqual(os.sched_getaffinity(process.pid), {number})
        self.assertGreater(os.getpriority(os.PRIO_PROCESS, process.pid), os.getpriority(os.PRIO_PROCESS, 0))
        self.assertTrue(cpu.stop([(number, process)])[0]["pinned"])


if __name__ == "__main__":
    unittest.main()
