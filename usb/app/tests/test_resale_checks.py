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
        camera.page(self.app, self.s).answer("seen")
        panel = ports.page(self.app, self.s)
        panel.snapshot = {"observed": {k: True for k in ports.TESTS}, "hardware": sorted(ports.RADIOS),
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
