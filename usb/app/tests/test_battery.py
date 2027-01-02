import json
import unittest
from unittest.mock import patch

from modules import battery, listing
from tests.test_app import make
from tests import test_listing


class BatteryTest(unittest.TestCase):
    def setUp(self):
        self.app, self.s, _ = make([battery])
        self.addCleanup(self.s.folder.cleanup)

    def cell(self, name="BAT0", **values):
        path = self.s.path("/sys/class/power_supply/" + name)
        path.mkdir(parents=True)
        for key, value in dict({"type": "Battery"}, **values).items():
            (path / key).write_text(str(value))
        return path

    def check(self, stop=lambda: False):
        return battery.run(self.s, self.app.words, lambda *_: None, stop)

    def test_no_battery(self):
        self.cell(scope="Device")
        self.cell("BAT1", present=0)
        self.assertEqual(self.check()["reason"], "noBattery")
        self.assertEqual(self.check()["status"], "unsupported")

    def test_voltage_conversion_and_missing_fields(self):
        base = self.cell(charge_full_design=4_000_000, charge_full=3_600_000, voltage_min_design=12_000_000,
                         status="Secret", energy_full="?", power_now="?", serial_number="Secret")
        result = self.check()
        cell = result["batteries"][0]
        self.assertEqual(cell["fullPercentOfDesign"], 90)
        self.assertAlmostEqual(cell["designWh"], 48)
        self.assertAlmostEqual(cell["fullWh"], 43.2)
        self.assertIsNone(cell["state"])
        self.assertIsNone(cell["powerWatts"])
        self.assertNotIn("Secret", json.dumps(result))
        (base / "charge_full_design").unlink()
        self.assertIsNone(self.check()["batteries"][0]["fullPercentOfDesign"])
        self.assertEqual(battery.after(self.check()), ["battery.nextReport"])
        self.assertEqual(self.check()["status"], "unsupported")

    def test_threshold(self):
        path = self.cell(energy_full_design=50_000_000, energy_full=40_000_000, status="Discharging",
                         current_now=-1_500_000, voltage_now=12_000_000, cycle_count=56, serial_number="Secret")
        result = self.check()
        self.assertEqual(result["status"], "passed")
        self.assertEqual(result["batteries"][0]["powerWatts"], 18)
        self.assertEqual(result["batteries"][0]["cycles"], 56)
        self.assertNotIn("Secret", json.dumps(result))
        (path / "energy_full").write_text("39999000")
        self.assertEqual(self.check()["status"], "attention")

    def test_units_and_two_batteries(self):
        self.cell(energy_full_design=4_500_000, energy_full=3_375_000)
        self.cell("BAT1", charge_full_design=5000, charge_full=5200)
        result = self.check()
        self.assertEqual(result["status"], "attention")
        self.assertEqual([b["fullPercentOfDesign"] for b in result["batteries"]], [75, 104])
        rows = battery.lines(result, self.app.words)
        self.assertIn("104%", str(rows))
        self.assertIn(self.app.words("battery.units"), str(rows))
        self.assertNotIn("Wh", str(rows))
        self.assertIsNone(result["batteries"][1]["cycles"])
        self.assertIsNone(result["batteries"][1]["powerWatts"])

    def test_unplug_and_cancel(self):
        path = self.cell()
        with patch.object(battery, "read_cell", side_effect=lambda *_: path.rename(path.parent.parent / "removed")):
            self.assertEqual(self.check()["reason"], "noBattery")
        self.assertEqual(self.check(lambda: True)["status"], "cancelled")
        with patch.object(self.s, "read", side_effect=OSError):
            self.cell("BAT1")
            with self.assertRaises(OSError):
                self.check()

    def test_suspicious_capacity_never_printed(self):
        v = test_listing.v
        raw = v({"present": v(True), "designMwh": v(4500), "fullMwh": v(4725), "cycleCount": v(100)})
        session = test_listing.make(test_listing.condition(battery=raw))
        self.cell(energy_full_design=4_500_000, energy_full=4_725_000)
        for records in ({}, {"battery": self.check()}):
            session.records = records
            for language in ("ja", "en"):
                facts = listing.Facts(session, language)
                for text in (facts.text()[0], str(facts.specs + facts.observations)):
                    self.assertIn("105%", text)
                    self.assertNotIn(" Wh", text)
