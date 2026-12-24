"""Mouse, touchpad and touchscreen: the whole screen is a grid that changes color where the pointer has been."""
import sys

from PIL import Image, ImageDraw

from pages import MessagePage
from ui import ACCENT, BORDER, DANGER, GOOD, SELECTION, SURFACE, TEXT as INK, WINDOW, Button, Page, wrap

KEY, KIND, AUTO, GROUP = "pointer", None, False, "hand"

COLUMNS, ROWS = 12, 8
EDGE = 0.02  # A finger cannot reach the very last pixel.
ANSWERS = {"noProblem": "passed", "somethingWrong": "attention", "stopped": "cancelled"}

TEXT = {
    "pointer.title": ("マウス・タッチ", "Mouse and touch"),
    "pointer.about": ("マウス・タッチパッド・タッチ画面を動かして、全部のマスを塗り、左右のボタンを押してください。",
                      "Move the mouse, touchpad or finger over every square and press both buttons."),
    "pointer.how": ("終わる: 「終わる」を押すか、Esc キー。一体型のタッチパッドは、右クリックが左として届くことがあります。",
                    "To finish, press Finish or Esc. A touchpad without separate buttons may send a right click as left."),
    "pointer.left": ("左ボタン {count}回", "Left button: {count}"),
    "pointer.right": ("右ボタン {count}回", "Right button: {count}"),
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


class PointerPage(Page):
    fullscreen = True

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.started = session, session.clock()
        self.width, self.height = app.screen.width, app.screen.height
        # The path is kept as one bit per pixel, so a redraw costs the same however long the person has drawn.
        self.trail = Image.new("1", (self.width, self.height))
        self.line = ImageDraw.Draw(self.trail)
        self.visited, self.edges = set(), set()
        self.clicks = {"left": 0, "right": 0}
        self.down, self.button, self.pressing = set(), None, False
        self.text = []  # (words, size), wrapped once: measuring text is the slow part of a redraw.

    def paint(self, pen, box, ui):
        wide, tall = self.width / COLUMNS, self.height / ROWS
        for column in range(COLUMNS):
            for row in range(ROWS):
                pen.rectangle((int(column * wide), int(row * tall), int((column + 1) * wide) - 1,
                               int((row + 1) * tall) - 1),
                              SELECTION if (column, row) in self.visited else WINDOW, BORDER)
        pen.bitmap((0, 0), self.trail, ACCENT)
        thick = ui.px(8)
        for name, area in (("left", (0, 0, thick, self.height)), ("top", (0, 0, self.width, thick)),
                           ("right", (self.width - thick, 0, self.width, self.height)),
                           ("bottom", (0, self.height - thick, self.width, self.height))):
            pen.rectangle(area, GOOD if name in self.edges else DANGER)
        middle = self.width // 2
        y = self.height // 2 - ui.px(110)
        if not self.text:
            self.text = [(wrap(self.t("pointer." + key), ui.fonts.get(size), self.width - ui.px(64)), size)
                         for key, size in (("title", 20), ("about", 14), ("how", 13))]
        for found, size in self.text:
            for words in found:
                pen.text((middle, y), words, INK, ui.fonts.get(size), anchor="ma")
                y += ui.px(size * 1.45)
            y += ui.px(4)
        font = ui.fonts.get(16)
        pen.text((middle, y), self.t("pointer.count", visited=len(self.visited), total=COLUMNS * ROWS), INK, font,
                 anchor="ma")
        y += ui.px(30)
        for name, left, right in (("left", middle - ui.px(190), middle - ui.px(10)),
                                  ("right", middle + ui.px(10), middle + ui.px(190))):
            held = name in self.down
            pen.rectangle((left, y, right, y + ui.px(36)),
                          ACCENT if held else SELECTION if self.clicks[name] else SURFACE, BORDER)
            pen.text(((left + right) // 2, y + ui.px(18)), self.t("pointer." + name, count=self.clicks[name]),
                     SURFACE if held else INK, font, anchor="mm")
        y += ui.px(46)
        finish = Button(self.t("pointer.finish"), self.ask, primary=True)
        left = middle - finish.width(ui) // 2
        self.button = (left, y, left + finish.width(ui), y + finish.height(ui, 0))
        finish.draw(ui, self.button, False)
        x, y = (int(v) for v in self.app.cursor)
        radius = ui.px(7)
        pen.ellipse((x - radius, y - radius, x + radius, y + radius), None, INK, ui.px(2))

    def reach(self, x, y):
        self.visited.add((int(x * COLUMNS / self.width), int(y * ROWS / self.height)))
        near_x, near_y = self.width * EDGE, self.height * EDGE
        for name, there in (("left", x <= near_x), ("right", x >= self.width - 1 - near_x),
                            ("top", y <= near_y), ("bottom", y >= self.height - 1 - near_y)):
            if there:
                self.edges.add(name)

    def travel(self, start, end, draw):
        if draw:
            self.line.line((*start, *end), 1, self.app.px(3))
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
        elif kind in ("move", "to"):
            start = tuple(self.app.cursor)
            if kind == "move":
                self.app.move_to(start[0] + event[1], start[1] + event[2])
            else:
                self.app.move_to(event[1], event[2])
            # A finger that lands somewhere else did not travel there.
            self.travel(start, tuple(self.app.cursor), kind == "move" or "left" in self.down)
        elif kind == "press":
            self.down.add("left")
            self.clicks["left"] += 1
            self.pressing = self.over_button()
            self.reach(*self.app.cursor)
        elif kind == "release":
            self.down.discard("left")
            if self.pressing and self.over_button():
                self.ask()
            self.pressing = False
        elif kind == "right":
            if event[1]:
                self.down.add("right")
                self.clicks["right"] += 1
            else:
                self.down.discard("right")
        return True

    def ask(self):
        self.down, self.pressing = set(), False
        answers = [Button(self.t("pointer." + a), lambda a=a: self.answer(a), a) for a in ANSWERS]
        self.app.open(MessagePage(self.app, self.t("pointer.title"), self.t("pointer.ask"), answers))

    def record(self, answer):
        found = self.app.inputs.kinds() if self.app.inputs else set()
        return {"status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
                "answer": answer, "cellsVisited": len(self.visited), "cellsTotal": COLUMNS * ROWS,
                "edgesReached": [e for e in ("left", "right", "top", "bottom") if e in self.edges],
                "leftPresses": self.clicks["left"], "rightPresses": self.clicks["right"],
                # "mouse" is left out: the input code calls every other device that, keyboards too.
                "touchDevices": sorted(found - {"mouse"})}

    def answer(self, answer):
        self.session.record(sys.modules[__name__], self.record(answer))
        self.app.back()
        self.app.back()


def page(app, session):
    return PointerPage(app, session)


def lines(record, t):
    tone = {"passed": "good", "attention": "warning"}.get(record["status"], "")
    return [(t("pointer.answer"), t("pointer." + record["answer"]), tone),
            (t("pointer.cells"), f"{record['cellsVisited']} / {record['cellsTotal']}", ""),
            (t("pointer.edges"), f"{len(record['edgesReached'])} / 4", ""),
            (t("pointer.buttons"), f"{record['leftPresses']}, {record['rightPresses']}", "")]
