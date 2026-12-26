"""A private V4L2 preview. Only the worker owns the device and mapped buffers."""
from contextlib import ExitStack
import io
import mmap
import os
import select
import struct
import sys
import threading

from PIL import Image

from ui import Button, Drawing, Label, Page

try:
    from fcntl import ioctl
except ImportError:
    ioctl = None

KEY, KIND, AUTO, GROUP = "camera", None, False, "hand"
TEXT = {
    "camera.title": ("カメラ", "Camera"),
    "camera.about": ("顔を動かして映像を確かめてください。映像は保存も送信もしません。",
                     "Move to check the live picture. No images are saved or sent."),
    "camera.none": ("カメラを見つけられません。この起動では Intel IPU / MIPI などのカメラが見えない場合があります。",
                    "No camera found. Some cameras, including Intel IPU / MIPI, may be unavailable on this start."),
    "camera.opening": ("カメラを開いています", "Opening camera"),
    "camera.unavailable": ("映像を取得できません。接続やカメラのスイッチを確認してください。",
                           "No preview. Check the connection and privacy switch."),
    "camera.retry": ("再接続", "Retry"),
    "camera.next": ("次のカメラ", "Next camera"),
    "camera.seen": ("映った", "Picture seen"),
    "camera.issue": ("気になる所あり", "Problem seen"),
    "camera.skip": ("試していない", "Not tried"),
}


def nodes(session):
    return sorted(session.path("/sys/class/video4linux").glob("video[0-9]*"))


def present(session):
    return bool(nodes(session))


# Linux videodev2.h, single-plane capture, amd64 (including 32-bit UEFI boots).
CAPTURE, MMAP = 1, 1
QUERYCAP, SET_FORMAT, REQUEST, QUERY, QUEUE, DEQUEUE = 0x80685600, 0xC0D05605, 0xC0145608, 0xC0585609, 0xC058560F, 0xC0585611
START, STOP = 0x40045612, 0x40045613


def capture_node(fd):
    caps = bytearray(104)
    ioctl(fd, QUERYCAP, caps)
    flags, device = struct.unpack_from("II", caps, 84)
    return bool((device if flags & 0x80000000 else flags) & CAPTURE)


def format_for(fd):
    for code in (b"MJPG", b"YUYV", b"GREY"):
        fmt = bytearray(208)
        struct.pack_into("I4xII4sI", fmt, 0, CAPTURE, 320, 240, code, 0)
        try:
            ioctl(fd, SET_FORMAT, fmt)
        except OSError:
            continue
        w, h, actual, _, stride = struct.unpack_from("II4sII", fmt, 8)
        if actual in (b"MJPG", b"YUYV", b"GREY") and 0 < w <= 1920 and 0 < h <= 1080:
            return w, h, actual, stride
    raise OSError()


def decode(data, w, h, code, stride):
    if code == b"MJPG":
        with Image.open(io.BytesIO(data), formats=("JPEG",)) as frame:
            if frame.size != (w, h):
                raise ValueError()
            return frame.convert("RGB")
    if code == b"GREY":
        return Image.frombytes("L", (w, h), data, "raw", "L", stride)
    # Y0 Cb Y1 Cr: the two pixels share their chroma.
    stride = stride or w * 2
    if w % 2 or len(data) < h * stride or stride < w * 2:
        raise ValueError()
    raw = b"".join(data[i:i + w * 2] for i in range(0, h * stride, stride))
    y = Image.frombytes("L", (w, h), raw[::2])
    chroma = [Image.frombytes("L", (w // 2, h), raw[i::4]).resize((w, h), Image.Resampling.NEAREST)
              for i in (1, 3)]
    return Image.merge("YCbCr", (y, *chroma)).convert("RGB")


def buffer(index=0):
    buf = bytearray(88)
    struct.pack_into("II", buf, 0, index, CAPTURE)
    struct.pack_into("I", buf, 60, MMAP)
    return buf


def preview(fd, session, stopped, show):
    fmt = format_for(fd)
    request = bytearray(struct.pack("5I", 3, CAPTURE, MMAP, 0, 0))
    ioctl(fd, REQUEST, request)
    count = struct.unpack_from("I", request)[0]
    if not 1 <= count <= 16:
        raise OSError()
    with ExitStack() as stack:
        maps = []
        for index in range(count):
            buf = buffer(index)
            ioctl(fd, QUERY, buf)
            offset, length = struct.unpack_from("QI", buf, 64)
            maps.append(stack.enter_context(mmap.mmap(fd, length, offset=offset)))
            ioctl(fd, QUEUE, buf)
        kind = struct.pack("I", CAPTURE)
        ioctl(fd, START, kind)
        stack.callback(ioctl, fd, STOP, kind)
        last, deadline = None, session.clock() + 3
        while not stopped():
            if session.clock() > deadline:
                raise OSError()
            if not select.select([fd], [], [], 0.1)[0]:
                continue
            buf = buffer()
            try:
                ioctl(fd, DEQUEUE, buf)
            except BlockingIOError:
                continue
            index, _, size, flags = struct.unpack_from("4I", buf)
            now = session.clock()
            if size and not flags & 0x40 and (last is None or now - last >= 0.12):
                try:
                    image = decode(maps[index][:size], *fmt)
                except (ValueError, OSError):
                    pass  # A bad JPEG need not end the stream.
                else:
                    show(image)
                    last, deadline = now, now + 3
            ioctl(fd, QUEUE, buf)


def lines(record, t):
    if record.get("reason") == "noCamera":
        return [("", t("camera.none"), "dim")]
    return [("", t("camera." + record["answer"]), "warning" if record["answer"] == "issue" else "")]


class CameraPage(Page):
    private = True
    refresh = 0.12

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.start = session, session.clock()
        self.frame, self.index, self.count = None, 0, 0
        self.state = "opening"
        self.stop, self.change = threading.Event(), threading.Event()
        self.thread = threading.Thread(target=self.work, daemon=True)

    def title(self):
        return self.t("camera.title")

    def opened(self):
        self.thread.start()

    def closed(self):
        self.stop.set()
        self.change.set()
        if self.thread.ident is not None:
            self.thread.join()
        self.frame = None

    def show(self, image):
        self.frame = image

    def work(self):
        try:
            paths = []
            for node in nodes(self.session):
                if self.stop.is_set():
                    return
                path = self.session.path("/dev/" + node.name)
                try:
                    with open(path, "rb+", buffering=0, opener=nonblocking) as device:
                        if capture_node(device.fileno()):
                            paths.append(path)
                except OSError:
                    continue
            self.count = len(paths)
            if not paths:
                self.state = "none"
                self.app.post(self.missing)
                return
            while not self.stop.is_set():
                self.change.clear()
                if self.stop.is_set():
                    return
                self.state = "opening"
                try:
                    with open(paths[self.index], "rb+", buffering=0, opener=nonblocking) as device:
                        preview(device.fileno(), self.session, self.change.is_set, self.show)
                except Exception:
                    self.state = "unavailable"
                self.frame = None
                self.change.wait()
                self.index = (self.index + 1) % len(paths)
        except Exception:
            self.state = "unavailable"

    def missing(self):
        if not self.stop.is_set():
            self.save(status="unsupported", reason="noCamera")

    def paint_frame(self, pen, box, ui):
        image = self.frame
        pen.rectangle(box, "black")
        x, y, right, bottom = box
        if image is None:
            pen.text(((x + right) // 2, (y + bottom) // 2), self.t("camera." + self.state),
                     "white", ui.fonts.get(16), anchor="mm")
            return
        scale = min((right - x) / image.width, (bottom - y) / image.height)
        w, h = round(image.width * scale), round(image.height * scale)
        ui.canvas.paste(image.resize((w, h)), ((x + right - w) // 2, (y + bottom - h) // 2))

    def body(self):
        if self.state == "none":
            return [Label(self.t("camera.none"))]
        position = f"    {self.index + 1} / {self.count}" if self.count else ""
        return [Label(self.t("camera.about") + position), Drawing(432, self.paint_frame)]

    def buttons(self):
        buttons = super().buttons()
        if self.count > 1:
            buttons.append(Button(self.t("camera.next"), self.change.set, "next"))
        if self.state == "unavailable" and self.count == 1:
            buttons.append(Button(self.t("camera.retry"), self.change.set, "retry"))
        if self.count:
            for key in ("seen", "issue", "skip"):
                buttons.append(Button(self.t("camera." + key), lambda k=key: self.answer(k), key,
                                      enabled=key == "skip" or self.frame is not None))
        return buttons

    def save(self, **fields):
        self.session.record(sys.modules[__name__], dict(fields, seconds=int(self.session.clock() - self.start)))

    def answer(self, key):
        self.save(status={"seen": "passed", "issue": "attention", "skip": "cancelled"}[key], by="person", answer=key)
        self.app.back()


def nonblocking(path, flags):
    return os.open(path, flags | os.O_NONBLOCK)


page = CameraPage
