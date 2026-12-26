from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

import erase.pages
import inputs
import pages
import screen
import session
from tests.test_erase_pages import main
import ui


class Rotation(unittest.TestCase):
    def test_kernel_setting(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "rotate"
            self.assertEqual(screen.panel_rotation(path), 0)
            for value, expected in (("1\n", 1), ("3", 3), ("4", 0), ("?", 0)):
                path.write_text(value)
                self.assertEqual(screen.panel_rotation(path), expected)

    def test_automatic_rotation_also_applies_to_erase(self):
        def ioctl(fd, request, target):
            if request == screen.FBIOGET_VSCREENINFO:
                target.xres, target.yres, target.bits = 800, 1280, 32
                target.red.offset, target.green.offset = 16, 8
            elif request == screen.FBIOGET_FSCREENINFO:
                target.line_length = 3200

        with patch.object(screen, "panel_rotation", return_value=1), patch.object(screen.os, "open", return_value=8), \
                patch.object(screen.os, "close"), patch.object(screen.fcntl, "ioctl", ioctl), \
                patch.object(screen.mmap, "mmap", return_value=bytearray(3200 * 1280)):
            fb = screen.Framebuffer()
        self.assertEqual((fb.width, fb.height, fb.rotation), (1280, 800, 1))
        with patch.object(screen, "Framebuffer", return_value=fb), patch.object(fb, "close"), \
                patch.object(inputs, "Inputs") as source, patch.object(main.medium, "live_medium", side_effect=OSError), \
                patch.object(main.medium, "display"), patch.object(ui.App, "run"), patch.object(erase.pages, "real_io"):
            main.run_screen({"mode": "erase"})
        source.assert_called_once_with((1280, 800), rotation=1)
        self.assertTrue(any(fb.map))

    def test_partial_box_matches_fbcon(self):
        # Unchanged pixels, the leading offset and the padding must all survive.
        fb = screen.Framebuffer.__new__(screen.Framebuffer)
        fb.mode, fb.pixel, fb.start, fb.stride = "RGB", 3, 8, 24
        fb.width, fb.height, fb.rotation = 5, 4, 0
        for expected in (((1, 1), (2, 1)), ((3, 1), (3, 2)), ((3, 2), (2, 2)), ((1, 2), (1, 1))):
            fb.map = bytearray(104)
            image = Image.new("RGB", (fb.width, fb.height), "white")
            image.putpixel((1, 1), (1, 0, 0))
            image.putpixel((2, 1), (2, 0, 0))
            fb.show(image, (1, 1, 3, 2))
            pixels = bytearray(104)
            for value, (x, y) in enumerate(expected, 1):
                pixels[8 + 24 * y + 3 * x] = value
            self.assertEqual(fb.map, pixels, fb.rotation)
            fb.turn()

    def test_only_panel_touch_is_rotated(self):
        for rot, point in enumerate(((20, 30), (30, 80), (80, 170), (170, 20))):
            for kind in ("screen", "tablet"):
                size = (201, 101) if rot % 2 else (101, 201)
                pointer = inputs.Pointer(kind, (10, 110), (20, 220), size)
                pointer.rotation = rot
                pointer.feed(3, 0, 30)
                pointer.feed(3, 1, 50)
                target = point if kind == "screen" else (40, 15) if rot % 2 else (20, 30)
                self.assertEqual(pointer.feed(0, 0, 0), [("to", *target)])

    def test_home_turns_screen_and_touch_together(self):
        with tempfile.TemporaryDirectory() as folder:
            source = inputs.Inputs((800, 1280), Path(folder))
        pad = inputs.Pointer("screen", screen=source.screen)
        source.devices[5] = ("event5", pad)
        words = ui.Words()
        words.add(pages.TEXT)
        app = ui.App(screen.MemoryScreen(*source.screen), source, words)
        app.open(pages.HomePage(app, session.Session(), []))
        app.draw()
        for rotation in (1, 2, 3, 0):
            app.focus = "turn"
            app.handle(("key", "enter", 28, 1))
            size = (1280, 800) if rotation % 2 else (800, 1280)
            self.assertEqual(app.image.size, size)
            self.assertEqual(app.screen.image.size, size)
            self.assertEqual((pad.rotation, pad.screen), (rotation, size))
            self.assertEqual((source.rotation, source.screen), (rotation, size))
