import json
import os
import threading
import time
import unittest
from unittest.mock import patch

from modules import ports
from tests.test_app import make


class PortsTest(unittest.TestCase):
    def setUp(self):
        self.app, self.s, _ = make([ports])
        self.addCleanup(self.s.folder.cleanup)
        self.s.command = self.fail
        self.page = ports.page(self.app, self.s)

    def put(self, path, value):
        file = self.s.path("/sys/" + path)
        file.parent.mkdir(exist_ok=True, parents=True)
        file.write_text(value)
        return file

    def test_no_hardware(self):
        self.assertFalse(ports.present(self.s))
        self.page.worker.scan()
        self.assertEqual(ports.lines(self.page.worker.snapshot, self.app.words), [])
        self.assertEqual(self.page.worker.snapshot, {"usbPaths": None, "observed": {}, "hardware": []})

    def test_physical_paths(self):
        root = "bus/usb/devices/"
        boot = self.put(root + "1-2/speed", "480").parent
        self.s.boot_disk = "sdz"
        block = self.s.path("/sys/class/block")
        block.mkdir(parents=True)
        (block / "sdz").symlink_to(boot, target_is_directory=True)
        self.put(root + "1-2/serial", "Secret")
        self.page.worker.scan()
        self.assertEqual(self.page.worker.snapshot["usbPaths"], [{"speedMbps": 480, "boot": True}])
        self.put(root + "1-4/speed", "12")
        self.put(root + "1-4:1.0/speed", "12")
        self.page.worker.scan()
        self.s.path("/sys/" + root + "1-4").rename(self.s.root / "gone")
        self.page.worker.scan()
        self.put(root + "1-4/speed", "5000")
        self.page.worker.scan()
        self.assertEqual(len(self.page.worker.snapshot["usbPaths"]), 2)
        self.assertEqual(self.page.worker.snapshot["usbPaths"][1]["speedMbps"], 5000)
        self.page.finish()
        record = json.dumps(self.s.records)
        self.assertNotIn("Secret", record)
        self.assertNotIn("1-4", record)

    def test_unobserved_never_a_fault(self):
        status = self.put("class/drm/card0-HDMI-A-1/status", "disconnected")
        self.put("class/drm/card0-eDP-1/status", "connected")
        self.put("class/net/wlan0/wireless/foo", "Secret")
        self.put("class/rfkill/rfkill0/type", "bluetooth")
        self.put("class/net/enp0/device/foo", "Secret")
        self.put("class/net/enp0/type", "1")
        self.page.worker.scan()
        self.assertIsNone(self.page.worker.snapshot["observed"]["display"])
        rows = ports.lines(self.page.worker.snapshot, self.app.words)
        self.assertIn(self.app.words("ports.unknown"), str(rows))
        self.assertNotIn("warning", str(rows))
        self.assertNotIn("danger", str(rows))
        self.assertEqual(set(self.page.worker.snapshot["hardware"]), set(ports.RADIOS))
        self.page.finish()
        self.assertEqual(self.s.records["ports"]["status"], "cancelled")
        status.write_text("connected")
        self.page.worker.scan()
        status.unlink()
        self.page.worker.scan()
        self.assertTrue(self.page.worker.snapshot["observed"]["display"])
        self.assertIsNone(self.s.records["ports"]["observed"]["display"])

    def test_charger_and_card(self):
        self.put("class/power_supply/AC/type", "Mains")
        state = self.put("class/power_supply/AC/online", "0")
        self.put("class/mmc_host/mmc0/test", "")
        self.page.worker.scan()
        self.assertIsNone(self.page.worker.snapshot["observed"]["card"])
        state.write_text("1")
        self.put("bus/mmc/devices/mmc0:1234/type", "SD")
        self.page.worker.scan()
        for key in ("chargerOn", "chargerOff", "card"):
            self.assertTrue(self.page.worker.snapshot["observed"][key])

    def test_unplug_and_close_by_exception(self):
        self.put("class/input/event0/device/capabilities/sw", "5")
        self.s.path("/dev/input").mkdir(parents=True)
        self.s.path("/dev/input/event0").touch()
        events = ports.inputs.EVENT
        with patch.object(ports.inputs, "_bits", side_effect=[{0, 2}, set(), set()]), patch.object(
                ports.os, "read", side_effect=[BlockingIOError(), events.pack(0, 0, 5, 0, 1) +
                                             events.pack(0, 0, 5, 0, 0) + events.pack(0, 0, 5, 2, 1),
                                             BlockingIOError(), OSError()]):
            self.page.worker.scan()
            self.page.worker.scan()
            self.page.worker.scan()
        self.assertFalse(self.page.worker.handles)
        for key in ("lid", "phones"):
            self.assertTrue(self.page.worker.snapshot["observed"][key])
        with patch.object(ports, "connections", side_effect=OSError):
            self.app.open(self.page)
            self.app.step = lambda: 1 / 0
            with self.assertRaises(ZeroDivisionError):
                self.app.run()
        self.assertFalse(self.page.worker.thread.is_alive())

    def test_empty_and_boot_only_are_cancelled(self):
        self.page.finish()
        self.assertEqual(self.s.records["ports"]["status"], "cancelled")
        self.page.worker.snapshot = {"usbPaths": [{"boot": True, "speedMbps": 480}],
                                     "observed": {"display": None}, "hardware": list(ports.RADIOS)}
        self.page.finish()
        self.assertEqual(self.s.records["ports"]["status"], "cancelled")
        self.page.worker.snapshot["observed"]["display"] = True
        self.page.finish()
        self.assertEqual(self.s.records["ports"]["status"], "passed")

    def test_stalled_read_close_and_reopen(self):
        started, release = threading.Event(), threading.Event()
        files = []

        def hang(session, handles):
            fd = os.open(self.s.root, os.O_RDONLY)
            files.append(fd)
            handles["switch"] = fd, set()
            started.set()
            release.wait(7)
            return [("lid", True)]

        with patch.object(ports, "switches", hang):
            self.app.open(self.page)
            try:
                self.assertTrue(started.wait(2))
                thread = self.page.worker.thread
                self.assertTrue(thread.daemon)
                os.fstat(files[0])
                before = time.monotonic()
                self.app.back()
                self.assertLess(time.monotonic() - before, 2.2)
                self.assertTrue(thread.is_alive())
                again = ports.page(self.app, self.s)
                self.app.open(again)
                self.assertIn(self.app.words("ports.busy"), str(again.body()[0].text))
                self.assertIsNone(again.worker.thread)
                self.app.back()
            finally:
                release.set()
                self.page.worker.thread.join(2)
            self.assertFalse(thread.is_alive())
            with self.assertRaises(OSError):
                os.fstat(files[0])
