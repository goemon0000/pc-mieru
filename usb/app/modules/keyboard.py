"""Every key lights up in a picture of the keyboard when it is pressed. A person says whether all keys work.

Keys are told apart by their evdev code (the place on the keyboard), not by the character they would type.
"""
import sys

import inputs
from ui import ACCENT, BORDER, DANGER, DIM, SURFACE, TEXT as INK, WINDOW, Button, Label, Page, Row, Widget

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
# A laptop has the same keys in the middle. What surrounds them differs from model to model.
LAYOUTS["jisNote"], LAYOUTS["usNote"] = LAYOUTS["jis109"], LAYOUTS["us104"]
NOTE_MAYBE = {99, 70, 119, 110, 102, 104, 107, 109, 126, 127, 100, 97}
WIDE, TALL = 22.5, 6.25
FN = 0x1D0
# What the keys with pictures send, most of them together with Fn.
SPECIAL = {
    113: ("消音", "Mute"), 114: ("音量-", "Vol-"), 115: ("音量+", "Vol+"), 224: ("明るさ-", "Bright-"),
    225: ("明るさ+", "Bright+"), 431: ("明るさ切替", "Bright toggle"), 227: ("画面切替", "Display"), 228: ("キー照明", "Key light"),
    229: ("キー照明-", "Key light-"), 230: ("キー照明+", "Key light+"), 163: ("次の曲", "Next"), 164: ("再生", "Play"),
    165: ("前の曲", "Previous"), 166: ("停止", "Stop"), 248: ("マイク消音", "Mic mute"), 142: ("スリープ", "Sleep"),
    205: ("休止", "Suspend"), 152: ("画面ロック", "Lock"), 236: ("電池", "Battery"), 237: ("Bluetooth", "Bluetooth"),
    238: ("無線", "Wireless"), 247: ("機内モード", "Airplane"), 148: ("機能1", "Prog1"), 149: ("機能2", "Prog2"),
    202: ("機能3", "Prog3"), 203: ("機能4", "Prog4"), 140: ("電卓", "Calculator"), 155: ("メール", "Mail"),
    150: ("ブラウザ", "Browser"), 172: ("ホーム", "Homepage"), 217: ("検索", "Search"), 161: ("取り出し", "Eject"),
    116: ("電源", "Power"), 190: ("マイク", "F20"), 191: ("F21", "F21"), 372: ("拡大", "Zoom"), 418: ("拡大+", "Zoom+"), 419: ("縮小", "Zoom-"),
    530: ("タッチパッド切替", "Touchpad toggle"), 531: ("タッチパッド入", "Touchpad on"),
    532: ("タッチパッド切", "Touchpad off"), FN: ("Fn", "Fn"), 0x1D1: ("Fn+Esc", "Fn+Esc"),
}
SPECIAL.update({0x1D2 + i: (f"Fn+F{i + 1}", f"Fn+F{i + 1}") for i in range(12)})
# Names for the results, where the label on the key is not enough to tell two keys apart.
_NAMES = {29: "LCtrl", 97: "RCtrl", 42: "LShift", 54: "RShift", 56: "LAlt", 100: "RAlt", 125: "LWin", 126: "RWin"}
_NUMPAD_CODES = {k[0] for k in NUMPAD}


def key_name(layout, code, japanese=True):
    if layout.startswith("mac") and code in _MAC_NAMES:
        return _MAC_NAMES[code]
    for found, label, *_ in LAYOUTS[layout]:
        if found == code:
            return "Num " + label if code in _NUMPAD_CODES else _NAMES.get(code, label)
    return SPECIAL[code][not japanese] if code in SPECIAL else f"#{code}"


ANSWERS = {"allWorked": "passed", "restUnknown": "passed", "someDead": "attention", "stopped": "cancelled"}
# What a person can say about a key that did not light up, and about the keys that did.
REST, LIT, FN_KEY = ("unknown", "dead", "absent"), ("fine", "weak"), ("fnUnknown", "fnWorks", "fnDead", "fnAbsent")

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
    "keyboard.note": ("色の薄いキーは、無い機種もあります。キーに小さく書かれた文字は、Fn を押しながら押すと入ります。",
                      "Pale keys are missing on many laptops. Hold Fn for the small words printed on a key."),
    "keyboard.special": ("絵のキー（明るさ・音量など）で届いた物: {names}", "Picture keys received (brightness, volume...): {names}"),
    "keyboard.jisNote": ("配列: ノート 日本語", "Layout: laptop, Japanese"),
    "keyboard.usNote": ("配列: ノート 英語", "Layout: laptop, US"),
    "keyboard.ask": ("光らなかったキーは、行を押して選んでください。押すたびに「確かめていない→効かない→この PC に無い」と変わります。",
                     "Press a row for each key that did not light up: not checked, does not work, not on this PC."),
    "keyboard.allLit": ("配列のキーは全部光りました。", "Every key of this layout lit up."),
    "keyboard.nonePressed": ("まだ 1 つも押していないので、記録できません。", "No key was pressed yet, so there is nothing to record."),
    "keyboard.maybe": ("無い機種が多いキー（この PC にあって効かない時だけ選ぶ）",
                       "Keys many laptops lack (only choose one if this PC has it and it does not work)"),
    "keyboard.restAbsent": ("「確かめていない」キーは、全部この PC に無い", "All the unchecked keys are not on this PC"),
    "keyboard.unknown": ("確かめていない", "Not checked"),
    "keyboard.dead": ("効かない", "Does not work"),
    "keyboard.absent": ("この PC に無い", "Not on this PC"),
    "keyboard.lit": ("光ったキーの押し心地", "Keys that lit up"),
    "keyboard.fine": ("問題なし", "No problem"),
    "keyboard.weak": ("効きの悪いキーがあった", "Some respond badly"),
    "keyboard.fn": ("Fn キー", "Fn key"),
    "keyboard.fnHow": ("Fn を押しながら明るさや音量のキーを押し、明るさが変わるか、絵のキーが届けば効いています。",
                       "Hold Fn and press a brightness or volume key. It works if the brightness changes or a picture key arrives."),
    "keyboard.fnUnknown": ("確かめていない", "Not checked"),
    "keyboard.fnWorks": ("効いた", "Works"),
    "keyboard.fnDead": ("効かない", "Does not work"),
    "keyboard.fnAbsent": ("この PC に無い", "Not on this PC"),
    "keyboard.save": ("この内容で記録する", "Record this"),
    "keyboard.allWorked": ("全部効いた", "All keys work"),
    "keyboard.restUnknown": ("押したキーは効いた（確かめていないキーあり）", "The pressed keys work (some not checked)"),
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
        keys = set(self.page.expected())
        for code, label, x, y, wide, tall in LAYOUTS[self.page.layout]:
            area = (int(box[0] + x * unit), int(box[1] + y * unit),
                    int(box[0] + (x + wide) * unit) - 2, int(box[1] + (y + tall) * unit) - 2)
            fill, ink = (PRESSED, INK) if code in self.page.presses else (SURFACE, INK) if code in keys else (WINDOW, DIM)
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
        elif session.portable():
            self.layout = "jisNote" if japanese else "usNote"
        else:
            self.layout = "jis109" if japanese else "us104"
        self.marks, self.lit, self.fn = {}, LIT[0], FN_KEY[0]  # marks: code: one of REST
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
            self.layout = {"m": "macJis", "j": self.layout}.get(self.layout[0], "jisNote" if self.note else "jis109")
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

    @property
    def note(self):
        return self.layout.endswith("Note")

    def maybe(self):
        """Keys in the picture that this laptop may not have; they count once they are pressed."""
        return [k[0] for k in LAYOUTS[self.layout] if self.note and k[0] in NOTE_MAYBE and k[0] not in self.presses]

    def expected(self):
        numpad = any(code in self.presses for code in _NUMPAD_CODES)
        maybe = self.maybe()
        return [k[0] for k in LAYOUTS[self.layout] if k[0] not in maybe and (numpad or k[0] not in _NUMPAD_CODES)]

    def special(self):
        return [code for code in self.presses if code in SPECIAL]

    def names(self, codes):
        return [key_name(self.layout, code, self.app.words.language == "ja") for code in codes]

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
            self.t("keyboard.last", name=self.names([self.last])[0], count=self.presses[self.last]) \
            if self.last is not None else " "
        found = [Label(self.t("keyboard.about"), 14, "dim", 2), Label(self.t("keyboard.how"), 13, "dim", 4),
                 Label(count, 16, "", 2), Label(status, 14, "danger" if stuck else "dim", 4), Board(self)]
        if self.note:
            names = ", ".join(self.names(self.special())) or self.t("keyboard.none")
            found += [Label(self.t("keyboard.note"), 13, "dim", 2), Label(self.t("keyboard.special", names=names), 13, "", 0)]
        return found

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
        if FN in self.presses and self.fn == "fnUnknown":
            self.fn = "fnWorks"
        self.app.open(AnswerPage(self))

    def rest(self):
        return [code for code in self.expected() if code not in self.presses]

    def marked(self, mark):
        return [code for code in self.rest() + self.maybe() if self.marks.get(code) == mark]

    def unknown(self):
        return [code for code in self.rest() if self.marks.get(code, REST[0]) == REST[0]]

    def verdict(self):
        if self.marked("dead") or self.lit == "weak" or self.note and self.fn == "fnDead":
            return "someDead"
        return "restUnknown" if self.unknown() else "allWorked"

    def record(self, answer):
        absent = self.marked("absent")
        keys = [code for code in self.expected() if code not in absent]

        def counts(presses):
            return dict(zip(self.names(sorted(presses)), (n for _, n in sorted(presses.items()))))

        return {"status": ANSWERS[answer], "seconds": int(self.session.clock() - self.started), "by": "person",
                "answer": answer, "layout": self.layout, "keysTotal": len(keys),
                "keysPressed": sum(code in self.presses for code in keys),
                "notPressed": self.names(self.unknown()), "deadKeys": self.names(self.marked("dead")),
                "absentKeys": self.names(absent), "pressedKeys": self.lit,
                **({"fnKey": self.fn, "specialKeys": self.names(self.special())} if self.note else {}),
                "numpadUsed": any(code in self.presses for code in _NUMPAD_CODES),
                "pressCounts": counts(self.presses),
                "devices": [{**d.info(), "pressCounts": counts(p)} for d, p in self.devices.items()],
                "stuckKeys": self.names(sorted(self.stuck))}

    def answer(self, answer):
        self.session.record(sys.modules[__name__], self.record(answer))
        self.app.back()
        self.app.back()


class AnswerPage(Page):
    """Key by key, because "all" or "some" cannot say that a laptop simply has no such key."""

    def __init__(self, board):
        super().__init__(board.app)
        self.board = board

    def title(self):
        return self.t("keyboard.title")

    def opened(self):
        self.app.focus = "back"  # Enter alone must not answer.

    def turn(self, name, choices):
        now = getattr(self.board, name)
        setattr(self.board, name, choices[(choices.index(now) + 1) % len(choices)])

    def mark(self, code):
        marks = self.board.marks
        marks[code] = REST[(REST.index(marks.get(code, REST[0])) + 1) % len(REST)]

    def rest_absent(self):
        self.board.marks.update(dict.fromkeys(self.board.unknown(), "absent"))

    def rows(self, codes, unknown):
        tones = {"dead": "warning", "absent": "dim"}
        for code, name in zip(codes, self.board.names(codes)):
            mark = self.board.marks.get(code, REST[0])
            value = unknown if mark == REST[0] else self.t("keyboard." + mark)
            yield Row(name, value, tones.get(mark, ""), id=f"key{code}", action=lambda c=code: self.mark(c))

    def body(self):
        board = self.board
        if not board.presses:
            return [Label(self.t("keyboard.nonePressed"))]
        found = [Row(self.t("keyboard.lit"), self.t("keyboard." + board.lit), "warning" if board.lit == "weak" else "good",
                     id="lit", action=lambda: self.turn("lit", LIT))]
        if board.note:
            names = ", ".join(board.names(board.special()))
            detail = self.t("keyboard.special", names=names) if names else self.t("keyboard.fnHow")
            found.append(Row(self.t("keyboard.fn"), self.t("keyboard." + board.fn),
                             {"fnWorks": "good", "fnDead": "warning"}.get(board.fn, ""), detail, id="fn",
                             action=lambda: self.turn("fn", FN_KEY)))
        rest = board.rest()
        found.append(Label(self.t("keyboard.ask" if rest else "keyboard.allLit"), 14, "dim"))
        if len(board.unknown()) > 1:
            found.append(Row(self.t("keyboard.restAbsent"), id="restAbsent", action=self.rest_absent))
        found += self.rows(rest, self.t("keyboard.unknown"))
        if board.maybe():
            found += [Label(self.t("keyboard.maybe"), 14, "dim"), *self.rows(board.maybe(), "—")]
        return found

    def buttons(self):
        board = self.board
        return super().buttons() + [
            Button(self.t("keyboard.stopped"), lambda: board.answer("stopped"), "stopped"),
            Button(self.t("keyboard.save"), lambda: board.answer(board.verdict()), "save", primary=True,
                   enabled=bool(board.presses))]


def page(app, session):
    return KeyboardPage(app, session)


def partly(record):
    return bool(record.get("notPressed")) or record.get("fnKey") == "fnUnknown"


def lines(record, t):
    tone = {"passed": "good", "attention": "warning"}.get(record["status"], "")
    rows = [(t("keyboard.answer"), t("keyboard." + record["answer"]), tone),
            (t("keyboard.pressed"), f"{record['keysPressed']} / {record['keysTotal']}", ""),
            (t("keyboard.notPressed"), ", ".join(record["notPressed"]) or t("keyboard.none"), "")]
    for key, name, tone in (("deadKeys", "dead", "warning"), ("absentKeys", "absent", "dim")):
        if record.get(key):
            rows.append((t("keyboard." + name), ", ".join(record[key]), tone))
    if record.get("pressedKeys") == "weak":
        rows.append((t("keyboard.lit"), t("keyboard.weak"), "warning"))
    if record.get("fnKey"):
        rows.append((t("keyboard.fn"), t("keyboard." + record["fnKey"]), "warning" if record["fnKey"] == "fnDead" else ""))
    if record["stuckKeys"]:
        rows.append((t("keyboard.stuckRow"), ", ".join(record["stuckKeys"]), "warning"))
    return rows
