"""Fills the whole screen with one color after another. A person looks for dead dots, uneven light and lines."""
import sys

from pages import MessagePage
from ui import Button, Label, Page

KEY, KIND, AUTO, GROUP = "screen", None, False, "hand"

COLORS = (("white", (255, 255, 255)), ("black", (0, 0, 0)), ("red", (255, 0, 0)), ("green", (0, 255, 0)),
          ("blue", (0, 0, 255)), ("gray", (128, 128, 128)))
ANSWERS = {"noneFound": "passed", "somethingSeen": "attention", "stopped": "cancelled"}

TEXT = {
    "screen.title": ("画面の表示", "The screen"),
    "screen.about": ("画面全体を白・黒・赤・緑・青・灰の順に塗ります。点の抜け、明るさのむら、線が無いかを目で見てください。",
                     "Fills the screen with white, black, red, green, blue and gray. Look for dead dots, "
                     "uneven light and lines."),
    "screen.how": ("どれかのキーかクリックで次の色へ進みます。Esc でここへ戻ります。画面の汚れは先に拭いてください。",
                   "Any key or a click shows the next color. Esc comes back here. Wipe the screen first."),
    "screen.ask": ("気になる所はありましたか？", "Did you see anything wrong?"),
    "screen.noneFound": ("見つからなかった", "Nothing found"),
    "screen.somethingSeen": ("気になる所がある", "Something is wrong"),
    "screen.stopped": ("やめた", "Stopped"),
    "screen.answer": ("人の確認（目視）", "Seen by the person"),
    "screen.size": ("調べた画面の大きさ", "Screen size looked at"),
}


class ColorPage(Page):
    fullscreen = True

    def __init__(self, app, done):
        super().__init__(app)
        self.done, self.at = done, 0

    def paint(self, pen, box, ui):
        pen.rectangle(box, COLORS[self.at][1])

    def raw(self, event):
        if event[0] == "key":
            _, name, _, down = event
            if down != 1:  # A held key must not run through the colors.
                return True
            if name == "esc":
                self.app.back()
                return True
        elif event[0] != "press":
            return False  # Moving the mouse needs no redraw.
        if self.at + 1 < len(COLORS):
            self.at += 1
        else:
            self.app.back()
            self.done()
        return True


class ScreenPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.started = session, session.clock()

    def title(self):
        return self.t("screen.title")

    def body(self):
        return [Label(self.t("screen.about")), Label(self.t("screen.how"), 14, "dim")]

    def buttons(self):
        return super().buttons() + [Button(self.t("ui.start"), self.start, "start", primary=True)]

    def start(self):
        self.app.open(ColorPage(self.app, self.ask))

    def ask(self):
        answers = [Button(self.t("screen." + a), lambda a=a: self.answer(a), a) for a in ANSWERS]
        self.app.open(MessagePage(self.app, self.title(), self.t("screen.ask"), answers))

    def answer(self, answer):
        self.session.record(sys.modules[__name__], {
            "status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
            "answer": answer, "colors": [name for name, _ in COLORS],
            "widthPixels": self.app.screen.width, "heightPixels": self.app.screen.height})
        self.app.back()
        self.app.back()


def page(app, session):
    return ScreenPage(app, session)


def lines(record, t):
    tone = {"passed": "good", "attention": "warning"}.get(record["status"], "")
    return [(t("screen.answer"), t("screen." + record["answer"]), tone),
            (t("screen.size"), f"{record['widthPixels']} × {record['heightPixels']}", "")]
