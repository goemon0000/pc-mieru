"""Cards shared by the inspection pages."""
import contents
from icons import icon
from ui import ACCENT, BORDER, DIM, SELECTION, SURFACE, TEXT, Widget, caption, card, length, pill, wrap


class Tile(Widget):
    def __init__(self, key, name, status=("", ""), action=None, reason=""):
        self.id, self.name, self.status = key, name, status
        self.action, self.reason = action, reason

    def height(self, ui, width):
        return max(40, ui.px(58 if self.reason else 40))

    def draw(self, ui, box, focused):
        l, t, r, b = box
        y, pad = (t+b)//2, ui.px(12)
        card(ui, box, focused, SELECTION if focused else SURFACE)
        x, end = l+pad+ui.px(33), r-pad
        text, tone = self.status
        if text:
            if (length(ui.fonts.get(13), text) + length(ui.fonts.get(14), self.name) + ui.px(46) > end-x
                    and b-t >= ui.px(40)):
                split = t+(b-t)//2
                icon(ui, self.id, l+pad+ui.px(11), (t+split)//2, ui.px(17), ACCENT)
                caption(ui, (x, t, end, split), self.name, 15)
                pill(ui, (l+ui.px(4), split, end, b-ui.px(2)), text, tone)
                return
            reserve = min(length(ui.fonts.get(15), self.name), (end-x)*2//5)
            end = pill(ui, (x+reserve+pad, t, end, b), text, tone) - pad
        elif self.action:
            icon(ui, "next", end-ui.px(8), y, ui.px(16), DIM)
            end -= ui.px(22)
        icon(ui, self.id, l+pad+ui.px(11), y, ui.px(22), ACCENT)
        if self.reason:
            caption(ui, (x, t+ui.px(4), end, y), self.name, 16)
            caption(ui, (x, y, end, b-ui.px(4)), self.reason, 14, DIM)
        else:
            caption(ui, (x, t, end, b), self.name, 16)


class Heading(Widget):
    def __init__(self, text):
        self.text = text

    def draw(self, ui, box, focused):
        l, t, r, b = box
        y = (t+b)//2
        font = ui.fonts.get(15)
        ui.pen.text((l+ui.px(2), y), self.text, TEXT, font, anchor="lm")
        ui.pen.line((l+length(font, self.text)+ui.px(14), y, r-1, y), BORDER)


class Computer(Widget):
    id = "measure"

    def __init__(self, home):
        self.home, self.action = home, home.measure

    def draw(self, ui, box, focused):
        l, t, r, b = box
        pad, words = ui.px(18), ui.words
        card(ui, box, focused, SELECTION if focused else SURFACE)
        l, r = l+pad, r-pad
        y = t+ui.px(25)
        icon(ui, "measure", l+ui.px(12), y, ui.px(24), ACCENT)
        caption(ui, (l+ui.px(34), t, r-pad, y*2-t), words("home.measure"), 17)
        icon(ui, "next", r-ui.px(8), y, ui.px(16), DIM)
        data = self.home.session.condition
        if not data:
            y = (y+b)//2
            icon(ui, "measure", (l+r)//2, y-ui.px(12), ui.px(58), ACCENT)
            caption(ui, (l, y+ui.px(24), r, y+ui.px(48)), words("home.fresh"), 16, DIM, True)
            return
        model, cpu, memory, disk = contents.summary(data, words)
        top, bottom = t+ui.px(47), b-ui.px(10)
        ui.pen.line((l, top, r, top), BORDER)
        step = (bottom-top)//4
        caption(ui, (l, top, r, top+step), model, 18)
        for i, (key, value) in enumerate((("cpu", cpu), ("memory", memory), ("drives", disk)), 1):
            y = top + step*i
            icon(ui, key, l+ui.px(10), y+step//2, ui.px(19), DIM)
            caption(ui, (l+ui.px(29), y, r, y+step), value, 15)


class Start(Widget):
    id, primary = "primary", True

    def __init__(self, key, name, action):
        self.key, self.name, self.action = key, name, action

    def draw(self, ui, box, focused):
        l, t, r, b = box
        card(ui, box, focused, ACCENT)
        if focused:
            w = ui.px(4)
            ui.pen.rounded_rectangle((l+w, t+w, r-w-1, b-w-1), ui.px(5), None, SURFACE, ui.px(2))
        text = self.name
        x = (l+r-length(ui.fonts.get(22), text)-ui.px(34))//2
        icon(ui, self.key, x+ui.px(12), (t+b)//2, ui.px(24), SURFACE)
        caption(ui, (x+ui.px(34), t, r-ui.px(10), b), text, 22, SURFACE)


class Summary(Widget):
    def __init__(self, home):
        self.home = home

    def draw(self, ui, box, focused):
        card(ui, box)
        l, t, r, b = box
        l, r = l+ui.px(17), r-ui.px(17)
        auto, hand = self.home.counts()
        counts = ui.words("home.count", auto="%s/%s" % auto, hand="%s/%s" % hand)
        caption(ui, (l, t, r, t+ui.px(45)), counts, 16)
        y = t+ui.px(45)
        bar(ui, l, y, r, (auto[0]+hand[0])/max(1, auto[1]+hand[1]))


def bar(ui, left, y, right, fraction):
    h = ui.px(7)
    ui.pen.rounded_rectangle((left, y, right, y+h), h//2, BORDER)
    if fraction is None:
        part = (right-left)//5
        left += int((ui.clock()*0.4 % 1)*(right-left-part))
    else:
        part = int((right-left)*min(1, fraction))
    if part > 0:
        ui.pen.rounded_rectangle((left, y, left+part, y+h), h//2, ACCENT)


def dashboard(home, ui, width, height, groups):
    px, words = ui.px, home.t
    across = ui.screen.width >= ui.screen.height*1.25
    left = min(px(370), width*32//100) if across else width
    x = left+px(22) if across else 0
    gap = px(12)
    y = 0
    primary, *others = home.actions()
    info = [(Computer(home), px(192)), (Start(*primary), px(72))]
    if not across:
        info.reverse()
    info.append((Summary(home), px(72)))
    for key, name, action in others:
        info.append((Tile(key, name, action=action), max(40, px(50))))
    for widget, tall in info:
        yield widget, (0, y, left, y+tall)
        y += tall+gap
    for widget in home.notes():
        tall = widget.height(ui, left)
        yield widget, (0, y, left, y+tall)
        y += tall+px(3)

    y = 0 if across else y+gap
    columns = 3 if width-x >= px(1190) or (width >= 1750 and width-x >= px(885)) else 2
    if not across and width < px(720):
        columns = 1
    n = sum((len(group)+columns-1)//columns for _, group in groups)
    gap = px(5)
    heading = px(28)
    space = height-y-len(groups)*heading
    tall = max(40, px(40), min(px(72), (space+gap)//max(1, n)-gap))
    stride = (width-x+px(9))//columns
    for group, found in groups:
        yield Heading(words("group."+group)), (x, y, width, y+heading)
        y += heading
        for i, module in enumerate(found):
            l = x + (i % columns)*stride
            r = width if i % columns == columns-1 or i == len(found)-1 else l+stride-px(9)
            status = home.status(module) if hasattr(module, "lines") else ("", "")
            tile = Tile(module.KEY, words(module.KEY+".title"), status, lambda m=module: home.open(m))
            yield tile, (l, y, r, y+tall)
            if i % columns == columns-1 or i == len(found)-1:
                y += tall+gap


class Step(Tile):
    """Only a running step grows to show its live text and bar."""

    def __init__(self, key, name, status, running=False, message="", fraction=None):
        super().__init__(key, name, status)
        self.running, self.message, self.fraction = running, message, fraction

    def lines(self, ui, width):
        return wrap(self.message, ui.fonts.get(15), width-ui.px(40)) if self.message else ()

    def height(self, ui, width):
        return ui.px(52) + (ui.px(27) + len(self.lines(ui, width))*ui.px(23) if self.running else 0)

    def draw(self, ui, box, focused):
        l, t, r, b = box
        if not self.running:
            return super().draw(ui, box, False)
        card(ui, box, True)
        icon(ui, self.id, l+ui.px(25), t+ui.px(26), ui.px(24), ACCENT)
        text, tone = self.status
        if self.fraction is not None:
            text += f"   {min(1, max(0, self.fraction)):.0%}"
        end = pill(ui, (l+(r-l)//2, t, r-ui.px(13), t+ui.px(52)), text, tone)
        caption(ui, (l+ui.px(48), t, end-ui.px(12), t+ui.px(52)), self.name, 18)
        y = t+ui.px(52)
        for line in self.lines(ui, r-l):
            ui.pen.text((l+ui.px(20), y), line, DIM, ui.fonts.get(15))
            y += ui.px(23)
        bar(ui, l+ui.px(20), y+ui.px(3), r-ui.px(20), self.fraction)


class Totals(Widget):
    def __init__(self, counts):
        self.counts = counts

    def height(self, ui, width):
        return ui.px(36) * ((len(self.counts)+2)//3)

    def draw(self, ui, box, focused):
        l, t, r, b = box
        card(ui, box)
        width = (r-l)//3
        for i, (name, tone, count) in enumerate(self.counts):
            x = l + i%3*width
            y = t + i//3*ui.px(36)
            label = f"{count}   {name}"
            end = min(x+width-ui.px(8), x+ui.px(44)+length(ui.fonts.get(13), label))
            pill(ui, (x+ui.px(10), y, end, y+ui.px(36)), label, tone)


class FocusCard(Widget):
    """The current hand check or a single running check."""

    def __init__(self, key, title, text, status, fraction=None):
        self.id, self.title, self.text = key, title, text
        self.status, self.fraction = status, fraction

    def lines(self, ui, width):
        return wrap(self.text, ui.fonts.get(16), width-ui.px(64))

    def height(self, ui, width):
        return ui.px(178) + len(self.lines(ui, width))*ui.px(25) + (ui.px(36) if self.status else 0)

    def draw(self, ui, box, focused):
        l, t, r, b = box
        card(ui, box)
        x, y, radius = (l+r)//2, t+ui.px(61), ui.px(39)
        ui.pen.ellipse((x-radius, y-radius, x+radius, y+radius), SELECTION)
        icon(ui, self.id, x, y, ui.px(44), ACCENT)
        caption(ui, (l+ui.px(16), t+ui.px(105), r-ui.px(16), t+ui.px(150)), self.title, 23, center=True)
        y = t+ui.px(152)
        for line in self.lines(ui, r-l):
            caption(ui, (l+ui.px(28), y, r-ui.px(28), y+ui.px(25)), line, 16, DIM, True)
            y += ui.px(25)
        if self.status:
            text, tone = self.status
            if self.fraction is not None:
                text += f"   {min(1, max(0, self.fraction)):.0%}"
            bar(ui, l+ui.px(32), y+ui.px(23), r-ui.px(200), self.fraction)
            pill(ui, (r-ui.px(190), y, r-ui.px(32), y+ui.px(52)), text, tone)
