"""A person checks the controls reported by each controller."""
import math
import signal
import sys

import inputs
from pages import MessagePage
from ui import ACCENT, BORDER, SELECTION, SURFACE, TEXT as INK, Button, Label, Page, Widget

KEY, KIND, AUTO, GROUP = "gamepad", None, False, "hand"
ANSWERS = {"noProblem": "passed", "somethingWrong": "attention", "stopped": "cancelled"}

TEXT = {
    "gamepad.title": ("ゲームパッド", "Gamepad"),
    "gamepad.about": ("ボタンを押し、スティックとトリガーを動かしてください。青は押しているボタン、薄い青は押したボタンです。",
                      "Press the buttons and move the sticks and triggers. Blue means held, light blue means pressed before."),
    "gamepad.how": ("「終わる」、キーボードの Esc・Enter、または右ボタン (B / ○) を2秒長押しで終了します。",
                    "Click Finish, press Esc or Enter on a keyboard, or hold the right button (B / ○) for 2 seconds."),
    "gamepad.keys": ("「終わる」か、キーボードの Esc・Enter で終了します。",
                     "Click Finish or press Esc or Enter on a keyboard."),
    "gamepad.none": ("ゲームパッドが接続されていません。", "No gamepad is connected."),
    "gamepad.gone": ("接続が切れました", "Disconnected"),
    "gamepad.finish": ("終わる", "Finish"),
    "gamepad.next": ("次のゲームパッド", "Next gamepad"),
    "gamepad.ask": ("手を離したときの位置やボタンの反応などに、おかしい所はありましたか？",
                    "Was anything wrong with the controls, including where the sticks rested?"),
    "gamepad.noProblem": ("問題なし（目視）", "No problem seen"),
    "gamepad.somethingWrong": ("おかしい所がある", "Something is wrong"),
    "gamepad.stopped": ("やめた", "Stopped"),
    "gamepad.answer": ("人の確認", "Answer of the person"),
    "gamepad.pressed": ("押したボタン", "Buttons pressed"),
    "gamepad.axes": ("軸ごとに、現在値・開始時の静止値・動いた範囲を表示します。",
                     "Each axis shows its current value, resting value at start and range reached."),
    "gamepad.lt": ("左トリガー", "Left trigger"),
    "gamepad.rt": ("右トリガー", "Right trigger"),
    "gamepad.padL": ("左パッド", "Left pad"),
    "gamepad.padR": ("右パッド", "Right pad"),
    "gamepad.south": ("下 (A / ×)", "Bottom (A / ×)"),
    "gamepad.east": ("右 (B / ○)", "Right (B / ○)"),
    "gamepad.north": ("上 (Y / △)", "Top (Y / △)"),
    "gamepad.west": ("左 (X / □)", "Left (X / □)"),
    "gamepad.up": ("十字 ↑", "D-pad ↑"),
    "gamepad.down": ("十字 ↓", "D-pad ↓"),
    "gamepad.left": ("十字 ←", "D-pad ←"),
    "gamepad.right": ("十字 →", "D-pad →"),
    "gamepad.select": ("選択", "Select"),
    "gamepad.start": ("開始", "Start"),
    "gamepad.mode": ("モード", "Mode"),
}
LABELS = {"tl": "L1", "tr": "R1", "tl2": "L2", "tr2": "R2", "thumbL": "L3", "thumbR": "R3"}
DECK = {"btn289": "padL", "btn290": "padR", "btn294": "…", "btn704": "L4", "btn705": "R4",
        "btn706": "L5", "btn707": "R5"}


class Controller(Widget):
    def __init__(self, device):
        self.device = device
        self.held, self.pressed = {}, set()
        self.axes = {name: {"rest": v, "min": v, "max": v} for name, v in device.values.items()}
        self.sticks = [pair for pair in (("x", "y"), ("rx", "ry")) if set(pair) <= self.axes.keys()]
        self.others = [name for name in self.axes if not any(name in pair for pair in self.sticks)]

    def take(self, event, now):
        kind, name, value = event
        if kind == "button":
            if value:
                self.held.setdefault(name, now)
                self.pressed.add(name)
            else:
                self.held.pop(name, None)
        elif value is not None:
            axis = self.axes[name]
            axis["min"], axis["max"] = min(axis["min"], value), max(axis["max"], value)

    def record(self):
        return {**self.device.info(), "buttons": list(self.device.buttons.values()),
                "pressed": sorted(self.pressed), "axes": self.axes}

    def label(self, name, t):
        # xpad and hid-steam report BTN_X/Y, aliases for BTN_NORTH/WEST.
        if self.device.xbox:
            name = {"north": "west", "west": "north"}.get(name, name)
        if self.device.name == "Steam Deck" and name in DECK:
            name = DECK[name]
        key = "gamepad." + name
        return t(key) if key in t.table else LABELS.get(name, name.upper())

    def height(self, ui, width):
        self.columns = max(1, min(6, width // ui.px(136)))
        self.across = 2 if width >= ui.px(770) else 1
        self.rows = math.ceil(len(self.device.buttons) / self.columns)
        return (self.rows * ui.px(41) + math.ceil(len(self.sticks) / self.across) * ui.px(116)
                + math.ceil(len(self.others) / self.across) * ui.px(52))

    def reading(self, name, t):
        axis = self.axes[name]
        values = [self.device.values[name], axis["rest"], axis["min"], axis["max"]]
        current, rest, low, high = ("—" if v is None else f"{v:+.3f}" for v in values)
        label = name.upper()
        if name in self.device.triggers and name in ("z", "rz", "hat2X", "hat2Y"):
            label = t("gamepad.lt" if name in ("z", "hat2Y") else "gamepad.rt") + "  " + label
        elif self.device.name == "Steam Deck" and name.startswith(("hat0", "hat1")):
            label = t("gamepad.padL" if name.startswith("hat0") else "gamepad.padR") + "  " + name[-1]
        return f"{label}    {current}    {rest}    [{low}, {high}]"

    def draw(self, ui, box, focused):
        pen, px, left, y = ui.pen, ui.px, box[0], box[1]
        width = (box[2] - left) // self.columns
        for i, name in enumerate(self.device.buttons.values()):
            x, top = left + i % self.columns * width, y + i // self.columns * px(41)
            fill = ACCENT if name in self.held else SELECTION if name in self.pressed else SURFACE
            pen.rectangle((x, top, x + width - px(5), top + px(36)), fill, BORDER)
            pen.text((x + width // 2, top + px(18)), self.label(name, ui.words),
                     SURFACE if name in self.held else INK, ui.fonts.get(14), anchor="mm")
        y += self.rows * px(41)
        width, radius = (box[2] - left) // self.across, px(45)
        font = ui.fonts.get(13)
        for i, pair in enumerate(self.sticks):
            x, cy = left + i % self.across * width + px(54), y + i // self.across * px(116) + px(57)
            pen.ellipse((x - radius, cy - radius, x + radius, cy + radius), SURFACE, BORDER, px(2))
            pen.line((x, cy - radius, x, cy + radius), BORDER)
            pen.line((x - radius, cy, x + radius, cy), BORDER)
            dx, dy = (self.device.values[k] for k in pair)
            if dx is not None and dy is not None:
                scale = (radius - px(5)) / max(1, math.hypot(dx, dy))
                cx, dot_y = round(x + dx * scale), round(cy + dy * scale)
                pen.ellipse((cx - px(5), dot_y - px(5), cx + px(5), dot_y + px(5)), ACCENT)
            for offset, name in zip((-14, 14), pair):
                pen.text((x + px(60), cy + round(offset * ui.scale)), self.reading(name, ui.words), INK, font, anchor="lm")
        y += math.ceil(len(self.sticks) / self.across) * px(116)
        for i, name in enumerate(self.others):
            x, top = left + i % self.across * width, y + i // self.across * px(52)
            pen.text((x + px(6), top), self.reading(name, ui.words), INK, font)
            start, end, top = x + px(6), x + width - px(16), top + px(24)
            pen.rectangle((start, top, end, top + px(10)), SURFACE, BORDER)
            value = self.device.values[name]
            if value:
                origin = start if name in self.device.triggers else (start + end) // 2
                at = origin + int(value * (end - origin))
                pen.rectangle((min(origin, at), top, max(origin, at), top + px(10)), ACCENT)


class GamepadPage(Page):
    refresh = .25

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.started = session, session.clock()
        self.controllers, self.at = {}, 0
        self.lizard = session.path(inputs.LIZARD)
        self.signals = {}

    def title(self):
        return self.t("gamepad.title")

    def add(self, device):
        if device not in self.controllers:
            self.controllers[device] = Controller(device)
        return self.controllers[device]

    def opened(self):
        for device in inputs.connected(self.app.inputs, {"gamepad"}):
            self.add(device)
        if not self.controllers:
            self.session.record(sys.modules[__name__], {"status": "unsupported", "reason": "noGamepad",
                                                        "seconds": 0, "devices": []})
        if self.lizard.exists():
            # Let the UI loop finish its cleanup on a service stop.
            for number in (signal.SIGTERM, signal.SIGHUP):
                self.signals[number] = signal.signal(number, self.stop)
            inputs.lizard_mode(self.lizard, False)

    def stop(self, number, frame):
        self.app.done = True

    def closed(self):
        inputs.lizard_mode(self.lizard, True)
        for number, handler in self.signals.items():
            signal.signal(number, handler)

    def raw(self, event):
        if event[0] in ("button", "axis"):
            pad, now = self.add(event.device), self.session.clock()
            since = pad.held.get("east")
            pad.take(event, now)
            if event == ("button", "east", 0) and since is not None and now - since >= 2:
                self.ask()
            if event[0] == "button" and event[2] == 1:
                self.at = list(self.controllers).index(event.device)
            return True
        if event[0] == "key" and event[1] in ("esc", "enter") and event[3] == 1:
            self.ask()
            return True
        return False

    def body(self):
        connected = inputs.connected(self.app.inputs, {"gamepad"})
        for device in connected:
            self.add(device)
        if not self.controllers:
            return [Label(self.t("gamepad.none"))]
        now = self.session.clock()
        for pad in self.controllers.values():
            if "east" in pad.held and now - pad.held["east"] >= 2:
                self.app.post(self.ask)
                break
        pad = list(self.controllers.values())[self.at]
        device = pad.device
        title = f"{self.at + 1} / {len(self.controllers)}    {device.connection.upper()}    {device.name or ''}"
        if device not in connected:
            title += "   " + self.t("gamepad.gone")
        how = "gamepad.how" if "east" in device.buttons.values() else "gamepad.keys"
        widgets = [Label(self.t("gamepad.about"), 14, "dim", 1), Label(self.t(how), 14, "dim", 3),
                   Label(title, 17, "accent", 2)]
        if pad.axes:
            widgets.append(Label(self.t("gamepad.axes"), 13, "dim", 1))
        return widgets + [pad]

    def buttons(self):
        if not self.controllers:
            return super().buttons()
        buttons = [Button(self.t("gamepad.next"), self.next, "next")] if len(self.controllers) > 1 else []
        return buttons + [Button(self.t("gamepad.finish"), self.ask, "finish", primary=True)]

    def next(self):
        self.at = (self.at + 1) % len(self.controllers)
        self.app.scroll = 0

    def ask(self):
        if self.app.page is not self:
            return
        if not self.controllers:
            self.app.back()
            return
        for pad in self.controllers.values():
            pad.held.clear()  # Releases go to the question.
        answers = [Button(self.t("gamepad." + a), lambda a=a: self.answer(a), a) for a in ANSWERS]
        self.app.open(MessagePage(self.app, self.title(), self.t("gamepad.ask"), answers))

    def answer(self, answer):
        self.session.record(sys.modules[__name__], {
            "status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
            "answer": answer, "devices": [pad.record() for pad in self.controllers.values()]})
        self.app.close(self)


def page(app, session):
    return GamepadPage(app, session)


def lines(record, t):
    if record.get("reason") == "noGamepad":
        return [(t("gamepad.title"), t("gamepad.none"), "dim")]
    rows = [(t("gamepad.answer"), t("gamepad." + record["answer"]), "")]
    for i, device in enumerate(record["devices"], 1):
        rows.append((f"{i}  {t('gamepad.pressed')}", f"{len(device['pressed'])} / {len(device['buttons'])}", ""))
    return rows
