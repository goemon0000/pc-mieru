"""The CPU check against a fake /sys. Only short real calculations: never a lasting load."""
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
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
                    LATE_SAMPLES=3, CHARGE_WAIT=30, logical_cpus=lambda: [0, 1])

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
        self.assertEqual(cpu.after(record), ["cpu.nextSensor"])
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

    def supply(self, wh, online=1, **more):
        for name, text in {"AC/type": "Mains", "AC/online": online, "BAT0/type": "Battery", "BAT0/status": "Full",
                           "BAT0/energy_now": round(wh * 1_000_000), **more}.items():
            self.put("sys/class/power_supply/" + name, text)

    def drain(self, wh, **more):
        """One check of 100 s with the battery at wh(second) Wh."""
        self.change(LOAD_SECONDS=100)
        self.now, self.started = 0, []
        self.workers()
        self.each = lambda: self.supply(wh(self.now), **{k: v(self.now) for k, v in more.items()})
        self.each()
        return self.run_check()

    def power(self, record):
        return [row[1:] for row in cpu.lines(record, self.words) if row[0] == "電源の余力"]

    def test_a_battery_that_empties_while_plugged_in_is_attention(self):
        record = self.drain(lambda now: 30 - now * 0.003)
        self.assertEqual((record["status"], record["drainedOnAc"], record["batteryLossWh"]), ("attention", True, 0.3))
        self.assertEqual([tone for _, tone in self.power(record)], ["warning"])
        self.assertIn("0.30 Wh", self.power(record)[0][0])
        self.assertIn("0.30 Wh", pages.reason(cpu, record, self.words))

    def test_a_battery_that_keeps_its_charge_is_fine(self):
        for wh in (lambda now: 30, lambda now: 30 + now * 0.01, lambda now: 30 - now * 0.001):
            record = self.drain(wh)
            self.assertEqual((record["status"], record["drainedOnAc"]), ("passed", False))
            self.assertEqual(self.power(record), [(self.words("cpu.kept"), "dim")])

    def test_a_loss_that_is_not_steady_is_called_unclear(self):
        for wh in (lambda now: 30 - (now > 60),  # the PC corrected its estimate once, or reads in coarse steps
                   lambda now: 30 - now * 0.005 + 0.1 * (now > 60)):
            record = self.drain(wh)
            self.assertEqual((record["status"], record["drainedOnAc"]), ("passed", None))
            self.assertGreaterEqual(record["batteryLossWh"], 0.15)
            (text, tone), = self.power(record)
            self.assertIn("判定できません", text)
            self.assertEqual(tone, "dim")

    def test_the_limit_is_compared_before_rounding(self):
        def readings(*values):
            return [(40 * n, True, {"BAT0": (None, v)}) for n, v in enumerate(values)]
        self.assertEqual(cpu.battery_loss(readings(30_000_000, 29_930_000, 29_854_000)), (146_000, False))
        self.assertEqual(cpu.battery_loss(readings(30_000_000, 29_930_000, 29_850_001)), (149_999, False))
        self.assertEqual(cpu.battery_loss(readings(30_000_000, 29_930_000, 29_850_000)), (150_000, True))

    def test_a_battery_that_comes_or_goes_says_nothing(self):
        two = {"BAT1/type": lambda now: "Battery", "BAT1/energy_now": lambda now: 20_000_000}
        fall = lambda now: 30 - now * 0.003
        self.assertTrue(self.drain(fall, **two)["drainedOnAc"])
        gone = self.drain(lambda now: 30 - 0.01 * (now > 30), **two, **{"BAT1/present": lambda now: int(now < 60)})
        self.assertEqual((gone["status"], gone["drainedOnAc"], gone["batteryLossWh"]), ("passed", None, None))
        self.assertEqual(self.power(gone), [])

    def test_another_way_of_reading_says_nothing(self):
        more = {"BAT0/charge_now": lambda now: 2_000_000, "BAT0/voltage_min_design": lambda now: 11_000_000,
                "BAT0/energy_now": lambda now: 30_000_000 - 100_000 * (now > 30) if now < 60 else ""}
        record = self.drain(lambda now: 30, **more)
        self.assertEqual((record["status"], record["batteryLossWh"]), ("passed", None))

    def test_power_through_usb_c_and_plugged_in_just_before_the_load(self):
        fall = lambda now: 30 - now * 0.003
        usb = {"AC/type": lambda now: "USB", "BAT0/status": lambda now: "Discharging"}
        late = {"online": lambda now: int(now > 1)}  # the load starts at 2 s
        for more in (usb, late):
            record = self.drain(fall, **more)
            self.assertEqual((record["drainedOnAc"], record["onAc"]), (True, True))
        record = self.drain(fall, online=lambda now: int(now > 5))  # unplugged when the load started
        self.assertEqual((record["drainedOnAc"], record["onAc"]), (None, False))

    def test_a_slow_battery_never_delays_the_stop_for_heat(self):
        gate, answered = threading.Event(), []
        self.addCleanup(gate.set)
        supply, asked = sessions.Session.power_supply, []

        def slow(session):
            asked.append(threading.current_thread())
            answered.append(gate.wait(10))
            return supply(session)
        self.change(LOAD_SECONDS=100, CHARGE_WAIT=0.01)
        self.sensor(60)
        self.workers()
        self.each = lambda: self.loading() and self.now >= 15 and self.sensor(97)
        with patch.object(sessions.Session, "power_supply", slow):
            record = self.run_check()
            self.assertEqual(answered, [])  # the check ended without waiting for it
            self.assertEqual(len(asked), 1)
            self.assertIsNot(asked[0], threading.current_thread())
            gate.set()
        self.assertIsNone(record["onAc"])
        self.assertEqual((record["stoppedForHeat"], record["loadSeconds"]), (True, 13))

    def test_a_late_answer_leaves_a_gap_and_no_verdict(self):
        left = cpu.charge_left
        for seconds, expected in ((9, (True, True)), (12, (None, None))):
            def slow(session):
                if 40 < self.now < 50:
                    self.now += seconds
                return left(session)
            with patch.object(cpu, "charge_left", slow):
                record = self.drain(lambda now: 30 - now * 0.003)
            self.assertEqual((record["drainedOnAc"], record["onAc"]), expected, seconds)
            self.assertEqual(record["batteryLossWh"] is None, seconds == 12)

    def test_an_answer_that_never_came_leaves_no_verdict(self):
        gate = threading.Event()
        self.addCleanup(gate.set)
        self.supply(30)
        supply = cpu.Supply(sessions.Session(root=self.root, clock=lambda: self.now))
        for self.now in range(0, 100, 10):
            self.supply(30 - self.now * 0.003)
            supply.watch(self.now)
        self.assertEqual(supply.result(), (True, 270_000, True))
        self.change(CHARGE_WAIT=0.01)
        with patch.object(cpu, "charge_left", lambda session: gate.wait(10) and None):
            supply.watch(100)
            self.assertEqual(supply.result(), (None, None, None))
            gate.set()
            supply.thread.join()

    def test_an_answer_after_the_load_is_not_used(self):
        left, gate, threads = cpu.charge_left, threading.Event(), []
        self.addCleanup(gate.set)

        def slow(session):
            if self.now > 100:  # the last reading, still open when the load ends
                threads.append(threading.current_thread())
                gate.wait(10)
            return left(session)

        def wh(now):
            if threads and not self.loading():  # unplugged right after the load, and then the answer comes
                self.supply(29.7, online=0)
                gate.set()
                threads[0].join()
                return 29.7
            return 30 - now * 0.001
        self.change(CHARGE_WAIT=0.01)
        with patch.object(cpu, "charge_left", slow):
            record = self.drain(wh)
        self.assertEqual(len(threads), 1)
        self.assertFalse(threads[0].is_alive())
        self.assertEqual((record["status"], record["onAc"], record["drainedOnAc"], record["batteryLossWh"]),
                         ("passed", None, None, None))

    def test_the_battery_is_not_read_at_the_heat_limit(self):
        self.change(LOAD_SECONDS=100)
        self.sensor(60)
        self.workers()
        self.each = lambda: self.loading() and self.now >= 12 and self.sensor(97)  # when a reading is due
        with patch.object(cpu.Supply, "read", autospec=True) as read:
            self.assertTrue(self.run_check()["stoppedForHeat"])
        self.assertEqual([call.args[1] for call in read.call_args_list], [0])

    def test_no_word_about_the_adapter_when_it_was_not_seen(self):
        fall = lambda now: 30 - now * 0.01
        seen = self.drain(fall, online=lambda now: int(not 50 < now < 70))  # unplugged for a moment
        self.assertEqual((seen["status"], seen["drainedOnAc"], seen["batteryLossWh"]), ("passed", None, None))
        self.assertNotIn("電源の余力", str(cpu.lines(seen, self.words)))
        self.assertIsNone(self.drain(fall, online=lambda now: 0)["drainedOnAc"])
        self.put("sys/class/power_supply/BAT1/type", "Battery")  # a second battery that does not say
        self.assertIsNone(self.drain(fall)["drainedOnAc"])
        self.put("sys/class/power_supply/BAT1/scope", "Device")  # a mouse
        self.assertTrue(self.drain(fall)["drainedOnAc"])
        self.change(CHARGE_SECONDS=200)  # the load ended too early
        self.assertIsNone(self.drain(fall)["drainedOnAc"])

    def test_charge_is_turned_into_energy_with_the_design_voltage(self):
        self.put("sys/class/power_supply/BAT0/type", "Battery")
        self.put("sys/class/power_supply/BAT0/charge_now", 2_000_000)
        session = sessions.Session(root=self.root)
        self.assertIsNone(cpu.charge_left(session))
        self.put("sys/class/power_supply/BAT0/voltage_min_design", 11_000_000)
        self.assertEqual(cpu.charge_left(session), {"BAT0": (11_000_000, 22_000_000)})

    def test_a_result_of_an_earlier_version_still_shows(self):
        record = self.drain(lambda now: 30 - now * 0.003)
        self.assertEqual(len(self.power(record)), 1)
        del record["drainedOnAc"], record["batteryLossWh"]
        self.assertEqual(self.power(record), [])
        self.assertTrue(cpu.lines(record, self.words))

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
            self.assertEqual(cpu.after(record), ["cpu.nextStopped"])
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
