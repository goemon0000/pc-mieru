"""The framebuffer screen. Draws with Pillow into memory and copies only changed parts to /dev/fb0.

No X server and no toolkit: the PC under test may have little memory and a slow CPU.
"""
import ctypes
import mmap
import os

from PIL import Image

FBIOGET_VSCREENINFO, FBIOGET_FSCREENINFO = 0x4600, 0x4602
KDSETMODE, KD_TEXT, KD_GRAPHICS = 0x4B3A, 0, 1
KDGKBMODE, KDSKBMODE, K_OFF = 0x4B44, 0x4B45, 4

try:
    import fcntl
except ImportError:  # Windows, where only the drawing is tested.
    fcntl = None


class Bitfield(ctypes.Structure):
    _fields_ = [("offset", ctypes.c_uint32), ("length", ctypes.c_uint32), ("msb_right", ctypes.c_uint32)]


class VarInfo(ctypes.Structure):
    _fields_ = [(n, ctypes.c_uint32) for n in
                ("xres", "yres", "xres_virtual", "yres_virtual", "xoffset", "yoffset", "bits", "grayscale")] + [
        (n, Bitfield) for n in ("red", "green", "blue", "transp")] + [("rest", ctypes.c_uint32 * 20)]


class FixInfo(ctypes.Structure):
    _fields_ = [("id", ctypes.c_char * 16), ("smem_start", ctypes.c_ulong), ("smem_len", ctypes.c_uint32),
                ("type", ctypes.c_uint32), ("type_aux", ctypes.c_uint32), ("visual", ctypes.c_uint32),
                ("xpanstep", ctypes.c_uint16), ("ypanstep", ctypes.c_uint16), ("ywrapstep", ctypes.c_uint16),
                ("line_length", ctypes.c_uint32), ("rest", ctypes.c_uint8 * 64)]


def raw_mode(var):
    """The Pillow byte layout for this framebuffer. An unknown layout is refused, never guessed."""
    layout = (var.bits, var.red.offset, var.green.offset, var.blue.offset)
    modes = {(32, 16, 8, 0): "BGRX", (32, 0, 8, 16): "RGBX", (24, 16, 8, 0): "BGR", (16, 11, 5, 0): "BGR;16"}
    if layout not in modes:
        raise OSError("unsupported framebuffer layout")
    return modes[layout]


class Framebuffer:
    def __init__(self, path="/dev/fb0", tty="/dev/tty1"):
        self.fd = os.open(path, os.O_RDWR)
        self.tty = None
        try:
            var, fix = VarInfo(), FixInfo()
            fcntl.ioctl(self.fd, FBIOGET_VSCREENINFO, var)
            fcntl.ioctl(self.fd, FBIOGET_FSCREENINFO, fix)
            self.mode = raw_mode(var)
            self.width, self.height, self.pixel = var.xres, var.yres, var.bits // 8
            self.stride = fix.line_length
            self.start = var.yoffset * self.stride + var.xoffset * self.pixel
            self.map = mmap.mmap(self.fd, self.start + self.height * self.stride)
            self.tty = os.open(tty, os.O_RDWR | os.O_NOCTTY)
            old = ctypes.c_int()
            fcntl.ioctl(self.tty, KDGKBMODE, old)
            self.keyboard = old.value
            # The text console must not draw over the picture or read the keys we handle.
            fcntl.ioctl(self.tty, KDSETMODE, KD_GRAPHICS)
            fcntl.ioctl(self.tty, KDSKBMODE, K_OFF)
        except BaseException:
            self.close()
            raise

    def show(self, image, box):
        left, top, right, bottom = box
        left, top = max(0, left), max(0, top)
        right, bottom = min(self.width, right), min(self.height, bottom)
        if left >= right or top >= bottom:
            return
        data = image.crop((left, top, right, bottom)).tobytes("raw", self.mode)
        row = (right - left) * self.pixel
        for y in range(bottom - top):
            at = self.start + (top + y) * self.stride + left * self.pixel
            self.map[at:at + row] = data[y * row:(y + 1) * row]

    def close(self):
        if self.tty is not None:
            try:
                fcntl.ioctl(self.tty, KDSKBMODE, getattr(self, "keyboard", 3))
                fcntl.ioctl(self.tty, KDSETMODE, KD_TEXT)
            except OSError:
                pass
            os.close(self.tty)
            self.tty = None
        if self.fd is not None:
            os.close(self.fd)
            self.fd = None


class MemoryScreen:
    """Same interface without a device, for tests and pictures."""

    def __init__(self, width=1366, height=768):
        self.width, self.height = width, height
        self.image = Image.new("RGB", (width, height))
        self.copied = 0

    def show(self, image, box):
        self.image.paste(image.crop(box), box[:2])
        self.copied += max(0, box[2] - box[0]) * max(0, box[3] - box[1])

    def close(self):
        pass
