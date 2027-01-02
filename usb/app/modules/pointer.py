"""Mouse, touchpad and touchscreen: the whole screen is a grid that changes color where the pointer has been."""
import sys

from PIL import Image, ImageDraw

import inputs
from pages import MessagePage
from ui import ACCENT, BORDER, DANGER, DIM, GOOD, SELECTION, SURFACE, TEXT as INK, WINDOW, Button, Page, wrap

KEY, KIND, AUTO, GROUP = "pointer", None, False, "hand"

COLUMNS, ROWS = 12, 8
EDGE = 0.02  # A finger cannot reach the very last pixel.
ANSWERS = {"noProblem": "passed", "somethingWrong": "attention", "stopped": "cancelled"}

TEXT = {
    "pointer.title": ("マウス・タッチ", "Mouse and touch"),
    "pointer.about": ("マウス・タッチパッド・タッチ画面を動かして、全部のマスを塗り、左右のボタンを押してください。",
                      "Move the mouse, touchpad or finger over every square and press both buttons."),
    "pointer.how": ("終わる: 「終わる」を押すか、Esc キー。ボタンが一体のタッチパッドは、右下か 2 本指で押すと「右」になります。",
                    "To finish, press Finish or Esc. On a one-piece touchpad, push the lower right corner or use two fingers for the right button."),
    "pointer.mouse": ("マウス", "Mouse"),
    "pointer.pad": ("タッチパッド", "Touchpad"),
    "pointer.screen": ("タッチ画面", "Touchscreen"),
    "pointer.tablet": ("タブレット", "Tablet"),
    "pointer.left": ("左ボタン", "Left"),
    "pointer.right": ("右ボタン", "Right"),
    "pointer.middle": ("中央ボタン", "Middle"),
    "pointer.side": ("サイドボタン", "Side"),
    "pointer.extra": ("追加ボタン", "Extra"),
    "pointer.vertical": ("縦スクロール", "Vertical wheel"),
    "pointer.horizontal": ("横スクロール", "Horizontal wheel"),
    "pointer.unused": ("未確認", "Not tried"),
    "pointer.count": ("通ったマス {visited} / {total}", "Squares reached: {visited} of {total}"),
    "pointer.finish": ("終わる", "Finish"),
    "pointer.ask": ("動きとボタンに、おかしい所はありましたか？", "Was anything wrong with the pointer or the buttons?"),
    "pointer.noProblem": ("問題なし（目視）", "No problem seen"),
    "pointer.somethingWrong": ("おかしい所がある", "Something is wrong"),
    "pointer.stopped": ("やめた", "Stopped"),
    "pointer.answer": ("人の確認", "Answer of the person"),
    "pointer.cells": ("通ったマス", "Squares reached"),
    "pointer.edges": ("届いた画面の端", "Screen edges reached"),
    "pointer.buttons": ("ボタンを押した回数（左・右）", "Button presses (left, right)"),
}


BUTTONS = ("left", "right", "middle", "side", "extra")
EDGES = ("left", "right", "top", "bottom")


class Usage:
    def __init__(self, size):
        self.visited, self.edges, self.down = set(), set(), set()
        self.counts = dict.fromkeys((*BUTTONS, "vertical", "horizontal"), 0)
        self.pressing = False
        # One bit per pixel keeps the cost independent of the length of the path.
        self.trail = Image.new("1", size)
        self.line = ImageDraw.Draw(self.trail)

    def record(self):
        return {"used": True, "cellsVisited": len(self.visited), "cellsTotal": COLUMNS * ROWS,
                "edgesReached": [e for e in EDGES if e in self.edges],
                **{name + "Presses": self.counts[name] for name in BUTTONS},
                "verticalSteps": self.counts["vertical"], "horizontalSteps": self.counts["horizontal"]}


def description(device, t):
    return "  ".join(filter(None, (t("pointer." + device.kind), device.connection.upper(), device.name)))


class PointerPage(Page):
    fullscreen = True
    refresh = 2  # Show newly connected devices before they move.

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.started = session, session.clock()
        self.width, self.height = app.screen.width, app.screen.height
        self.visited, self.edges = set(), set()
        self.clicks = {"left": 0, "right": 0}
        self.devices, self.current, self.button = {}, None, None
        self.active = Usage((self.width, self.height))
        self.text = []

    @property
    def trail(self):
        return self.active.trail

    def unused(self):
        return [d for d in inputs.connected(self.app.inputs, inputs.POINTERS) if d not in self.devices]

    def paint(self, pen, box, ui):
        wide, tall = self.width / COLUMNS, self.height / ROWS
        for column in range(COLUMNS):
            for row in range(ROWS):
                pen.rectangle((int(column * wide), int(row * tall), int((column + 1) * wide) - 1,
                               int((row + 1) * tall) - 1),
                              SELECTION if (column, row) in self.active.visited else WINDOW, BORDER)
        pen.bitmap((0, 0), self.trail, ACCENT)
        thick = ui.px(8)
        for name, area in (("left", (0, 0, thick, self.height)), ("top", (0, 0, self.width, thick)),
                           ("right", (self.width - thick, 0, self.width, self.height)),
                           ("bottom", (0, self.height - thick, self.width, self.height))):
            pen.rectangle(area, GOOD if name in self.active.edges else DANGER)
        px, middle = ui.px, self.width // 2
        width = min(self.width - px(64), px(930))
        if not self.text:
            self.text = [(wrap(self.t("pointer." + key), ui.fonts.get(size), width), size)
                         for key, size in (("title", 20), ("about", 14), ("how", 13))]
        heading = sum(len(lines) * px(size * 1.45) + px(4) for lines, size in self.text)
        y = (self.height - heading - px(252)) // 2
        # Keep the grid visible behind the instructions.
        def caption(text, top, color, size):
            pen.text((middle, top), text, color, ui.fonts.get(size), anchor="ma", stroke_width=px(2), stroke_fill=WINDOW)

        for found, size in self.text:
            for words in found:
                caption(words, y, INK, size)
                y += px(size * 1.45)
            y += px(4)
        active = self.active
        if self.current:
            number = list(self.devices).index(self.current) + 1
            name = f"{number}   " + description(self.current, self.t)
            caption(name, y, ACCENT, 15)
        y += px(25)
        count = self.t("pointer.count", visited=len(active.visited), total=COLUMNS * ROWS)
        caption(count, y, INK, 15)
        y += px(29)
        for row in (BUTTONS, ("vertical", "horizontal")):
            step = width // len(row)
            for i, name in enumerate(row):
                x = middle - width // 2 + step * i
                held, value = name in active.down, active.counts[name]
                pen.rectangle((x, y, x + step - px(4), y + px(46)),
                              ACCENT if held else SELECTION if value else WINDOW, BORDER)
                for dy, text in ((13, self.t("pointer." + name)), (33, str(value) if value else self.t("pointer.unused"))):
                    pen.text((x + step // 2, y + px(dy)), text, SURFACE if held else INK if value else DIM,
                             ui.fonts.get(14), anchor="mm")
            y += px(51)
        others = [self.t("pointer.unused") + "    " + description(d, self.t) for d in self.unused()]
        for i, (d, usage) in enumerate(self.devices.items(), 1):
            if d and d is not self.current:
                others.append(f"{i}   {description(d, self.t)}    {len(usage.visited)} / {COLUMNS * ROWS}")
        # Cycle through extra names without moving Finish under a finger.
        start = int(ui.clock() / 4) * 2 % len(others) if len(others) > 2 else 0
        for i, text in enumerate((others[start:] + others[:start])[:2]):
            caption(text, y + i * px(21), DIM, 13)
        y += px(50)
        finish = Button(self.t("pointer.finish"), self.ask, primary=True)
        left = middle - finish.width(ui) // 2
        self.button = (left, y, left + finish.width(ui), y + finish.height(ui, 0))
        finish.draw(ui, self.button, False)
        x, y = (int(v) for v in self.app.cursor)
        radius = ui.px(7)
        pen.ellipse((x - radius, y - radius, x + radius, y + radius), None, INK, ui.px(2))

    def reach(self, x, y):
        cell = int(x * COLUMNS / self.width), int(y * ROWS / self.height)
        self.visited.add(cell)
        self.active.visited.add(cell)
        near_x, near_y = self.width * EDGE, self.height * EDGE
        for name, there in (("left", x <= near_x), ("right", x >= self.width - 1 - near_x),
                            ("top", y <= near_y), ("bottom", y >= self.height - 1 - near_y)):
            if there:
                self.edges.add(name)
                self.active.edges.add(name)

    def travel(self, start, end, draw):
        if draw:
            self.active.line.line((*start, *end), 1, self.app.px(3))
            # A fast move reports points far apart; the squares between them were crossed too.
            steps = int(max(abs(end[0] - start[0]) * COLUMNS / self.width,
                            abs(end[1] - start[1]) * ROWS / self.height) * 4)
            for i in range(1, steps):
                self.reach(*(a + (b - a) * i / steps for a, b in zip(start, end)))
        self.reach(*end)

    def over_button(self):
        x, y = self.app.cursor
        box = self.button
        return bool(box) and box[0] <= x < box[2] and box[1] <= y < box[3]

    def raw(self, event):
        kind = event[0]
        if kind == "key":
            _, name, _, down = event
            if name in ("f12", "print"):
                return False
            if down == 1 and name in ("esc", "enter", "space"):
                self.ask()
            return True
        if kind not in ("move", "to", "press", "release", "scroll", "hscroll", *BUTTONS):
            return False
        device = getattr(event, "device", None)
        if device and device.kind not in inputs.POINTERS:
            return False
        if device not in self.devices:
            if kind == "release" or kind in BUTTONS and not event[1]:
                return True
            self.devices[device] = Usage((self.width, self.height)) if self.devices else self.active
        self.current, self.active = device, self.devices[device]
        active = self.active
        if kind in ("move", "to"):
            start = tuple(self.app.cursor)
            if kind == "move":
                self.app.move_to(start[0] + event[1], start[1] + event[2])
            else:
                self.app.move_to(event[1], event[2])
            # A finger that lands somewhere else did not travel there.
            self.travel(start, tuple(self.app.cursor), kind == "move" or "left" in active.down)
        elif kind in ("scroll", "hscroll"):
            active.counts["vertical" if kind == "scroll" else "horizontal"] += abs(event[1])
        else:
            name = "left" if kind in ("press", "release") else kind
            if kind == "press" or kind in BUTTONS and event[1]:
                active.down.add(name)
                active.counts[name] += 1
                if name in self.clicks:
                    self.clicks[name] += 1
                if name == "left":
                    active.pressing = self.over_button()
                    self.reach(*self.app.cursor)
            else:
                active.down.discard(name)
                if name == "left":
                    if active.pressing and self.over_button():
                        self.ask()
                    active.pressing = False
        return True

    def ask(self):
        for usage in self.devices.values():
            usage.down.clear()
            usage.pressing = False
        answers = [Button(self.t("pointer." + a), lambda a=a: self.answer(a), a) for a in ANSWERS]
        self.app.open(MessagePage(self.app, self.t("pointer.title"), self.t("pointer.ask"), answers))

    def record(self, answer):
        found = self.app.inputs.kinds() if self.app.inputs else set()
        devices = [{**d.info(), **usage.record()} for d, usage in self.devices.items() if d]
        devices += [{**d.info(), "used": False} for d in self.unused()]
        return {"status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
                "answer": answer, "cellsVisited": len(self.visited), "cellsTotal": COLUMNS * ROWS,
                "edgesReached": [e for e in EDGES if e in self.edges],
                "leftPresses": self.clicks["left"], "rightPresses": self.clicks["right"],
                "touchDevices": sorted(found & {"pad", "tablet", "screen"}), "devices": devices}

    def answer(self, answer):
        self.session.record(sys.modules[__name__], self.record(answer))
        self.app.back()
        self.app.back()


def page(app, session):
    return PointerPage(app, session)


def partly(record):
    devices = record.get("devices", [])
    buttons = ["leftPresses", "rightPresses"]
    if devices and all(d["kind"] == "screen" for d in devices):
        buttons = []  # A finger has no right button.
    # Many laptops list a mouse that does not exist beside the touchpad, so an unused mouse proves nothing.
    return (len(record.get("edgesReached", EDGES)) < len(EDGES) or any(record.get(b) == 0 for b in buttons)
            or any(not d["used"] and d["kind"] != "mouse" for d in devices))


def lines(record, t):
    tone = {"passed": "good", "attention": "warning"}.get(record["status"], "")
    rows = [(t("pointer.answer"), t("pointer." + record["answer"]), tone),
           (t("pointer.cells"), f"{record['cellsVisited']} / {record['cellsTotal']}", ""),
           (t("pointer.edges"), f"{len(record['edgesReached'])} / 4", ""),
           (t("pointer.buttons"), f"{record['leftPresses']}, {record['rightPresses']}", "")]
    for i, device in enumerate(record.get("devices", []), 1):
        name = f"{i}  " + t("pointer." + device["kind"]) + "  " + device["connection"].upper()
        value = (t("pointer.count", visited=device["cellsVisited"], total=device["cellsTotal"])
                 if device["used"] else t("pointer.unused"))
        rows.append((name, value, ""))
    return rows
