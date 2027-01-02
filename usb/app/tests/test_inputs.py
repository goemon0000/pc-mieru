from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import inputs
import screen
import ui


class Devices(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.source = inputs.Inputs((1024, 768), self.root, sysfs=self.root / "sys")
        self.addCleanup(self.source.close)

    def scan(self, axes, keys, props=(), rel=()):
        (self.root / "event1").touch()
        bits = {0x23: set(axes), 0x21: set(keys), 0x09: set(props), 0x22: set(rel)}
        with patch.object(inputs, "_bits", lambda fd, request, size: bits[request]), \
                patch.object(inputs, "_absolute", lambda fd, axis: axes[axis]):
            self.source.scan()
        if self.source.devices:
            self.fd = next(iter(self.source.devices))
            return self.source.devices[self.fd][1]

    def test_stick_is_not_a_tablet(self):
        pad = self.scan({0: (13, -100, 100), 1: (50, 10, 90), 2: (0, 0, 255)}, [0x130])
        self.assertEqual(pad.kind, "gamepad")
        self.assertEqual(pad.values, {"x": .13, "y": 0, "z": 0})
        for code, value, name, normal in ((0, -100, "x", -1), (1, 70, "y", .5), (2, 255, "z", 1)):
            events = self.source.take(self.fd, 3, code, value)
            self.assertEqual(events, [("axis", name, normal)])
            self.assertIs(events[0].device, pad)
        self.assertEqual(self.source.take(self.fd, 0, 0, 0), [])

    def test_axis_info_and_steam_trigger_ranges(self):
        def ioctl(fd, request, buffer):
            self.assertEqual(request, 0x80184554)  # EVIOCGABS(ABS_HAT2X)
            buffer[0], buffer[1], buffer[2] = 1000, 0, 4000
        with patch.object(inputs.fcntl, "ioctl", ioctl):
            axis = inputs._absolute(0, 20)
        device = inputs.Gamepad([], {20: axis, 21: (-1, -1, 1), 0: (0, -32768, 32767), 1: (0, 0, 0)})
        self.assertEqual(device.values, {"hat2X": .25, "hat2Y": -1, "x": 0, "y": None})
        self.assertEqual(device.triggers, {"hat2X"})

    def test_sensor_is_ignored(self):
        self.assertIsNone(self.scan({0: (), 1: ()}, [], [6]))
        self.assertFalse(self.source.devices)

    def test_pointer_kinds_and_keyboard_interface(self):
        for keys, props, expected in (([], [], "tablet"), ([0x140], [], "tablet"), ([], [1], "screen"),
                                      ([0x145], [], "pad"), ([], [0], "pad"), ([0x12f], [], "gamepad")):
            self.assertEqual(inputs.classify({0, 1}, set(), set(keys), set(props)), expected)
        self.assertEqual(inputs.classify(set(), {0, 1}, set(), set()), "mouse")
        both = {29, 30, 57, 0x130}
        self.assertEqual(inputs.classify(set(), set(), both, set()), "keyboard")
        self.assertEqual(inputs.classify(set(), {0, 1}, both, set()), "mouse")
        self.assertEqual(inputs.classify({0, 1}, set(), both, {0}), "pad")
        keyboard = self.scan({}, [30, 0x110], rel=[8])
        self.assertEqual(inputs.connected(self.source, inputs.POINTERS), [])
        self.assertIs(self.source.take(self.fd, 1, 30, 1)[0].device, keyboard)

    def test_kinds_are_known_without_opening_a_device(self):
        folder = self.root / "class"
        self.assertEqual(inputs.listed(folder), set())
        for number, (absolute, relative, keys, props, expected) in enumerate((
                ("0", "0", "1000000000007 ff9f207ac14057ff febeffdfffefffff fffffffffffffffe", "0", {"keyboard"}),
                ("2e0800000000003", "0", "e520 10000 0 0 0 0", "5", {"keyboard", "pad"}),
                ("3003f", "0", "7cdb000000000000 0 0 0 0", "0", {"keyboard", "pad", "gamepad"}))):
            device = folder / f"event{number}" / "device"
            (device / "capabilities").mkdir(parents=True)
            for name, text in (("abs", absolute), ("rel", relative), ("key", keys)):
                (device / "capabilities" / name).write_text(text + "\n")
            (device / "properties").write_text(props + "\n")
            self.assertEqual(inputs.listed(folder), expected)
        (device / "properties").unlink()
        self.assertRaises(OSError, inputs.listed, folder)

    def test_only_a_pad_without_a_right_button_is_one_big_button(self):
        axes = {0: (0, 1264, 5678), 1: (0, 1122, 4732), 0x2F: (1, 0, 1)}
        for keys, props, clickpad in (([0x145, 0x110], [0, 2], True), ([0x145, 0x110, 0x111], [0, 2], False),
                                      ([0x145, 0x110], [0], False)):
            self.source.close()
            pad = self.scan(axes, keys, props)
            self.assertEqual((pad.kind, pad.clickpad, pad.slot, pad.mt), ("pad", clickpad, 1, True))

    def test_public_info_only(self):
        (self.root / "id").mkdir()
        for bus, connection, name, uniq, expected in (
                ("0003", "usb", "A\tあ" + "B" * 55, "", "A" + "B" * 39),
                ("0011", "ps2", "TouchPad", "", "TouchPad"),
                ("0018", "i2c", "TouchPad" * 6 + "Private", "PRIVATE", None),
                ("001c", "spi", "Pad 00:11:22:33:44:55", "", None),
                ("0005", "bluetooth", "Owner", "", None),
                ("9999", "other", "Pad", "", "Pad")):
            (self.root / "id/bustype").write_text(bus)
            (self.root / "name").write_text(name)
            (self.root / "uniq").write_text(uniq)
            device = inputs.Pointer("pad")
            device.identify(self.root)
            self.assertEqual(device.info(), {"name": expected, "kind": "pad", "connection": connection})

    def test_all_mouse_controls_keep_source(self):
        mouse = self.scan({}, [0x110], rel=[0, 1, 6, 8])
        for code in range(0x110, 0x115):
            self.source.take(self.fd, 1, code, 1)
        for code in (0, 6, 8):
            self.source.take(self.fd, 2, code, 2)
        events = self.source.take(self.fd, 0, 0, 0)
        self.assertEqual(events, [("move", 2, 0), ("scroll", -2), ("hscroll", 2), ("press",),
                                  ("right", 1), ("middle", 1), ("side", 1), ("extra", 1)])
        self.assertTrue(all(e.device is mouse for e in events))

    def test_unplug_releases_held_button(self):
        device = self.scan({}, [0x130, 0x131])
        self.source.take(self.fd, 1, 0x131, 1)
        with patch.object(inputs.os, "read", side_effect=OSError):
            events = self.source.read(0)
        self.assertEqual(events, [("button", "east", 0)])
        self.assertIs(events[0].device, device)
        self.assertFalse(self.source.devices)
        self.assertFalse(self.source.down)

    def test_dropped_gamepad_report_releases_button_and_resyncs_hat(self):
        self.scan({17: (0, -1, 1)}, [0x130])
        self.source.take(self.fd, 1, 0x130, 1)
        self.source.take(self.fd, 3, 17, 1)
        self.source.take(self.fd, 0, 3, 0)
        self.assertEqual(self.source.take(self.fd, 3, 17, -1), [])
        with patch.object(inputs, "_absolute", return_value=(0, -1, 1)):
            self.assertEqual(self.source.take(self.fd, 0, 0, 0), [("button", "south", 0), ("axis", "hat0Y", 0)])

    def test_only_dpad_and_face_buttons_navigate_after_raw(self):
        device = self.scan({0: (0, -100, 100), 16: (0, -1, 1), 17: (0, -1, 1)}, [0x130, 0x131, 0x220])
        app = ui.App(screen.MemoryScreen(), self.source, ui.Words())
        app.open(ui.Page(app))
        keys = []

        def raw(event):
            if event[0] == "key":
                self.assertIs(event.device, device)
                keys.append(event[1])
            return event == ("button", "east", 1) or event[0] == "key"
        app.page.raw = raw
        for event in ((1, 0x130, 1), (1, 0x131, 1), (1, 0x220, 1), (3, 0, 100), (3, 16, -1), (3, 17, 1)):
            app.handle(self.source.take(self.fd, *event)[0])
        self.assertEqual(keys, ["enter", "up", "left", "down"])
        self.assertEqual(inputs.navigation(inputs.Event(device, "button", "east", 1)), "esc")
        analog = inputs.Gamepad([], {16: (0, -32767, 32767)})
        self.assertIsNone(inputs.navigation(analog.axis(16, 32767)))
