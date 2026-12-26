"""The sale and the analysis use the same five records as the screen."""
import json
import unittest
from unittest.mock import patch

from modules import analysis, battery, camera, listing, looks, ports, sound
from tests import test_listing as examples
from tests.test_app import make


class SaleTests(unittest.TestCase):
    def setUp(self):
        self.app, self.s, _ = make([looks, camera, sound, ports, battery])
        self.addCleanup(self.s.folder.cleanup)
        self.s.condition = examples.condition()
        self.s.command = lambda *a, **kw: ""
        self.s.path("/sys/class/sound/card0").mkdir(parents=True)
        self.s.path("/sys/class/video4linux/video2").mkdir(parents=True)
        self.assertTrue(camera.present(self.s))
        self.assertTrue(sound.present(self.s))

    def complete(self):
        surface = looks.page(self.app, self.s)
        for _ in looks.PARTS[:-1]:
            surface.answer(looks.MARKS[3])
        surface.answer("yes")
        surface.save()
        speaker = sound.page(self.app, self.s)
        speaker.answer(sound.ITEMS[0])
        speaker.finish()
        lens = camera.page(self.app, self.s)
        lens.worker.show(object())
        lens.answer("seen")
        panel = ports.page(self.app, self.s)
        panel.worker.snapshot = {
            "observed": {k: True for k in ports.TESTS}, "hardware": sorted(ports.RADIOS),
            "usbPaths": [{"speedMbps": 480, "boot": True}, {"speedMbps": 5000, "boot": False}]}
        panel.finish()
        path = self.s.path("/sys/class/power_supply/BAT0")
        path.mkdir(parents=True)
        for attr, value in (("type", "Battery"), ("energy_full_design", "4500000"), ("energy_full", "3375000"),
                            ("serial_number", "Secret")):
            (path / attr).write_text(value)
        self.s.record(battery, battery.run(self.s, self.app.words, lambda *_: None, lambda: False))

    def test_analysis_includes_all_five_without_device_data(self):
        self.complete()
        self.s.condition = None
        report = analysis.collect(self.s)
        self.assertEqual(set(report["checkup"]["checks"]), {"looks", "sound", "camera", "ports", "battery"})
        self.assertNotIn("Secret", json.dumps(report))

    def test_omits_untested_devices(self):
        self.s.records = {"camera": {"status": "unsupported", "reason": "noCamera"},
                          "looks": {"status": "passed", "answers": {k: "skip" for k in looks.PARTS}},
                          "sound": {"status": "cancelled"},
                          "ports": {"status": "passed", "observed": {"card": None}, "hardware": [], "usbPaths": []}}
        for language in ("ja", "en"):
            facts = listing.Facts(self.s, language)
            self.assertFalse(facts.observations)
            self.assertIn(facts.s("cosmetic"), facts.text()[0])

    def test_both_outputs_fit(self):
        self.complete()
        for language in ("ja", "en"):
            session = examples.many()
            session.records.update(self.s.records)
            facts = listing.Facts(session, language)
            self.assertEqual(len(facts.observations), 5)
            words = self.app.words
            words.language = language
            text = facts.text()[0]
            self.assertNotIn(" Wh", text)
            self.assertNotIn(words("sound.skip"), text)
            self.assertIn("75%", text)
            self.assertIn(words("looks." + looks.MARKS[3]), text)
            self.assertNotIn("Secret", text)
            drawn = []
            render = listing.render

            def capture(*args):
                image, used = render(*args)
                drawn.append(used)
                return image, used
            with patch.object(listing, "render", capture):
                image = listing.card(facts)
            self.assertEqual(image.size, (1080, 1080))
            self.assertLessEqual(drawn[-1], 1080)

    def test_usb_summary_for_buyer(self):
        self.complete()
        record = self.s.records["ports"]
        record["usbPaths"] += [{"boot": False, "speedMbps": 12}] * 2
        for lang in ("ja", "en"):
            facts = listing.Facts(self.s, lang)
            detail = dict(facts.observations)[ports.TEXT["ports.title"][lang == "en"]]
            self.assertIn("USB 3" if lang == "ja" else "USB seen at 3 places", detail)
            for word in ("480", "5000", "Mb/s", "boot", "起動"):
                self.assertNotIn(word, detail)
                self.assertNotIn(word, facts.text()[0])
        record["usbPaths"] = record["usbPaths"][:1]
        record["observed"] = {"display": None}
        self.assertNotIn(ports.TEXT["ports.title"][0], dict(listing.Facts(self.s, "ja").observations))

    def test_partial_cosmetic_answers(self):
        self.complete()
        answers = self.s.records["looks"]["answers"]
        answers[looks.PARTS[0]] = "skip"
        for i, lang in enumerate(("ja", "en")):
            facts = listing.Facts(self.s, lang)
            detail = dict(facts.observations)[looks.TEXT["looks.title"][i]]
            for text in (detail, facts.text()[0]):
                self.assertNotIn(looks.TEXT["looks.skip"][i], text)
                self.assertNotIn(looks.TEXT["looks." + looks.PARTS[0]][i], text)
                self.assertIn(looks.TEXT["looks." + looks.PARTS[1]][i], text)

    def test_warning_has_each_design_and_full_charge(self):
        self.complete()
        batteries = self.s.records["battery"]["batteries"]
        cell = batteries[0]
        cell.update(designWh=60, fullWh=45)
        batteries.append(dict(cell, designWh=40, fullWh=34, fullPercentOfDesign=85))
        for lang in ("ja", "en"):
            facts = listing.Facts(self.s, lang)
            for i, ratio, design, full in ((1, 75, 60, 45), (2, 85, 40, 34)):
                name = facts.s("cell", n=i)
                detail = facts.s("batteryValue", design=f"{design:.1f} Wh", full=f"{full:.1f} Wh", ratio=f"{ratio}%")
                self.assertEqual(dict(facts.observations)[name], detail)
                self.assertIn(facts.pair(name, detail), facts.text()[0])
                self.assertEqual(any(name in w for w in facts.warnings), i == 1)

    def test_readable_card_keeps_warnings(self):
        facts = listing.Facts(examples.many(), "en")
        facts.checks *= 4
        calls = []
        render = listing.render

        def inspect(*args):
            draw.reset_mock()
            image, used = render(*args)
            calls.append((args[1], used))
            return image, used

        with patch.object(listing, "render", inspect), patch.object(
                listing.ImageDraw.ImageDraw, "text", autospec=True) as draw:
            listing.card(facts)
        self.assertGreaterEqual(min(scale for scale, _ in calls), 0.6)
        self.assertLessEqual(calls[-1][1], listing.SIDE)
        printed = [call.args[2] for call in draw.call_args_list]
        self.assertIn(facts.s("cardOmitted"), printed)
        compact = "".join("".join(printed).split())
        for warning in facts.warnings:
            self.assertIn("".join(warning.split()), compact)
