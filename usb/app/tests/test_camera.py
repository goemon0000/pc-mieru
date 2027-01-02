import io
import os
import struct
import threading
import time
import unittest
from unittest.mock import patch

from PIL import Image

from modules import camera
from tests.test_app import make


class CameraTest(unittest.TestCase):
    def setUp(self):
        self.app, self.s, _ = make([camera])
        self.addCleanup(self.s.folder.cleanup)
        self.page = camera.page(self.app, self.s)
        self.calls, self.files = [], []
        self.mock = patch.object(camera, "ioctl", self.ioctl)
        self.mock.start()
        self.addCleanup(self.mock.stop)

    def node(self, number):
        base = self.s.path("/sys/class/video4linux/video" + str(number))
        base.mkdir(parents=True)
        (base / "name").write_text("Secret")
        file = self.s.path("/dev/" + base.name)
        file.parent.mkdir(exist_ok=True)
        file.write_bytes(bytes(range(256)) * 16)
        return file

    def ioctl(self, fd, request, data):
        self.calls.append(request)
        if request == camera.QUERYCAP:
            struct.pack_into("II", data, 84, 0x80000000, 1)
        elif request == camera.SET_FORMAT:
            struct.pack_into("II4sII", data, 8, 64, 64, b"GREY", 0, 64)
        elif request == camera.QUERY:
            struct.pack_into("QI", data, 64, 0, 4096)
        elif request == camera.DEQUEUE:
            struct.pack_into("4I", data, 0, 0, 1, 4096, 0)

    def test_missing(self):
        self.assertFalse(camera.present(self.s))
        self.app.open(self.page)
        self.page.worker.thread.join(1)
        self.app.step(0)
        self.assertEqual(self.s.records["camera"]["reason"], "noCamera")
        self.assertEqual(self.s.records["camera"]["status"], "unsupported")
        self.assertEqual(self.page.body()[-1].text, self.app.words("camera.nextSwitch"))
        self.app.back()

    def test_metadata(self):
        with patch.object(camera, "ioctl", lambda fd, req, buf: struct.pack_into("II", buf, 84, 0x80000001, 0x00800000)):
            self.assertFalse(camera.capture_node(0))

    def test_formats(self):
        sink = io.BytesIO()
        Image.new("RGB", (2, 1), "red").save(sink, "JPEG")
        self.assertGreater(camera.decode(sink.getvalue(), 2, 1, b"MJPG", 0).getpixel((0, 0))[0], 200)
        grey = camera.decode(b"\x01\x02__", 2, 1, b"GREY", 4)
        self.assertEqual(list(grey.getdata()), [1, 2])
        pair = camera.decode(bytes((25, 128, 200, 128)), 2, 1, b"YUYV", 4)
        self.assertEqual(pair.getpixel((1, 0)), (200, 200, 200))
        with self.assertRaises(ValueError):
            camera.decode(b"", 2, 1, b"YUYV", 4)

    def open(self):
        self.node(0)
        self.node(2)
        real = camera.nonblocking

        def track(path, flags):
            fd = real(path, flags)
            self.files.append(fd)
            return fd

        mock = patch.object(camera, "nonblocking", track)
        mock.start()
        self.addCleanup(mock.stop)
        self.app.open(self.page)
        self.addCleanup(self.page.closed)

    def test_private_and_close(self):
        ready = threading.Event()
        original = self.page.worker.show

        def show(frame):
            original(frame)
            ready.set()

        self.page.worker.show = show
        self.open()
        self.assertTrue(ready.wait(2))
        self.assertTrue(self.page.private)
        self.app.capture = self.fail
        self.app.draw()
        self.assertTrue(self.app.secret)
        self.assertIsNone(self.app.corner)
        self.assertEqual(self.page.worker.count, 2)
        self.page.answer("seen")
        self.assertEqual(self.s.records["camera"]["answer"], "seen")
        self.assertNotIn("Secret", str(self.s.records))
        self.assertIn(camera.STOP, self.calls)
        self.check_closed()

    def check_closed(self):
        self.assertFalse(self.page.worker.thread.is_alive())
        self.assertIsNone(self.page.worker.frame)
        self.assertTrue(self.files)
        for fd in set(self.files):
            with self.assertRaises(OSError):
                os.fstat(fd)

    def test_switch_closes_before_next_stream(self):
        signal = threading.Event()

        def fake(fd, session, stopped, show):
            show(Image.new("L", (4, 4)))
            signal.set()
            self.page.worker.change.wait(2)
        with patch.object(camera, "preview", fake):
            self.open()
            self.assertTrue(signal.wait(2))
            signal.clear()
            self.page.worker.change.set()
            self.assertTrue(signal.wait(2))
            self.assertEqual(self.page.worker.index, 1)
            self.app.back()
        self.check_closed()

    def test_unplug_and_exception(self):
        lost = threading.Event()

        def unplug(*args):
            lost.set()
            raise OSError("Secret")

        with patch.object(camera.select, "select", unplug):
            self.open()
            self.assertTrue(lost.wait(2))
            self.app.step = lambda: 1 / 0
            with self.assertRaises(ZeroDivisionError):
                self.app.run()
        self.assertFalse(self.s.records)
        self.assertIn(camera.STOP, self.calls)
        self.check_closed()

    def test_first_frame_focus_and_enter(self):
        self.page.opened = lambda: None
        self.app.open(self.page)
        self.page.worker.count = 1
        self.app.draw()
        self.assertNotEqual(self.app.focus, "seen")
        self.page.answer("seen")
        self.assertNotIn("camera", self.s.records)
        self.page.worker.show(Image.new("L", (4, 4)))
        self.app.draw()
        self.assertEqual(self.app.focus, "seen")
        self.assertTrue(next(b for b in self.page.buttons() if b.id == "seen").primary)
        self.app.handle(("key", "enter", 28, 1))
        self.assertEqual(self.s.records["camera"]["answer"], "seen")

    def test_stalled_read_close_and_reopen(self):
        started, release = threading.Event(), threading.Event()
        files = []

        def hang(fd, session, stopped, show):
            files.append(fd)
            started.set()
            release.wait(7)
            show(Image.new("L", (4, 4)))

        with patch.object(camera, "preview", hang):
            self.open()
            try:
                self.assertTrue(started.wait(2))
                thread = self.page.worker.thread
                self.assertTrue(thread.daemon)
                os.fstat(files[0])
                before = time.monotonic()
                self.app.back()
                self.assertLess(time.monotonic() - before, 2.2)
                self.assertTrue(thread.is_alive())
                again = camera.page(self.app, self.s)
                self.app.open(again)
                self.assertIn(self.app.words("camera.busy"), str(again.body()[0].text))
                self.assertIsNone(again.worker.thread)
                self.app.back()
            finally:
                release.set()
                self.page.worker.thread.join(2)
            self.assertFalse(thread.is_alive())
            with self.assertRaises(OSError):
                os.fstat(files[0])
