"""Keyboard, pointer and gamepad from /dev/input, without a display server."""
import array
import os
from pathlib import Path
import select
import struct
import time

import redact

EVENT = struct.Struct("llHHi")
EV_SYN, EV_KEY, EV_REL, EV_ABS = 0, 1, 2, 3
SYN_DROPPED = 3
BTN_LEFT, BTN_RIGHT, BTN_TOUCH, BTN_FINGER, BTN_DOUBLETAP = 0x110, 0x111, 0x14A, 0x145, 0x14D
ABS_X, ABS_Y = 0, 1
MT_SLOT, MT_X, MT_Y, MT_ID = 0x2F, 0x35, 0x36, 0x39
PROP_POINTER, PROP_DIRECT, PROP_BUTTONPAD, PROP_SEMI_MT = 0, 1, 2, 3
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
    return buffer[0], buffer[1], buffer[2]


BUTTONS = {BTN_RIGHT: "right", 0x112: "middle", 0x113: "side", 0x114: "extra"}
GAME_BUTTONS = dict(enumerate(("south", "east", "c", "north", "west", "z", "tl", "tr", "tl2", "tr2",
                               "select", "start", "mode", "thumbL", "thumbR"), 0x130))
GAME_BUTTONS.update(enumerate(("up", "down", "left", "right"), 0x220))
GAME_AXES = dict(enumerate(("x", "y", "z", "rx", "ry", "rz", "throttle", "rudder", "wheel", "gas", "brake")))
GAME_AXES.update(enumerate((f"hat{i}{side}" for i in range(4) for side in "XY"), 0x10))
TRIGGERS = {"z", "rz", "gas", "brake"}
BUSES = {"0003": "usb", "0005": "bluetooth", "0011": "ps2", "0018": "i2c", "001c": "spi"}
POINTERS = {"mouse", "pad", "screen", "tablet"}


LIZARD = "/sys/module/hid_steam/parameters/lizard_mode"


def lizard_mode(path, enabled):
    try:
        if path.exists():
            path.write_text("Y" if enabled else "N")
    except OSError:
        pass  # The driver can go away with the device.


class Event(tuple):
    def __new__(cls, device, *parts):
        event = super().__new__(cls, parts)
        event.device = device
        return event


def connected(source, kinds):
    return [d for _, d in getattr(source, "devices", {}).values() if d.kind in kinds]


def classify(absolute, relative, keys, props):
    if 6 in props:  # INPUT_PROP_ACCELEROMETER
        return None
    xy = {ABS_X, ABS_Y} <= absolute
    typing = {29, 30, 57} <= keys  # Ctrl, A and Space: a keyboard can declare gamepad buttons too.
    if not typing and (0x130 in keys or xy and any(0x120 <= k < 0x130 for k in keys)):
        return "gamepad"
    if xy:
        if PROP_DIRECT in props:
            return "screen"
        if PROP_POINTER in props or BTN_FINGER in keys:
            return "pad"
        return "tablet"
    return "mouse" if {0, 1} <= relative else "keyboard"


def listed(folder):
    """The kinds of the devices in /sys/class/input, without opening one. Raises OSError when one is unreadable."""
    def bits(path):
        number = 0
        for word in path.read_text().split():  # 64 bits each, the highest first
            number = number << 64 | int(word, 16)
        return {i for i in range(number.bit_length()) if number >> i & 1}

    return {classify(*(bits(event / "device" / part) for part in
                       ("capabilities/abs", "capabilities/rel", "capabilities/key", "properties")))
            for event in folder.glob("event*")}


class Device:
    connection, name, apple, xbox = "other", None, False, False

    def identify(self, folder):
        def read(key):
            try:
                return (folder / key).read_text(errors="replace").strip()
            except OSError:
                return ""

        bus = read("id/bustype").lower()
        self.connection = BUSES.get(bus, "other")
        name, uniq = read("name"), read("uniq")
        lower = name.lower()
        vendor = read("id/vendor").lower()
        self.xbox = vendor in ("045e", "28de")
        self.apple = vendor == "05ac" or "apple spi" in lower or "bcm5974" in lower or (
            "apple" in lower and ("bcm" in lower or self.connection == "spi"))
        # Bluetooth names can be personal. Check the entire name before shortening it.
        if not bus or self.connection == "bluetooth" or uniq and uniq.lower() in lower:
            return
        safe = "".join(c for c in name if " " <= c <= "~").strip()
        if safe and redact.Redactor([uniq]).text(safe) == safe:
            self.name = safe[:40]

    def info(self):
        return {"kind": self.kind, "connection": self.connection, "name": self.name}


class Gamepad(Device):
    kind = "gamepad"

    def __init__(self, keys, axes):
        self.buttons = {code: GAME_BUTTONS.get(code, f"btn{code}") for code in sorted(keys)}
        self.axes, self.values, self.triggers = {}, {}, set()
        for code, (value, low, high) in sorted(axes.items()):
            name = GAME_AXES.get(code, f"abs{code}")
            self.axes[code] = (name, low, high)
            # hid-steam uses HAT2 for the two analog triggers.
            if name in TRIGGERS or name in ("hat2X", "hat2Y") and low == 0 and high > 2:
                self.triggers.add(name)
            self.axis(code, value)

    def axis(self, code, value):
        name, low, high = self.axes[code]
        if high <= low:
            normal = None
        elif name in self.triggers:
            normal = (value - low) / (high - low)
        else:
            centre = 0 if abs(high + low) <= 1 and low < 0 < high else (high + low) / 2
            normal = (value - centre) / (high - centre if value >= centre else centre - low)
        if normal is not None:
            normal = round(max(-1, min(1, normal)), 5)
        self.values[name] = normal
        return Event(self, "axis", name, normal)

    def resync(self, fd):
        events = []
        for code in self.axes:
            try:
                value = _absolute(fd, code)[0]
            except OSError:
                continue
            old = self.values[self.axes[code][0]]
            event = self.axis(code, value)
            if old != event[2]:
                events.append(event)
        return events


def navigation(event):
    _, name, value = event
    if event[0] == "button" and value == 1:
        return {"east": "esc", "south": "enter", "up": "up", "down": "down",
                "left": "left", "right": "right"}.get(name)
    if event[0] == "axis" and name in ("hat0X", "hat0Y") and value:
        # hid-steam reports an analog touchpad on HAT0, with separate D-pad keys.
        _, low, high = event.device.axes[16 if name == "hat0X" else 17]
        if high - low == 2:
            return (("left", "right") if name == "hat0X" else ("up", "down"))[value > 0]


class Pointer(Device):
    """Turns the events of one device into moves, presses and scrolls. Pure logic, no device access."""

    def __init__(self, kind, x=(0, 1), y=(0, 1), screen=(1, 1), clock=time.monotonic):
        self.kind, self.x, self.y, self.screen, self.clock = kind, x, y, screen, clock
        self.at, self.last, self.touching, self.fingers = {}, None, False, 1
        self.began, self.moved, self.rel, self.wheel, self.out = 0, 0, [0, 0], 0, []
        self.carry = 0
        self.rotation, self.horizontal = 0, 0
        # A pad that is one big button only ever says "left"; where the finger is decides which side it was.
        self.clickpad, self.pushed, self.holding = False, None, None
        self.mt, self.slot, self.slots = True, 0, {}

    def side(self):
        """The button that the person meant by pushing a one-piece touchpad."""
        places = list(self.slots.values()) or [self.at]
        if not self.apple:  # Apple pads have no marked corner.
            line = self.y[1] - (self.y[1] - self.y[0]) * 0.18
            low = [p[ABS_X] for p in places if p.get(ABS_Y, line) > line and ABS_X in p]
            if low:
                return "right" if max(low) > (self.x[0] + self.x[1]) / 2 else "left"
        return "right" if self.fingers == 2 else "left"

    def feed(self, kind, code, number):
        if kind == EV_REL:
            if code in (0, 1):
                self.rel[code] += number
            elif code == 8:
                self.wheel += number
            elif code == 6:
                self.horizontal += number
        elif kind == EV_ABS and code in (ABS_X, ABS_Y):
            self.at[code] = number
        elif kind == EV_ABS and code == MT_SLOT:
            self.slot = number
        elif kind == EV_ABS and code == MT_ID and number < 0:
            self.slots.pop(self.slot, None)
        elif kind == EV_ABS and code in (MT_X, MT_Y) and self.mt:
            self.slots.setdefault(self.slot, {})[code - MT_X] = number
        elif kind == EV_KEY and code == BTN_LEFT and self.clickpad:
            if number in (0, 1):
                self.pushed = number  # The position can follow in the same report.
        elif kind == EV_KEY and (code == BTN_LEFT or code in BUTTONS):
            if number in (0, 1):
                self.out.append(("press" if number else "release",) if code == BTN_LEFT else (BUTTONS[code], number))
        elif kind == EV_KEY and code == BTN_DOUBLETAP:
            self.fingers, self.last = (2 if number else 1), None
            self.moved = 1 << 20
        elif kind == EV_KEY and code == BTN_TOUCH and self.kind != "tablet":
            self.touching, self.last = bool(number), None
            if not number:
                self.slots.clear()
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

    def push(self):
        number, self.pushed = self.pushed, None
        if number:
            self.holding = self.side()
        if self.holding:
            self.out.append((self.holding, number) if self.holding == "right" else ("press" if number else "release",))
        if not number:
            self.holding = None

    def sync(self):
        if self.pushed is not None:
            self.push()
        events, out, self.out = [], self.out, []
        if self.rel != [0, 0]:
            events.append(("move", self.rel[0], self.rel[1]))
            self.rel = [0, 0]
        if self.wheel:
            events.append(("scroll", -self.wheel))
            self.wheel = 0
        if self.horizontal:
            events.append(("hscroll", self.horizontal))
            self.horizontal = 0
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
        events += [("press",) if e == ("touch",) else e for e in out]
        return [Event(self, *e) for e in events]


class Inputs:
    """All input devices. New ones are picked up while running; a removed one is dropped."""

    def __init__(self, screen, folder=Path("/dev/input"), rotation=0, sysfs=Path("/sys/class/input")):
        self.rotation, self.sysfs = rotation, sysfs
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
            absolute = _bits(fd, 0x20 + EV_ABS, 8)
            keys = _bits(fd, 0x20 + EV_KEY, 96)
            props = _bits(fd, 0x09, 4)
            kind = classify(absolute, _bits(fd, 0x20 + EV_REL, 4), keys, props)
            if kind is None:
                os.close(fd)
                continue
            try:
                if kind == "gamepad":
                    device = Gamepad(keys, {axis: _absolute(fd, axis) for axis in absolute})
                elif kind == "keyboard":
                    device = Device()
                    device.kind = kind
                else:
                    x, y = (0, 1), (0, 1)
                    if kind != "mouse":
                        x, y = _absolute(fd, ABS_X)[1:], _absolute(fd, ABS_Y)[1:]
                    device = Pointer(kind, x, y, self.screen)
                    device.rotation = self.rotation
                    device.clickpad = kind == "pad" and PROP_BUTTONPAD in props and BTN_RIGHT not in keys
                    device.mt = PROP_SEMI_MT not in props  # Those report the corners of a box, not fingers.
                    if MT_SLOT in absolute:
                        device.slot = _absolute(fd, MT_SLOT)[0]
            except OSError:
                os.close(fd)
                continue
            device.identify(self.sysfs / path.name / "device")
            self.devices[fd] = path, device

    def resize(self, screen, rotation):
        self.screen, self.rotation = screen, rotation
        for pointer in connected(self, POINTERS):
            pointer.screen, pointer.rotation, pointer.last = screen, rotation, None

    def kinds(self):
        return {pointer.kind for _, pointer in self.devices.values()}

    def read(self, timeout):
        """Read all devices, preserving the source even for synthetic releases."""
        if time.monotonic() - self.scanned > 2:
            self.scan()
        events = []
        ready, _, _ = select.select(list(self.devices), [], [], timeout)
        for fd in ready:
            # Slow drawing lets a fast mouse queue up. Read all of it, but come back to draw in between.
            for _ in range(32):
                try:
                    data = os.read(fd, EVENT.size * 64)
                    if not data:
                        raise OSError
                except BlockingIOError:
                    break
                except OSError:
                    os.close(fd)
                    # A keyboard pulled out with a key down never says that the key came up.
                    events += [self.key(fd, code, 0) for code in sorted(self.down.get(fd, ()))]
                    self.down.pop(fd, None)
                    del self.devices[fd]
                    self.dropped.discard(fd)
                    break
                for _, _, kind, code, number in EVENT.iter_unpack(data[:len(data) // EVENT.size * EVENT.size]):
                    events += self.take(fd, kind, code, number)
        return events

    def take(self, fd, kind, code, number):
        device = self.devices[fd][1]
        if kind == EV_SYN and code == SYN_DROPPED:
            self.dropped.add(fd)
            if device.kind in POINTERS:
                device.slots.clear()
        elif fd in self.dropped:
            # What comes before the next report is incomplete.
            if kind == EV_SYN and code == 0:
                self.dropped.discard(fd)
                events = [self.key(fd, c, 0) for c in _released(fd, self.down.get(fd, set()))]
                if device.kind == "gamepad":
                    events += device.resync(fd)
                return events
        elif device.kind == "gamepad":
            if kind == EV_KEY and code in device.buttons:
                return [self.key(fd, code, number)]
            if kind == EV_ABS and code in device.axes:
                return [device.axis(code, number)]
        elif kind == EV_KEY and (code < 0x100 or device.kind == "keyboard" and code >= 0x160):
            return [self.key(fd, code, number)]
        elif device.kind in POINTERS:
            return device.feed(kind, code, number)
        return []

    def key(self, fd, code, number):
        device = self.devices[fd][1]
        down = self.down.setdefault(fd, set())
        (down.add if number else down.discard)(code)
        if device.kind == "gamepad":
            return Event(device, "button", device.buttons[code], number)
        name = KEYS.get(code, "")
        if name == "shift":
            self.shift = number != 0
        return Event(device, "key", name, code, number)

    def close(self):
        for fd in self.devices:
            os.close(fd)
        self.devices = {}
