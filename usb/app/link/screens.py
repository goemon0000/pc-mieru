"""The screens that choose a wireless network and take its password."""
import dataclasses

import ui
from ui import Button, Job, Label, Page, Progress, Row

from . import letters, wifi
from .network import Problem

MOST = 64  # characters


class WifiPage(Page):
    private = True  # names of networks tell where this PC is

    def __init__(self, app, link):
        super().__init__(app)
        self.link, self.found, self.problem, self.job, self.gone = link, [], None, None, False
        self.look()

    def title(self):
        return self.t("link.wifi")

    def look(self):
        self.found, self.problem = [], None
        self.job = Job(self.app, lambda progress, cancelled: self.link.network.scan(cancelled), self.looked)

    def looked(self, found, problem):
        if self.gone:
            return
        self.found, self.job = found or [], None
        if problem:
            self.problem = problem.word if isinstance(problem, Problem) else "scanFailed"
        elif not self.found:
            self.problem = "nothingFound"
        if self.app.page is self:
            self.app.focus = None  # to the first network
        self.app.dirty = True

    def closed(self):
        self.gone = True
        if self.job:
            self.job.cancel()

    def body(self):
        if self.job:
            return [Label(self.t("link.scanning")), Progress(None)]
        if self.problem:
            return [Label(self.t("link." + self.problem), 16, "warning")]
        rows = [Row(one.name, self.t("link." + (one.why or one.strength)), "dim" if one.why else "", "", one.ssid.hex(),
                    lambda one=one: self.app.open(PasswordPage(self.app, self, one)), one.why is None)
                for one in self.found]
        return [Label(self.t("link.choose"))] + rows + [Label(self.t("link.hidden"), 13, "dim")]

    def buttons(self):
        return super().buttons() + [Button(self.t("link.again"), self.look, "again", enabled=self.job is None)]


class Field(ui.Widget):
    """The typed text as it is, with a mark at its end. Spaces are kept, which wrap() does not promise."""

    def __init__(self, text):
        self.text = text

    def lines(self, app, width):
        font, lines = app.fonts.get(22), [""]
        for char in self.text + "|":
            if lines[-1] and font.getlength(lines[-1] + char) > width - app.px(24):
                lines.append("")
            lines[-1] += char
        return lines

    def height(self, app, width):
        return len(self.lines(app, width)) * app.px(32) + app.px(16)

    def draw(self, app, box, focused):
        app.pen.rectangle((box[0], box[1], box[2] - 1, box[3] - 1), ui.SURFACE, ui.ACCENT, app.px(2))
        y = box[1] + app.px(8)
        lines = self.lines(app, box[2] - box[0])
        for line in lines:
            last = line is lines[-1]
            text, font = line[:-1] if last else line, app.fonts.get(22)
            app.pen.text((box[0] + app.px(12), y), text, ui.TEXT, font)
            if last:
                x = box[0] + app.px(13) + int(font.getlength(text))
                app.pen.rectangle((x, y, x + app.px(2), y + app.px(26)), ui.ACCENT)
            y += app.px(32)


class PasswordPage(Page):
    private = True

    def __init__(self, app, chooser, chosen):
        super().__init__(app)
        self.chooser, self.link, self.wifi = chooser, chooser.link, chosen
        self.text = self.link.network.typed.get(chosen.ssid, "")
        self.layout = self.link.layout or ("jis" if app.words.language == "ja" else "us")
        self.wrong = False

    def title(self):
        return self.t("link.password")

    def raw(self, event):
        if event[0] != "key" or not event[3]:
            return False
        _, name, code, _ = event
        if name == "backspace":
            self.text = self.text[:-1]
        else:
            char = letters.character(self.layout, code, self.app.inputs and self.app.inputs.shift)
            if not char:
                return False
            self.text = (self.text + char)[:MOST]
        self.wrong, self.app.focus = False, "join"  # Enter joins after typing, wherever the focus was.
        return True

    def switch(self):
        self.layout = self.link.layout = "us" if self.layout == "jis" else "jis"

    def join(self):
        if not wifi.fits(self.wifi, self.text):
            self.wrong = True
            return
        self.link.network.typed[self.wifi.ssid] = self.text
        self.link.start(dataclasses.replace(self.wifi, password=self.text))
        self.app.close(self.chooser)

    def body(self):
        widgets = [Label(self.t("link.passwordOf", name=self.wifi.name)), Field(self.text),
                   Label(self.t("link.count", count=len(self.text)), 13, "dim")]
        if self.wrong:
            widgets.append(Label(self.t("link.wrongLength" if self.wifi.psk else "link.wrongText"), 16, "warning"))
        return widgets + [Row(self.t("link.layout"), self.t("link." + self.layout), "", self.t("link.layoutAbout"),
                              "layout", self.switch),
                          Label(self.t("link.typed"), 13, "dim")]

    def buttons(self):
        return super().buttons() + [Button(self.t("link.join"), self.join, "join", primary=True)]
