"""Every key lights up in a picture of the keyboard when it is pressed. A person says whether all keys work.

Keys are told apart by their evdev code (the place on the keyboard), not by the character they would type.
"""
import sys

import inputs
from pages import MessagePage
from ui import ACCENT, BORDER, DANGER, SURFACE, TEXT as INK, Button, Label, Page, Widget

KEY, KIND, AUTO, GROUP = "keyboard", None, False, "hand"

HOLD_S = 2  # Esc or Enter held this long ends the test. Two keys, so that one broken key does not trap the person.
STUCK_S = 5  # A key held this long is shown as stuck.
FINISH = (1, 28)
PRESSED, JIS_ONLY = (185, 228, 196), {89, 92, 93, 94, 124}


def _row(x, y, *keys):
    """keys are (code, label) or (code, label, width); code None leaves a gap."""
    found = []
    for code, label, *width in keys:
        wide = width[0] if width else 1
        if code is not None:
            found.append((code, label, x, y, wide, 1))
        x += wide
    return found


def _run(first, labels):
    return [(first + i, label) for i, label in enumerate(labels)]


_TOP = _row(0, 0, (1, "Esc"), (None, ""), *_run(59, ("F1", "F2", "F3", "F4")), (None, "", .5),
            *_run(63, ("F5", "F6", "F7", "F8")), (None, "", .5),
            (67, "F9"), (68, "F10"), (87, "F11"), (88, "F12"))
_NAV = (_row(15.25, 0, (99, "PrSc"), (70, "ScLk"), (119, "Paus"))
        + _row(15.25, 1.25, (110, "Ins"), (102, "Home"), (104, "PgUp"))
        + _row(15.25, 2.25, (111, "Del"), (107, "End"), (109, "PgDn"))
        + _row(16.25, 4.25, (103, "↑"))
        + _row(15.25, 5.25, (105, "←"), (108, "↓"), (106, "→")))
NUMPAD = (_row(18.5, 1.25, (69, "Num"), (98, "/"), (55, "*"), (74, "-"))
          + _row(18.5, 2.25, (71, "7"), (72, "8"), (73, "9"))
          + _row(18.5, 3.25, (75, "4"), (76, "5"), (77, "6"))
          + _row(18.5, 4.25, (79, "1"), (80, "2"), (81, "3"))
          + _row(18.5, 5.25, (82, "0", 2), (83, "."))
          + [(78, "+", 21.5, 2.25, 1, 2), (96, "Ent", 21.5, 4.25, 1, 2)])
_DIGITS = _run(2, "1234567890")
_Q, _A, _Z = _run(16, "QWERTYUIOP"), _run(30, "ASDFGHJKL"), _run(44, "ZXCVBNM")

LAYOUTS = {
    "jis109": _TOP + _NAV + NUMPAD
    + _row(0, 1.25, (41, "半/全"), *_DIGITS, (12, "-"), (13, "^"), (124, "¥"), (14, "BS"))
    + _row(0, 2.25, (15, "Tab", 1.5), *_Q, (26, "@"), (27, "["))
    + [(28, "Enter", 13.5, 2.25, 1.5, 2)]
    + _row(0, 3.25, (58, "Caps", 1.5), *_A, (39, ";"), (40, ":"), (43, "]"))
    + _row(0, 4.25, (42, "Shift", 2.25), *_Z, (51, ","), (52, "."), (53, "/"), (89, "ろ"), (54, "Shift", 1.75))
    + _row(0, 5.25, (29, "Ctrl", 1.5), (125, "Win", 1.25), (56, "Alt", 1.25), (94, "無変", 1.25), (57, "Space", 3.25),
           (92, "変換", 1.25), (93, "かな", 1.25), (100, "Alt"), (126, "Win"), (127, "Menu"), (97, "Ctrl")),
    "us104": _TOP + _NAV + NUMPAD
    + _row(0, 1.25, (41, "`"), *_DIGITS, (12, "-"), (13, "="), (14, "BS", 2))
    + _row(0, 2.25, (15, "Tab", 1.5), *_Q, (26, "["), (27, "]"), (43, "\\", 1.5))
    + _row(0, 3.25, (58, "Caps", 1.75), *_A, (39, ";"), (40, "'"), (28, "Enter", 2.25))
    + _row(0, 4.25, (42, "Shift", 2.25), *_Z, (51, ","), (52, "."), (53, "/"), (54, "Shift", 2.75))
    + _row(0, 5.25, (29, "Ctrl", 1.25), (125, "Win", 1.25), (56, "Alt", 1.25), (57, "Space", 6.25),
           (100, "Alt", 1.25), (126, "Win", 1.25), (127, "Menu", 1.25), (97, "Ctrl", 1.25)),
}
_MAC_ARROWS = [(105, "←", 12, 5.25, 1, 1), (103, "↑", 13, 5.25, 1, .5),
                (108, "↓", 13, 5.75, 1, .5), (106, "→", 14, 5.25, 1, 1)]
_MAC_TOP = _row(0, 0, (1, "Esc", 1.5), *((code, label, 1.125) for code, label, *_ in _TOP[1:]))
_MAC_NAMES = {56: "LOpt", 100: "ROpt", 125: "LCmd", 126: "RCmd"}
# HID LANG1/LANG2 are 122/123. applespi reports the same keys as 93/94.
_MAC_JIS = {93: 122, 94: 123}
LAYOUTS["macJis"] = (
    _MAC_TOP + _MAC_ARROWS
    + _row(0, 1.25, *_DIGITS, (12, "-"), (13, "^"), (124, "¥"), (14, "Delete", 2))
    + _row(0, 2.25, (15, "Tab", 1.5), *_Q, (26, "@"), (27, "["))
    + [(28, "Return", 13.5, 2.25, 1.5, 2)]
    + _row(0, 3.25, (29, "Ctrl", 1.5), *_A, (39, ";"), (40, ":"), (43, "]"))
    + _row(0, 4.25, (42, "Shift", 2.25), *_Z, (51, ","), (52, "."), (53, "/"), (89, "ろ"), (54, "Shift", 1.75))
    + _row(0, 5.25, (58, "Caps"), (56, "Opt"), (125, "Cmd", 1.25), (123, "英数", 1.25), (57, "Space", 4),
           (122, "かな", 1.25), (126, "Cmd", 1.25), (0x1d0, "Fn")))
LAYOUTS["macUs"] = (
    _MAC_TOP + _MAC_ARROWS
    + _row(0, 1.25, (41, "`"), *_DIGITS, (12, "-"), (13, "="), (14, "Delete", 2))
    + _row(0, 2.25, (15, "Tab", 1.5), *_Q, (26, "["), (27, "]"), (43, "\\", 1.5))
    + _row(0, 3.25, (58, "Caps", 1.75), *_A, (39, ";"), (40, "'"), (28, "Return", 2.25))
    + _row(0, 4.25, (42, "Shift", 2.25), *_Z, (51, ","), (52, "."), (53, "/"), (54, "Shift", 2.75))
    + _row(0, 5.25, (0x1d0, "Fn"), (29, "Ctrl"), (56, "Opt"), (125, "Cmd", 1.25), (57, "Space", 5.5),
           (126, "Cmd", 1.25), (100, "Opt")))
WIDE, TALL = 22.5, 6.25
# Names for the results, where the label on the key is not enough to tell two keys apart.
_NAMES = {29: "LCtrl", 97: "RCtrl", 42: "LShift", 54: "RShift", 56: "LAlt", 100: "RAlt", 125: "LWin", 126: "RWin"}
_NUMPAD_CODES = {k[0] for k in NUMPAD}


def key_name(layout, code):
    if layout.startswith("mac") and code in _MAC_NAMES:
        return _MAC_NAMES[code]
    for found, label, *_ in LAYOUTS[layout]:
        if found == code:
            return "Num " + label if code in _NUMPAD_CODES else _NAMES.get(code, label)
    return f"#{code}"


ANSWERS = {"allWorked": "passed", "someDead": "attention", "stopped": "cancelled"}

TEXT = {
    "keyboard.title": ("キーボード", "Keyboard"),
    "keyboard.about": ("キーを順に押してください。緑=押した　青=押している　赤=押されたまま",
                       "Press every key. Green = pressed, blue = held now, red = stays down"),
    "keyboard.how": ("終わる: Esc か Enter を2秒押し続けるか、マウスで「終わる」。機種によっては Fn などのキーが届きません。",
                     "To finish, hold Esc or Enter for 2 seconds, or click Finish. Some keyboards do not send keys like Fn."),
    "keyboard.count": ("押したキー {pressed} / {total}　まだ {left}", "Pressed {pressed} of {total}, {left} left"),
    "keyboard.numpad": ("（テンキーは、押すと数に入ります）", " (the number pad counts once you use it)"),
    "keyboard.last": ("直前のキー: {name}（{count}回目）", "Last key: {name} (press {count})"),
    "keyboard.stuck": ("押されたままのキー: {names}", "Keys that stay down: {names}"),
    "keyboard.jis109": ("配列: 日本語", "Layout: Japanese"),
    "keyboard.us104": ("配列: 英語", "Layout: US"),
    "keyboard.macJis": ("配列: Mac 日本語", "Layout: Mac Japanese"),
    "keyboard.macUs": ("配列: Mac 英語", "Layout: Mac US"),
    "keyboard.finish": ("終わる", "Finish"),
    "keyboard.ask": ("キーは全部効きましたか？", "Did all the keys work?"),
    "keyboard.rest": ("まだ押していないキー: {names}", "Not pressed yet: {names}"),
    "keyboard.allWorked": ("全部効いた", "All keys work"),
    "keyboard.someDead": ("効かないキーがある", "Some do not work"),
    "keyboard.stopped": ("途中でやめた", "Stopped early"),
    "keyboard.answer": ("人の確認", "Answer of the person"),
    "keyboard.pressed": ("押したキー", "Keys pressed"),
    "keyboard.notPressed": ("押していないキー", "Keys not pressed"),
    "keyboard.stuckRow": ("押されたままになったキー", "Keys that stayed down"),
    "keyboard.none": ("なし", "None"),
}


class Board(Widget):
    def __init__(self, page):
        self.page = page

    def height(self, ui, width):
        columns = 15 if self.page.layout.startswith("mac") else WIDE
        return int(width / columns * TALL) + 1

    def draw(self, ui, box, focused):
        width = 15 if self.page.layout.startswith("mac") else WIDE
        unit = (box[2] - box[0]) / width
        font = ui.fonts.get(unit * .34 / ui.scale)
        for code, label, x, y, wide, tall in LAYOUTS[self.page.layout]:
            area = (int(box[0] + x * unit), int(box[1] + y * unit),
                    int(box[0] + (x + wide) * unit) - 2, int(box[1] + (y + tall) * unit) - 2)
            fill, ink = PRESSED if code in self.page.presses else SURFACE, INK
            if code in self.page.held:
                fill, ink = DANGER if code in self.page.stuck_now() else ACCENT, SURFACE
            ui.pen.rectangle(area, fill, BORDER)
            label_font = font
            if font.getlength(label) > area[2] - area[0] - 2:
                label_font = ui.fonts.get((area[2] - area[0] - 2) / font.getlength(label) * font.size / ui.scale)
            ui.pen.text(((area[0] + area[2]) // 2, (area[1] + area[3]) // 2), label, ink, label_font, anchor="mm")


class KeyboardPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.started = session, session.clock()
        japanese = app.words.language == "ja"
        if any(d.apple for d in inputs.connected(app.inputs, {"keyboard"})):
            self.layout = "macJis" if japanese else "macUs"
        else:
            self.layout = "jis109" if japanese else "us104"
        self.devices = {}
        self.presses, self.held, self.stuck = {}, {}, set()  # code: count, code: since when, codes
        self.last, self.armed = None, None  # armed: the finish key that went down on this page and is still down

    def title(self):
        return self.t("keyboard.title")

    @property
    def refresh(self):
        return 0.25 if self.held else None  # Only to see time pass while a key is down.

    def raw(self, event):
        if event[0] != "key":
            return False  # The mouse still works the buttons.
        _, _, code, down = event
        device = getattr(event, "device", None)
        if device and device.kind == "gamepad":
            return False  # Menu navigation is not a keyboard press.
        if down == 1 and (code in JIS_ONLY or code in (122, 123) and self.layout.startswith("mac")):
            self.layout = "macJis" if self.layout.startswith("mac") else "jis109"
        if self.layout == "macJis":
            code = _MAC_JIS.get(code, code)
        if device and down:
            counts = self.devices.setdefault(device, {})
            if down == 1:
                counts[code] = counts.get(code, 0) + 1
            else:
                counts.setdefault(code, 1)
        now = self.session.clock()
        if down == 1:
            self.presses[code] = self.presses.get(code, 0) + 1
            self.held[code], self.last = now, code
            if code in FINISH:
                self.armed = code
        elif down == 2:  # Also a key that was already down when this page opened.
            self.held.setdefault(code, now)
            self.presses.setdefault(code, 1)
        else:
            self.stuck_now()
            self.held.pop(code, None)
            if code == self.armed:
                self.armed = None
        return True

    def stuck_now(self):
        now = self.session.clock()
        found = {code for code, since in self.held.items() if now - since >= STUCK_S}
        self.stuck |= found
        return found

    def expected(self):
        numpad = any(code in self.presses for code in _NUMPAD_CODES)
        return [k[0] for k in LAYOUTS[self.layout] if numpad or k[0] not in _NUMPAD_CODES]

    def names(self, codes):
        return [key_name(self.layout, code) for code in codes]

    def body(self):
        if self.armed in self.held and self.session.clock() - self.held[self.armed] >= HOLD_S:
            self.armed = None
            self.app.post(self.ask)
        keys = self.expected()
        pressed = sum(code in self.presses for code in keys)
        count = self.t("keyboard.count", pressed=pressed, total=len(keys), left=len(keys) - pressed)
        if not self.layout.startswith("mac") and not _NUMPAD_CODES & set(keys):
            count += self.t("keyboard.numpad")
        stuck = self.stuck_now()
        status = self.t("keyboard.stuck", names=", ".join(self.names(sorted(stuck)))) if stuck else \
            self.t("keyboard.last", name=key_name(self.layout, self.last), count=self.presses[self.last]) \
            if self.last is not None else " "
        return [Label(self.t("keyboard.about"), 14, "dim", 2), Label(self.t("keyboard.how"), 13, "dim", 4),
                Label(count, 16, "", 2), Label(status, 14, "danger" if stuck else "dim", 4), Board(self)]

    def buttons(self):
        return [Button(self.t("keyboard." + self.layout), self.switch, "layout"),
                Button(self.t("keyboard.finish"), self.ask, "finish", primary=True)]

    def switch(self):
        choices = list(LAYOUTS)
        self.layout = choices[(choices.index(self.layout) + 1) % len(choices)]

    def ask(self):
        if self.app.page is not self:
            return
        self.stuck_now()
        self.held, self.armed = {}, None  # The releases go to the next page.
        keys = self.expected()
        rest = self.names(code for code in keys if code not in self.presses)
        text = self.t("keyboard.ask") + "\n\n" + self.t("keyboard.rest", names=", ".join(rest) or self.t("keyboard.none"))
        answers = [Button(self.t("keyboard." + a), lambda a=a: self.answer(a), a,
                          enabled=a != "allWorked" or bool(self.presses)) for a in ANSWERS]
        self.app.open(MessagePage(self.app, self.title(), text, answers))

    def record(self, answer):
        keys = self.expected()

        def counts(presses):
            return {key_name(self.layout, code): n for code, n in sorted(presses.items())}

        return {"status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
                "answer": answer, "layout": self.layout, "keysTotal": len(keys),
                "keysPressed": sum(code in self.presses for code in keys),
                "notPressed": self.names(code for code in keys if code not in self.presses),
                "numpadUsed": any(code in self.presses for code in _NUMPAD_CODES),
                "pressCounts": counts(self.presses),
                "devices": [{**d.info(), "pressCounts": counts(p)} for d, p in self.devices.items()],
                "stuckKeys": self.names(sorted(self.stuck))}

    def answer(self, answer):
        self.session.record(sys.modules[__name__], self.record(answer))
        self.app.back()
        self.app.back()


def page(app, session):
    return KeyboardPage(app, session)


def lines(record, t):
    tone = {"passed": "good", "attention": "warning"}.get(record["status"], "")
    rows = [(t("keyboard.answer"), t("keyboard." + record["answer"]), tone),
            (t("keyboard.pressed"), f"{record['keysPressed']} / {record['keysTotal']}", ""),
            (t("keyboard.notPressed"), ", ".join(record["notPressed"]) or t("keyboard.none"), "")]
    if record["stuckKeys"]:
        rows.append((t("keyboard.stuckRow"), ", ".join(record["stuckKeys"]), "warning"))
    return rows
