"""One fixed choice for each surface. The list is also the review and correction screen."""
import sys

from pages import may_leave
from ui import Button, Label, Page, Row

KEY, KIND, AUTO, GROUP = "looks", None, False, "hand"

PARTS = ("cover", "screen", "deck", "base", "edges", "hinges", "feet", "adapter")
MARKS = ("clear", "small", "large", "crack", "skip")
TEXT = {
    "looks.title": ("外観の記録", "Cosmetic condition"),
    "looks.about": ("各部を目で見て選んでください。数字キーでも答えられます。",
                    "Inspect each part. Tap a choice or press its number."),
    "looks.cover": ("天板", "Top cover"),
    "looks.screen": ("画面の表面", "Screen surface"),
    "looks.deck": ("キーボード面", "Keyboard deck"),
    "looks.base": ("底面", "Bottom"),
    "looks.edges": ("角・ふち", "Corners and edges"),
    "looks.hinges": ("ヒンジ", "Hinges"),
    "looks.feet": ("ねじ・ゴム足", "Screws and feet"),
    "looks.adapter": ("AC アダプター", "AC adapter"),
    "looks.clear": ("目立つ傷なし", "No obvious scratches"),
    "looks.small": ("小さな傷", "Small scratch"),
    "looks.large": ("大きな傷", "Large scratch"),
    "looks.crack": ("割れ・欠け", "Crack or chip"),
    "looks.skip": ("確かめない", "Not checked"),
    "looks.yes": ("あり", "Included"),
    "looks.no": ("なし", "Absent"),
    "looks.review": ("行を選ぶと直せます。", "Select a row to change an answer."),
    "looks.previous": ("前の項目", "Previous part"),
    "looks.save": ("記録する", "Record"),
}


def present(session):
    return True


def partly(record):
    return "skip" in record.get("answers", {}).values()


def lines(record, t):
    rows = []
    for key in PARTS:
        answer = record["answers"][key]
        tone = "warning" if answer in ("large", "crack") else "dim" if answer == "skip" else ""
        rows.append((t("looks." + key), t("looks." + answer), tone))
    return rows


class LooksPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.start = session, session.clock()
        self.answers, self.index = {}, 0

    def title(self):
        return self.t("looks.title")

    def choices(self):
        return ("yes", "no", "skip") if PARTS[self.index] == "adapter" else MARKS

    def body(self):
        if self.index == len(PARTS):
            rows = [Row(label, value, tone, id=key, action=lambda i=i: self.move(i))
                    for i, (key, (label, value, tone)) in enumerate(zip(PARTS, lines({"answers": self.answers}, self.t)))]
            return [Label(self.t("looks.review"))] + rows
        part = self.t("looks." + PARTS[self.index])
        rows = [Label(self.t("looks.about"), tone="dim"), Label(f"{self.index + 1} / {len(PARTS)}    {part}", 24)]
        for i, choice in enumerate(self.choices(), 1):
            rows.append(Row(f"{i}    {self.t('looks.' + choice)}", id=choice, action=lambda c=choice: self.answer(c)))
        return rows

    def raw(self, event):
        if event[0] == "key" and self.index < len(PARTS) and event[1] in ("1", "2", "3", "4", "5") and event[3] == 1:
            i = int(event[1]) - 1
            if i < len(self.choices()):
                self.answer(self.choices()[i])
            return True
        return False

    def back(self):
        return may_leave(self, self.answers)

    def move(self, index):
        self.index = index
        self.app.focus, self.app.scroll, self.app.hits = None, 0, []

    def answer(self, choice):
        editing = len(self.answers) == len(PARTS)
        self.answers[PARTS[self.index]] = choice
        self.move(len(PARTS) if editing else self.index + 1)

    def buttons(self):
        buttons = super().buttons()
        if self.index == len(PARTS):
            buttons.append(Button(self.t("looks.save"), self.save, "save", primary=True))
        elif self.index:
            buttons.append(Button(self.t("looks.previous"), lambda: self.move(self.index - 1), "previous"))
        return buttons

    def save(self):
        damage = any(v in ("large", "crack") for v in self.answers.values())
        checked = any(v != "skip" for v in self.answers.values())
        status = "attention" if damage else "passed"
        self.session.record(sys.modules[__name__], {
            "status": status if checked else "cancelled", "by": "person",
            "seconds": int(self.session.clock() - self.start), "answers": dict(self.answers)})
        self.app.close(self)


page = LooksPage
