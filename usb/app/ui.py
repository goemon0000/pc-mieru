"""Small widget kit on top of screen.py and inputs.py.

A page describes itself again on every redraw (body and buttons), so it holds only its own state.
Everything works from the keyboard alone: arrows or Tab move, Enter or Space presses, Esc goes back.
"""
import functools
import queue
import threading
import time
from pathlib import Path

from inputs import Event, KEYS, navigation
from PIL import Image, ImageChops, ImageDraw, ImageFont

# The colors of the PCMieru window (src/PcMieru.Gui/Theme/ThemeService.cs, light).
WINDOW, SURFACE, TEXT, DIM = (243, 243, 243), (255, 255, 255), (28, 28, 28), (86, 86, 86)
ACCENT, BORDER, SELECTION = (0, 95, 184), (214, 214, 214), (204, 228, 247)
GOOD, WARNING, DANGER = (20, 118, 60), (158, 80, 0), (190, 28, 28)
TONES = {"": TEXT, "dim": DIM, "good": GOOD, "warning": WARNING, "danger": DANGER, "accent": ACCENT}
FONTS = ("/usr/share/fonts/opentype/ipaexfont-gothic/ipaexg.ttf", "C:/Windows/Fonts/YuGothM.ttc",
         "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc")


class Words:
    """Japanese and English. Each module brings its own table: {"key": ("日本語", "English")}."""

    def __init__(self, language="ja"):
        self.language, self.table = language, {}

    def add(self, table):
        for key, pair in table.items():
            if self.table.get(key, pair) != pair:
                raise ValueError(key)
            self.table[key] = pair

    def __call__(self, key, **values):
        return self.table[key][0 if self.language == "ja" else 1].format(**values)


class Fonts:
    def __init__(self, scale, path=None):
        self.scale, self.cache = scale, {}
        self.path = path or next(p for p in FONTS if Path(p).is_file())

    def get(self, size):
        pixels = max(11, round(size * self.scale))
        if pixels not in self.cache:
            self.cache[pixels] = ImageFont.truetype(self.path, pixels)
        return self.cache[pixels]


@functools.lru_cache(maxsize=2048)
def wrap(text, font, width):
    """Breaks at spaces for words and anywhere for Japanese. Never drops a character."""
    lines = []
    for paragraph in str(text).split("\n"):
        line = ""
        for char in paragraph:
            if line and font.getlength(line + char) > width:
                space = line.rfind(" ")
                if char != " " and space > 0 and char.isascii() and line[-1].isascii():
                    lines.append(line[:space])
                    line = line[space + 1:]
                else:
                    lines.append(line)
                    line = ""
                    if char == " ":
                        continue
            line += char
        lines.append(line)
    return tuple(lines)


class Widget:
    """id names the widget between redraws. action makes it focusable."""
    id, action, enabled = None, None, True

    def height(self, ui, width):
        raise NotImplementedError

    def draw(self, ui, box, focused):
        raise NotImplementedError


class Label(Widget):
    def __init__(self, text, size=16, tone="", gap=8):
        self.text, self.size, self.tone, self.gap = text, size, tone, gap

    def height(self, ui, width):
        return len(wrap(self.text, ui.fonts.get(self.size), width)) * ui.px(self.size * 1.45) + ui.px(self.gap)

    def draw(self, ui, box, focused):
        y = box[1]
        for line in wrap(self.text, ui.fonts.get(self.size), box[2] - box[0]):
            ui.pen.text((box[0], y), line, TONES[self.tone], ui.fonts.get(self.size))
            y += ui.px(self.size * 1.45)


class Row(Widget):
    """A name on the left and a value on the right. With an action it is a menu line."""

    def __init__(self, name, value="", tone="", detail="", id=None, action=None, enabled=True):
        self.name, self.value, self.tone, self.detail = name, str(value), tone, detail
        self.id, self.action, self.enabled = id or name, action, enabled

    def parts(self, ui, width):
        inner = width - ui.px(24)
        value = wrap(self.value, ui.fonts.get(16), int(inner * (0.58 if self.name else 1)))
        used = max((ui.fonts.get(16).getlength(line) for line in value), default=0)
        name = wrap(self.name, ui.fonts.get(16), int(inner - used - ui.px(16)))
        detail = wrap(self.detail, ui.fonts.get(13), inner) if self.detail else []
        return name, value, detail

    def height(self, ui, width):
        name, value, detail = self.parts(ui, width)
        pad = 20 if self.action else 12
        return max(len(name), len(value)) * ui.px(23) + len(detail) * ui.px(19) + ui.px(pad)

    def draw(self, ui, box, focused):
        name, value, detail = self.parts(ui, box[2] - box[0])
        ui.pen.rectangle((box[0], box[1], box[2] - 1, box[3] - 1), SELECTION if focused else SURFACE, BORDER)
        if focused:
            ui.pen.rectangle((box[0], box[1], box[2] - 1, box[3] - 1), None, ACCENT, ui.px(2))
        top = y = box[1] + ui.px(10 if self.action else 6)
        for line in name:
            ui.pen.text((box[0] + ui.px(12), y), line, TEXT if self.enabled else DIM, ui.fonts.get(16))
            y += ui.px(23)
        y = top
        for line in value:
            ui.pen.text((box[2] - ui.px(12), y), line, TONES[self.tone], ui.fonts.get(16), anchor="ra")
            y += ui.px(23)
        y = top + max(len(name), len(value)) * ui.px(23)
        for line in detail:
            ui.pen.text((box[0] + ui.px(12), y), line, DIM, ui.fonts.get(13))
            y += ui.px(19)


class Check(Row):
    def __init__(self, name, checked, id, action, detail="", enabled=True):
        super().__init__(("■ " if checked else "□ ") + name, "", "", detail, id, action, enabled)


class Progress(Widget):
    """fraction None means that the amount is not known."""

    def __init__(self, fraction):
        self.fraction = fraction

    def height(self, ui, width):
        return ui.px(26)

    def draw(self, ui, box, focused):
        bar = (box[0], box[1] + ui.px(6), box[2] - 1, box[1] + ui.px(18))
        ui.pen.rectangle(bar, SURFACE, BORDER)
        if self.fraction is None:
            part = (bar[2] - bar[0]) // 5
            left = bar[0] + int((ui.clock() * 0.4 % 1) * (bar[2] - bar[0] - part))
            ui.pen.rectangle((left, bar[1], left + part, bar[3]), ACCENT)
        elif self.fraction > 0:
            ui.pen.rectangle((bar[0], bar[1], bar[0] + int((bar[2] - bar[0]) * min(1, self.fraction)), bar[3]), ACCENT)


class Drawing(Widget):
    """paint(pen, box, ui) draws freely inside the box."""

    def __init__(self, height, paint):
        self.tall, self.paint = height, paint

    def height(self, ui, width):
        return ui.px(self.tall)

    def draw(self, ui, box, focused):
        self.paint(ui.pen, box, ui)


class Picture(Widget):
    """A square picture, all of it at once between the header and the buttons."""

    def __init__(self, image):
        self.image = image

    def height(self, ui, width):
        return max(ui.px(100), min(width, ui.screen.height - ui.px(150)))

    def draw(self, ui, box, focused):
        side = box[3] - box[1]
        ui.canvas.paste(self.image.resize((side, side)), ((box[0] + box[2] - side) // 2, box[1]))


class Button(Widget):
    def __init__(self, text, action, id=None, primary=False, danger=False, enabled=True):
        self.text, self.action, self.id = text, action, id or text
        self.primary, self.danger, self.enabled = primary, danger, enabled

    def width(self, ui):
        return int(ui.fonts.get(16).getlength(self.text)) + ui.px(36)

    def height(self, ui, width):
        return ui.px(40)

    def draw(self, ui, box, focused):
        fill, ink = SURFACE, TEXT
        if not self.enabled:
            fill, ink = WINDOW, DIM
        elif self.danger or self.primary:
            fill, ink = DANGER if self.danger else ACCENT, SURFACE
        area = (box[0], box[1], box[2] - 1, box[3] - 1)
        ui.pen.rectangle(area, fill, BORDER)
        if focused:
            ui.pen.rectangle(area, None, TEXT, ui.px(3))
        ui.pen.text(((box[0] + box[2]) // 2, (box[1] + box[3]) // 2), self.text, ink, ui.fonts.get(16), anchor="mm")


class Page:
    fullscreen = False
    private = False  # True when the page shows something that must not be in a picture, like a serial number
    refresh = None  # seconds between redraws without input

    def __init__(self, app):
        self.app, self.t = app, app.words

    def title(self):
        return ""

    def body(self):
        return []

    def buttons(self):
        return [Button(self.t("ui.back"), self.app.back, "back")]

    def paint(self, pen, box, ui):
        """Only for fullscreen pages."""

    def raw(self, event):
        """Sees every input event first. True keeps it from the normal handling."""
        return False

    def back(self):
        """Esc or the back button. False keeps the page open."""
        return True

    def opened(self):
        pass

    def closed(self):
        pass


class Job:
    """Work on another thread. run(progress, cancelled) returns the result."""

    def __init__(self, app, run, done):
        self.app, self.run, self.done = app, run, done
        self.message, self.fraction, self.stop = "", None, threading.Event()
        self.finished = False
        self.thread = threading.Thread(target=self.work, daemon=True)
        self.thread.start()

    def progress(self, message, fraction=None):
        self.message, self.fraction = message, fraction
        self.app.post(lambda: None)

    def cancel(self):
        self.stop.set()

    def work(self):
        try:
            result, problem = self.run(self.progress, self.stop.is_set), None
        except Exception as exc:  # The page shows a fixed text; a device message could hold a serial number.
            result, problem = None, exc
        self.finished = True
        self.app.post(lambda: self.done(result, problem))


class App:
    def __init__(self, screen, inputs, words, fonts=None, clock=time.monotonic):
        self.screen, self.inputs, self.words, self.clock = screen, inputs, words, clock
        words.add(COMMON)
        self.scale = max(0.75, min(screen.width / 1024, screen.height / 768, 4))
        self.fonts = fonts or Fonts(self.scale)
        self.image = Image.new("RGB", (screen.width, screen.height), WINDOW)
        self.shown, self.secret = None, False
        self.pages, self.focus, self.hits, self.scroll, self.most = [], None, [], 0, 0
        self.follow = True
        self.cursor, self.pointing, self.pressed = [screen.width // 2, screen.height // 2], False, None
        self.queue, self.done, self.dirty, self.drawn = queue.Queue(), False, True, 0
        self.capture, self.corner = None, None  # capture(image) saves a picture; corner is its place in the header
        self.picture_failure = lambda: ("ui.pictureFailed", "danger")  # tell() arguments
        self.notice, self.notice_ends = ("", ""), 0

    def turn(self):
        self.screen.turn()
        width, height = self.screen.width, self.screen.height
        if self.inputs:
            self.inputs.resize((width, height), self.screen.rotation)
        self.scale = max(0.75, min(width / 1024, height / 768, 4))
        self.fonts = Fonts(self.scale, self.fonts.path)
        self.cursor, self.pointing = [width // 2, height // 2], False
        self.shown, self.hits, self.corner, self.scroll = None, [], None, 0
        self.draw()

    # --- pages
    @property
    def page(self):
        return self.pages[-1][0]

    def open(self, page):
        if self.pages:
            self.pages[-1] = (self.page, self.focus, self.scroll)
        self.pages.append((page, None, 0))
        self.focus, self.scroll, self.dirty, self.follow = None, 0, True, True
        self.hits = []  # Input that arrives before the next drawing must not press buttons of the page before.
        page.opened()

    def back(self):
        if len(self.pages) > 1 and self.page.back():
            self.close(self.page)

    def close(self, page):
        """Takes a page away, with every page on top of it, without asking them."""
        while page in [one[0] for one in self.pages]:
            self.pages.pop()[0].closed()
        _, self.focus, self.scroll = self.pages[-1]
        self.dirty, self.hits = True, []

    def post(self, call):
        """The only method that another thread may use."""
        self.queue.put(call)

    # --- picture of the screen
    def take_picture(self):
        # What counts is the page in the picture. The page on top may be a newer one that is not drawn yet.
        if not self.capture or self.secret or self.notice[0] == "ui.pictureSaving":
            return

        def work(image=self.image):
            try:
                self.capture(image)
                result = ("ui.pictureSaved", "good")
            except Exception:
                result = self.picture_failure()
            self.post(lambda: self.tell(*result))

        self.tell("ui.pictureSaving", "", 3600)
        threading.Thread(target=work, daemon=True).start()

    def tell(self, key, tone="", seconds=4):
        """A short text in the header."""
        self.notice, self.notice_ends, self.dirty = (key, tone), self.clock() + seconds, True

    # --- drawing
    def px(self, size):
        return max(1, round(size * self.scale))

    def draw(self):
        page, width, height = self.page, self.screen.width, self.screen.height
        image = Image.new("RGB", (width, height), WINDOW)
        self.canvas, self.pen = image, ImageDraw.Draw(image)
        self.hits, self.dirty, self.drawn = [], False, self.clock()
        if page.fullscreen:
            page.paint(self.pen, (0, 0, width, height), self)
        else:
            self.layout(page, width, height)
        self.image, self.secret = image, page.private
        self.flush()

    def layout(self, page, width, height):
        side = max(self.px(24), (width - self.px(960)) // 2)
        head, foot = self.px(56), self.px(64)
        body, buttons = page.body(), page.buttons()
        targets = [w for w in body + buttons if w.action and w.enabled]
        if self.focus not in [w.id for w in targets]:
            first = next((b for b in targets if getattr(b, "primary", False)), targets[0] if targets else None)
            self.focus = first.id if first else None
        inner = width - side * 2
        text, tone = (self.words(self.notice[0]), TONES[self.notice[1]]) if self.notice[0] else ("", DIM)
        if not text and self.capture and not page.private:
            text = self.words("ui.picture")
        left = width - side - int(self.fonts.get(13).getlength(text))
        # A long title wins on a narrow screen. The key works without the text.
        fits = left > side + self.fonts.get(20).getlength(page.title()) + self.px(16)
        # A notice must be read, so one too long for the header gets lines of its own below it.
        band = wrap(text, self.fonts.get(16), inner) if self.notice[0] and not fits else ()
        under = head + (len(band) * self.px(23) + self.px(12) if band else 0)
        top, bottom = under + self.px(12), height - foot - self.px(4)
        places, y = [], 0
        for widget in body:
            tall = widget.height(self, inner)
            places.append((widget, y, y + tall))
            y += tall + self.px(6)
        self.most = max(0, y - (bottom - top))
        if self.follow:
            for widget, start, end in places:
                if widget.id == self.focus and widget.action:
                    self.scroll = min(max(self.scroll, end - (bottom - top)), start)
            self.follow = False
        self.scroll = max(0, min(self.scroll, self.most))
        for widget, start, end in places:
            box = (side, top + start - self.scroll, side + inner, top + end - self.scroll)
            if box[3] <= top or box[1] >= bottom:
                if widget.action and widget.enabled:
                    self.hits.append((widget, None))
                continue
            widget.draw(self, box, bool(widget.action) and widget.id == self.focus)
            if widget.action and widget.enabled:
                self.hits.append((widget, (box[0], max(top, box[1]), box[2], min(bottom, box[3]))))
        self.pen.rectangle((0, 0, width, head), SURFACE)
        self.pen.line((0, head, width, head), BORDER)
        self.pen.text((side, head // 2), page.title(), TEXT, self.fonts.get(20), anchor="lm")
        self.corner = None
        if text and fits:
            self.pen.text((width - side, head // 2), text, tone, self.fonts.get(13), anchor="rm")
            if not self.notice[0]:
                self.corner = (left - self.px(8), 0, width - side + self.px(8), head)
        if band:
            self.pen.rectangle((0, head + 1, width, under), SURFACE)
            self.pen.line((0, under, width, under), BORDER)
            for at, line in enumerate(band):
                self.pen.text((side, head + self.px(6) + at * self.px(23)), line, tone, self.fonts.get(16))
        self.pen.rectangle((0, height - foot, width, height), SURFACE)
        self.pen.line((0, height - foot, width, height - foot), BORDER)
        if self.most:
            track = bottom - top
            tall = max(self.px(24), track * track // (track + self.most))
            y = top + (track - tall) * self.scroll // self.most
            self.pen.rectangle((side + inner + self.px(8), y, side + inner + self.px(13), y + tall), DIM)
        # Too many buttons for a narrow screen shrink their gaps, not their text.
        x, gap = width - side, self.px(10)
        for button in reversed(buttons):
            box = (x - button.width(self), height - foot + self.px(12), x, height - self.px(12))
            button.draw(self, box, button.id == self.focus)
            if button.action and button.enabled:
                self.hits.append((button, box))
            x = box[0] - gap
        # Keyboard order is the reading order.
        order = {id(w): i for i, w in enumerate(body + buttons)}
        self.hits.sort(key=lambda hit: order[id(hit[0])])

    def flush(self):
        """Copies the changed part to the screen, and the pointer over it."""
        box = (0, 0, *self.image.size) if self.shown is None else ImageChops.difference(self.image, self.shown).getbbox()
        self.shown = self.image
        if box:
            self.screen.show(self.image, box)
        if self.pointing and self.page.fullscreen:
            # No arrow here, so take away the one of the page before. On white it would look like a dead pixel.
            self.screen.show(self.image, self.pointer_box())
        self.draw_pointer()

    def pointer_box(self):
        x, y = int(self.cursor[0]), int(self.cursor[1])
        return x, y, min(self.screen.width, x + self.px(14)), min(self.screen.height, y + self.px(20))

    def draw_pointer(self):
        if not self.pointing or self.page.fullscreen:
            return
        box = self.pointer_box()
        tile, s = self.image.crop(box), self.px(14)
        ImageDraw.Draw(tile).polygon(((0, 0), (0, s), (s * 2 // 7, s * 5 // 7), (s * 5 // 7, s * 5 // 7)), SURFACE, TEXT)
        self.screen.show(Over(tile, box), box)

    # --- input
    def hit(self):
        x, y = self.cursor
        for widget, box in self.hits:
            if box and box[0] <= x < box[2] and box[1] <= y < box[3]:
                return widget
        return None

    def on_corner(self):
        box = self.corner
        return bool(box) and box[0] <= self.cursor[0] < box[2] and box[1] <= self.cursor[1] < box[3]

    def move_to(self, x, y):
        old = self.pointer_box() if self.pointing else None
        self.cursor = [max(0, min(self.screen.width - 1, x)), max(0, min(self.screen.height - 1, y))]
        self.pointing = True
        if old:
            self.screen.show(self.image, old)
        self.draw_pointer()

    def step_focus(self, by):
        ids = [w.id for w, _ in self.hits]
        if ids:
            at = ids.index(self.focus) if self.focus in ids else -1
            self.focus, self.dirty, self.follow = ids[(at + by) % len(ids)], True, True

    def handle(self, event):
        if self.page.raw(event):
            self.dirty = True
            return
        kind = event[0]
        if kind in ("button", "axis"):
            name = navigation(event)
            if name:
                code = next(c for c, key in KEYS.items() if key == name)
                self.handle(Event(event.device, "key", name, code, 1))
        elif kind == "key":
            _, name, _, down = event
            if not down:
                return
            if name in ("f12", "print"):
                if down == 1:
                    self.take_picture()
                return
            if name in ("up", "left"):
                self.step_focus(-1)
            elif name in ("down", "right"):
                self.step_focus(1)
            elif name == "tab":
                self.step_focus(-1 if self.inputs and self.inputs.shift else 1)
            elif name in ("pageup", "pagedown"):
                self.scroll += self.px(400) * (1 if name == "pagedown" else -1)
                self.dirty = True
            elif down == 1 and name in ("enter", "space"):
                for widget, _ in self.hits:
                    if widget.id == self.focus:
                        self.dirty = True
                        widget.action()
                        break
            elif down == 1 and name == "esc":
                self.back()
        elif kind == "move":
            self.move_to(self.cursor[0] + event[1], self.cursor[1] + event[2])
        elif kind == "to":
            self.move_to(event[1], event[2])
        elif kind == "scroll":
            self.scroll += self.px(60) * event[1]
            self.dirty = True
        elif kind == "press":
            if self.on_corner():
                self.pressed = self.corner
                return
            widget = self.hit()
            self.pressed = widget.id if widget else None
            if widget:
                self.focus, self.dirty = widget.id, True
        elif kind == "release":
            widget = self.hit()
            if self.pressed and self.pressed == self.corner and self.on_corner():
                self.take_picture()
            elif widget and widget.id == self.pressed:
                self.dirty = True
                widget.action()
            self.pressed = None

    # --- loop
    def step(self, timeout=0.25):
        for event in self.inputs.read(timeout) if self.inputs else []:
            self.handle(event)
        while True:
            try:
                call = self.queue.get_nowait()
            except queue.Empty:
                break
            call()
            self.dirty = True
        if self.notice[0] and self.clock() >= self.notice_ends:
            self.notice, self.dirty = ("", ""), True
        refresh = self.page.refresh
        if self.dirty or refresh and self.clock() - self.drawn >= refresh:
            self.draw()

    def run(self):
        try:
            while not self.done:
                self.step()
        finally:
            while self.pages:
                self.pages.pop()[0].closed()


class Over:
    """A small tile that answers crop() for its own place on the screen."""

    def __init__(self, tile, box):
        self.tile, self.box = tile, box

    def crop(self, box):
        return self.tile.crop((box[0] - self.box[0], box[1] - self.box[1], box[2] - self.box[0], box[3] - self.box[1]))


COMMON = {
    "ui.back": ("戻る", "Back"),
    "ui.picture": ("画面を画像で保存（F12）", "Save a picture (F12)"),
    "ui.pictureSaving": ("画像を保存しています", "Saving the picture"),
    "ui.pictureSaved": ("画像を USB に保存しました", "Picture saved to the USB drive"),
    "ui.pictureFailed": ("画像を保存できませんでした", "Could not save the picture"),
    "ui.cancel": ("中止", "Stop"),
    "ui.next": ("次へ", "Next"),
    "ui.start": ("始める", "Start"),
    "ui.ok": ("問題なし", "No problem"),
    "ui.problem": ("問題あり", "Problem"),
    "ui.skip": ("確かめない", "Skip"),
}
