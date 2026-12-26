"""Keyboard, mouse, touchpad and touchscreen from /dev/input, without a display server."""
import array
import os
from pathlib import Path
import select
import struct
import time

EVENT = struct.Struct("llHHi")
EV_SYN, EV_KEY, EV_REL, EV_ABS = 0, 1, 2, 3
SYN_DROPPED = 3
BTN_LEFT, BTN_RIGHT, BTN_TOUCH, BTN_FINGER, BTN_DOUBLETAP = 0x110, 0x111, 0x14A, 0x145, 0x14D
ABS_X, ABS_Y = 0, 1
PROP_POINTER, PROP_DIRECT = 0, 1
KEYS = {1: "esc", 15: "tab", 28: "enter", 96: "enter", 57: "space", 14: "backspace", 103: "up", 108: "down",
        105: "left", 106: "right", 104: "pageup", 109: "pagedown", 102: "home", 107: "end", 42: "shift", 54: "shift"}
KEYS.update({2 + i: c for i, c in enumerate("1234567890")})
KEYS.update({16 + i: c for i, c in enumerate("qwertyuiop")})
KEYS.update({30 + i: c for i, c in enumerate("asdfghjkl")})
KEYS.update({44 + i: c for i, c in enumerate("zxcvbnm")})
KEYS.update({59 + i: f"f{i + 1}" for i in range(10)})
KEYS.update({87: "f11", 88: "f12", 99: "print"})
KEYS.update({79: "1", 80: "2", 81: "3", 75: "4", 76: "5", 77: "6", 71: "7", 72: "8", 73: "9", 82: "0"})

try:
    import fcntl
except ImportError:  # Windows, where only the drawing is tested.
    fcntl = None


def _bits(fd, request, size):
    buffer = array.array("B", bytes(size))
    try:
        fcntl.ioctl(fd, (2 << 30) | (size << 16) | (0x45 << 8) | request, buffer)
    except OSError:
        return set()
    return {i * 8 + b for i, byte in enumerate(buffer) for b in range(8) if byte >> b & 1}


def _released(fd, down):
    """Which of these keys are up now. Asked after the kernel dropped events, so no key looks held forever."""
    return sorted(down - _bits(fd, 0x18, 96))


def _absolute(fd, axis):
    buffer = array.array("i", [0] * 6)
    fcntl.ioctl(fd, (2 << 30) | (24 << 16) | (0x45 << 8) | (0x40 + axis), buffer)
    return buffer[1], buffer[2]


class Pointer:
    """Turns the events of one device into moves, presses and scrolls. Pure logic, no device access."""

    def __init__(self, kind, x=(0, 1), y=(0, 1), screen=(1, 1), clock=time.monotonic):
        self.kind, self.x, self.y, self.screen, self.clock = kind, x, y, screen, clock
        self.at, self.last, self.touching, self.fingers = {}, None, False, 1
        self.began, self.moved, self.rel, self.wheel, self.out = 0, 0, [0, 0], 0, []
        self.carry = 0
        self.rotation = 0

    def feed(self, kind, code, number):
        if kind == EV_REL:
            if code in (0, 1):
                self.rel[code] += number
            elif code == 8:
                self.wheel += number
        elif kind == EV_ABS and code in (ABS_X, ABS_Y):
            self.at[code] = number
        elif kind == EV_KEY and code in (BTN_LEFT, BTN_RIGHT):
            if number in (0, 1):
                self.out.append(("press" if number else "release",) if code == BTN_LEFT else ("right", number))
        elif kind == EV_KEY and code == BTN_DOUBLETAP:
            self.fingers, self.last = (2 if number else 1), None
            self.moved = 1 << 20
        elif kind == EV_KEY and code == BTN_TOUCH and self.kind != "tablet":
            self.touching, self.last = bool(number), None
            if number:
                self.began, self.moved, self.carry = self.clock(), 0, 0
                if self.kind == "screen":
                    self.out.append(("touch",))
            elif self.kind == "screen":
                self.out.append(("release",))
            elif self.clock() - self.began < 0.25 and self.moved < self.span() * 0.02:
                self.out += [("press",), ("release",)]
        elif kind == EV_SYN:
            return self.sync()
        return []

    def span(self):
        return max(1, self.x[1] - self.x[0])

    def sync(self):
        events, out, self.out = [], self.out, []
        if self.rel != [0, 0]:
            events.append(("move", self.rel[0], self.rel[1]))
            self.rel = [0, 0]
        if self.wheel:
            events.append(("scroll", -self.wheel))
            self.wheel = 0
        if len(self.at) == 2:
            position = (self.at[ABS_X], self.at[ABS_Y])
            if self.kind == "pad":
                if self.touching and self.last is not None:
                    dx, dy = position[0] - self.last[0], position[1] - self.last[1]
                    self.moved += abs(dx) + abs(dy)
                    scale = self.screen[0] / self.span() * 0.9
                    if self.fingers == 2:
                        self.carry += dy
                        step = self.span() * 0.04
                        if abs(self.carry) >= step:
                            events.append(("scroll", -int(self.carry / step)))
                            self.carry -= int(self.carry / step) * step
                    elif dx or dy:
                        events.append(("move", dx * scale, dy * scale))
                self.last = position if self.touching else None
            elif position != self.last:
                self.last = position
                rotation = self.rotation if self.kind == "screen" else 0
                size = self.screen[::-1] if rotation % 2 else self.screen
                x, y = (int((p - a[0]) * (s - 1) / max(1, a[1] - a[0]))
                        for p, a, s in zip(position, (self.x, self.y), size))
                width, height = size
                for _ in range(rotation):
                    x, y = y, width - 1 - x
                    width, height = height, width
                events.append(("to", x, y))
        return events + [("press",) if e == ("touch",) else e for e in out]


class Inputs:
    """All input devices. New ones are picked up while running; a removed one is dropped."""

    def __init__(self, screen, folder=Path("/dev/input"), rotation=0):
        self.rotation = rotation
        self.screen, self.folder, self.devices, self.scanned = screen, folder, {}, 0
        self.shift, self.down, self.dropped = False, {}, set()
        self.scan()

    def scan(self):
        self.scanned = time.monotonic()
        known = {d[0] for d in self.devices.values()}
        for path in sorted(self.folder.glob("event*")):
            if path in known:
                continue
            try:
                fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_CLOEXEC)
            except OSError:
                continue
            absolute, keys, props = _bits(fd, 0x20 + EV_ABS, 8), _bits(fd, 0x20 + EV_KEY, 96), _bits(fd, 0x09, 4)
            kind, x, y = "mouse", (0, 1), (0, 1)
            if {ABS_X, ABS_Y} <= absolute:
                try:
                    x, y = _absolute(fd, ABS_X), _absolute(fd, ABS_Y)
                except OSError:
                    os.close(fd)
                    continue
                if PROP_DIRECT in props:
                    kind = "screen"
                elif PROP_POINTER in props or BTN_FINGER in keys:
                    kind = "pad"
                else:
                    kind = "tablet"
            pointer = Pointer(kind, x, y, self.screen)
            pointer.rotation = self.rotation
            self.devices[fd] = (path, pointer)

    def resize(self, screen, rotation):
        self.screen, self.rotation = screen, rotation
        for _, pointer in self.devices.values():
            pointer.screen, pointer.rotation, pointer.last = screen, rotation, None

    def kinds(self):
        return {pointer.kind for _, pointer in self.devices.values()}

    def read(self, timeout):
        """Events: ("key", name, code, down) and the pointer events of Pointer."""
        if time.monotonic() - self.scanned > 2:
            self.scan()
        events = []
        ready, _, _ = select.select(list(self.devices), [], [], timeout)
        for fd in ready:
            # Slow drawing lets a fast mouse queue up. Read all of it, but come back to draw in between.
            for _ in range(32):
                try:
                    data = os.read(fd, EVENT.size * 64)
                except BlockingIOError:
                    break
                except OSError:
                    del self.devices[fd]
                    os.close(fd)
                    # A keyboard pulled out with a key down never says that the key came up.
                    events += [self.key(fd, code, 0) for code in sorted(self.down.pop(fd, ()))]
                    self.dropped.discard(fd)
                    break
                for _, _, kind, code, number in EVENT.iter_unpack(data[:len(data) // EVENT.size * EVENT.size]):
                    events += self.take(fd, kind, code, number)
        return events

    def take(self, fd, kind, code, number):
        if kind == EV_SYN and code == SYN_DROPPED:
            self.dropped.add(fd)
        elif fd in self.dropped:
            # What comes before the next report is incomplete.
            if kind == EV_SYN:
                self.dropped.discard(fd)
                return [self.key(fd, c, 0) for c in _released(fd, self.down.get(fd, set()))]
        elif kind == EV_KEY and code < 0x100:
            return [self.key(fd, code, number)]
        else:
            return self.devices[fd][1].feed(kind, code, number)
        return []

    def key(self, fd, code, number):
        name, down = KEYS.get(code, ""), self.down.setdefault(fd, set())
        (down.add if number else down.discard)(code)
        if name == "shift":
            self.shift = number != 0
        return "key", name, code, number

    def close(self):
        for fd in self.devices:
            os.close(fd)
        self.devices = {}
