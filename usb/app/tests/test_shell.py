"""The shell, including the module grid after adding five more checks."""
import importlib.util
from pathlib import Path
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from PIL import ImageDraw

import dashboard
import inputs
from link import network, operations, server, service, wifi
import modules
import modules.link
import pages
from tests.test_app import fake_module, make, press, settle
from tests.test_contents import document, drive, nvme, ok
import ui

SIZES = ((1366, 768), (1280, 800), (1024, 768), (800, 1280), (1920, 1080), (800, 600), (3840, 2160))


def nineteen():
    found = modules.load()
    for key in ("battery", "sound", "ports", "camera", "looks"):
        if key not in {m.KEY for m in found}:
            module = fake_module(key, auto=key == "battery")
            module.GROUP = "check" if module.AUTO else "hand"
            found.append(module)
    return found


def loaded(size, lang):
    app, session, home = make(nineteen(), size)
    app.capture = session.save_screen
    app.power_off = lambda: None
    app.words.language = lang
    home.power_state = ([78], False)
    session.condition = document([drive(0, nvme())])
    session.condition["system"]["manufacturer"] = ok("Maker " * 20)
    for m, status in zip(home.auto(), ("passed", "attention", "failed", "unsupported", "passed", "error")):
        record = {"status": status}
        if m.KEY == "memory":
            record.update(testedMb=0, bootTestBadKb=0, bootTestBadRanges=0, eccCorrected=2, eccUncorrected=0)
        session.record(m, record)
    app.draw()
    return app, session, home


def overlap(a, b):
    return a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3]


class Geometry(unittest.TestCase):
    def test_reach(self):
        for size in SIZES:
            for lang in ("ja", "en"):
                with self.subTest(size=size, lang=lang):
                    app, session, home = loaded(size, lang)
                    self.addCleanup(session.folder.cleanup)
                    if size in SIZES[:2]:
                        self.assertEqual(app.most, 0)
                    expected = {"measure", "primary", "hand", "results", "language", "turn", "power", "save", "help"}
                    expected.update(m.KEY for m in home.modules)
                    for page in (home, pages.ResultsPage(home)):
                        if page is not home:
                            app.open(page)
                            app.draw()
                            expected = {w.id for w, _ in app.hits}
                        first = app.focus
                        seen, todo = set(), [first]
                        while todo:
                            key = todo.pop()
                            if key in seen:
                                continue
                            seen.add(key)
                            for name in ("left", "right", "up", "down"):
                                app.focus = key
                                app.handle(("key", name, 0, 1))
                                todo.append(app.focus)
                        self.assertEqual(seen, expected)
                        order = [w.id for w, _ in app.hits]
                        for shift in (False, True):
                            app.inputs = SimpleNamespace(shift=shift)
                            app.focus = order[0]
                            for key in (order[:0:-1] if shift else order[1:]) + order[:1]:
                                app.handle(("key", "tab", 15, 1))
                                self.assertEqual(app.focus, key)
                    app.back()
                    app.draw()
                    app.focus = "cpu"
                    app.handle(inputs.Event(None, "button", "right", 1))
                    self.assertEqual(app.focus, "memory")
                    app.handle(("key", "down", 108, 1))
                    self.assertEqual(app.focus, "windows" if size[0] >= 1920 else "faults")

    def check_layout(self, app):
        page = app.page
        places, buttons = page.places, page.buttons()
        fit, write, text = ui.fit, ui.write, ImageDraw.ImageDraw.text
        area, labels = [], []
        icon, pill = dashboard.icon, dashboard.pill
        symbols = []

        def symbol(ui_app, key, x, y, size, ink):
            symbols.append((x-size//2, y-size//2, x-size//2+size, y-size//2+size))
            icon(ui_app, key, x, y, size, ink)

        def state(ui_app, box, value, tone):
            left = pill(ui_app, box, value, tone)
            _, top, right, bottom = box
            for symbol_box in symbols:
                self.assertFalse(overlap(symbol_box, (left, top, right, bottom)), (symbol_box, value))
            return left


        def fitted(ui_app, value, width, size=16):
            result, font = fit(ui_app, value, width, size)
            self.assertLessEqual(font.getlength(result), width, result)
            return result, font

        def label(xy, value, font, anchor):
            if not value.strip():
                return
            x, y = xy
            l, t, r, b = font.getbbox(value.rstrip(" "), anchor=anchor)
            rect = x+l, y+t, x+r, y+b
            bounds = area[-1] if area else (0, 0, app.screen.width, app.screen.height)
            # Some fonts start a letter such as T one pixel before its place, at any size.
            self.assertTrue(bounds[0] - 1 <= rect[0] and rect[2] <= bounds[2], (value, rect, bounds))
            for other, old in labels:
                self.assertFalse(overlap(rect, other), (old, value, other, rect))
            labels.append((rect, value))

        def cached(ui_app, xy, value, ink, font, anchor):
            label(xy, value, font, anchor)
            write(ui_app, xy, value, ink, font, anchor)

        def printed(pen, xy, value, fill, font, anchor=None):
            if pen is app.pen:
                label(xy, value, font, anchor)
            text(pen, xy, value, fill, font, anchor=anchor)

        def track(widget):
            draw = widget.draw

            def inside(ui_app, box, focused):
                area.append(box)
                draw(ui_app, box, focused)
                area.pop()
            widget.draw = inside

        def layout(ui_app, width, height):
            boxes = []
            for widget, box in places(ui_app, width, height):
                self.assertTrue(0 <= box[0] < box[2] <= width and 0 <= box[1] < box[3], box)
                for previous in boxes:
                    self.assertFalse(overlap(box, previous), (box, previous))
                boxes.append(box)
                track(widget)
                yield widget, box

        for w in buttons:
            track(w)
        with patch.object(page, "buttons", return_value=buttons), patch.object(page, "places", layout), \
                patch.object(ui, "fit", fitted), patch.object(ui, "write", cached), \
                patch.object(dashboard, "icon", symbol), patch.object(dashboard, "pill", state), \
                patch.object(ImageDraw.ImageDraw, "text", printed):
            app.draw()
        for key, rect in app.nav.items():
            self.assertGreaterEqual(rect[3]-rect[1], app.px(40), key)
            for other, box in app.nav.items():
                if key != other:
                    self.assertFalse(overlap(rect, box), (key, other))

    def test_boxes_and_text(self):
        for size in SIZES:
            for lang in ("ja", "en"):
                with self.subTest(size=size, lang=lang):
                    app, s, h = loaded(size, lang)
                    self.addCleanup(s.folder.cleanup)
                    self.check_layout(app)
                    h.results()
                    self.check_layout(app)
                    app.scroll = app.most
                    self.check_layout(app)
                    app.back()
                    h.guide()
                    self.check_layout(app)
                    app.back()
                    s.steps = {"cpu": ("CPU " * 40, .1, None), "drives": ("測定しています", .43, None),
                               "memory": ("", None, {"status": "passed"})}
                    with patch.object(pages, "Job", return_value=SimpleNamespace(message="進行中", fraction=.2)):
                        for group in (h, None):
                            app.open(pages.JobPage(app, h.t("home.all"), None, None, home=group))
                            self.check_layout(app)
                            app.close(app.page)

    def test_the_way_out_at_each_size(self):
        states = {"nothing": {}, "saved": {"saved": True}, "unsaved": {}, "noUsb": {}, "usbGone": {}, "failed": {}}
        for size in SIZES + ((640, 480),):
            for lang in ("ja", "en"):
                for state in states:
                    with self.subTest(size=size, lang=lang, state=state):
                        app, s, h = loaded(size, lang)
                        self.addCleanup(s.folder.cleanup)
                        s.saved = state == "saved"
                        if state == "nothing":
                            s.condition, s.records = None, {}
                        elif state == "saved":
                            s.written.add("one")
                        elif state == "noUsb":
                            s.identity = None
                        elif state == "usbGone":
                            s.path("/sys/dev/block/8_1").rmdir()
                        elif state == "failed":
                            s.failed = True
                        h.power()
                        self.assertEqual(app.page.state(), state)
                        self.check_layout(app)
                        self.assertEqual(app.most, 0)
                        if state not in ("nothing", "saved"):
                            app.page.discard()
                            self.check_layout(app)
                            self.assertEqual(app.most, 0)
            for lang in ("ja", "en"):
                app, s, h = loaded(size, lang)
                self.addCleanup(s.folder.cleanup)
                page = next(m for m in modules.load() if m.KEY == "looks").page(app, s)
                app.open(page)
                page.answer("clear")
                app.back()
                self.assertIsInstance(app.page, pages.MessagePage)
                self.check_layout(app)

    def test_dev_footer(self):
        spec = importlib.util.spec_from_file_location("stick_start", Path(__file__).parents[2]/"dev/start.py")
        dev = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(dev)
        with patch.object(dev, "came_back"), patch.object(dev, "MEMORY"), \
                patch.object(ui, "App", type("DevApp", (ui.App,), {})), \
                patch.object(operations, "Operations", type("DevOps", (operations.Operations,), {})), \
                patch.object(service, "Server", service.Server), patch.object(modules.link, "Link", modules.link.Link):
            dev.install(server, operations, network, ui, modules.link, wifi)
            for size in SIZES + ((480, 800),):
                for lang in ("ja", "en"):
                    app, session, home = loaded(size, lang)
                    self.addCleanup(session.folder.cleanup)
                    self.assertIn("dev.mark", app.words.table)
                    side = max(app.px(24), (size[0]-app.px(960))//2)
                    end = side+app.fonts.get(13).getlength(app.words("dev.mark"))
                    y = size[1]-app.px(32)
                    pixels = app.image.crop((side, y-app.px(12), int(end), y+app.px(12))).getdata()
                    self.assertTrue(any(r > g+60 for r, g, b in pixels), (size, lang))
                    for w, box in app.hits:
                        if box and box[1] <= y < box[3]:
                            self.assertGreaterEqual(box[0], end, (size, lang, w.id))


class Flow(unittest.TestCase):
    def test_guide(self):
        opened = []
        found = [fake_module(key, auto=False) for key in ("done", "first", "absent", "skip", "last")]
        for module in found:
            module.GROUP = "hand"
            module.page = lambda app, s, m=module: opened.append(m.KEY) or ui.Page(app)
        app, s, home = make(found)
        self.addCleanup(s.folder.cleanup)
        s.record(found[0], {"status": "passed"})
        found[2].present = lambda session: False
        found[4].present = lambda session: session is s
        home.guide()
        guide = app.page
        app.draw()
        self.assertTrue(guide.title().startswith("1/4"))
        press(app, "enter")
        s.record(found[1], {"status": "attention"})
        press(app, "esc")
        self.assertTrue(guide.title().startswith("3/4"))
        self.assertIn(app.words("guide.absent"), [w.status[0] for w in guide.body() if hasattr(w, "status") and w.status])
        press(app, "left", "enter")
        self.assertTrue(guide.title().startswith("4/4"))
        press(app, "enter", "esc")
        self.assertEqual(opened, ["first", "last"])
        self.assertEqual(set(s.records), {"done", "first"})
        press(app, "enter")
        self.assertIsInstance(app.page, pages.FinishPage)
        press(app, "esc")
        self.assertIs(app.page, guide)
        self.assertEqual(guide.at, len(guide.steps))
        press(app, "esc")
        self.assertIs(app.page, home)
        home.guide()
        app.draw()
        press(app, "left", "left", "left", "enter")
        self.assertIs(app.page, home)
        self.assertEqual(opened, ["first", "last"])

    def test_what_is_not_in_this_pc_does_not_stay_open(self):
        found = [fake_module(key, auto=False) for key in ("one", "absent")]
        for module in found:
            module.GROUP = "hand"
        here = []
        found[1].present = lambda session: bool(here)
        app, s, home = make(found)
        self.addCleanup(s.folder.cleanup)
        self.assertEqual((home.counts()[1], home.pending()), ((0, 1), found[:1]))
        self.assertEqual(home.status(found[1])[0], app.words("home.absent"))
        s.record(found[0], {"status": "passed"})
        self.assertEqual(home.counts()[1], (1, 1))
        self.assertNotIn("hand", [a[0] for a in home.actions()])
        results = pages.ResultsPage(home)
        self.assertEqual(results.report()[0], {"status.passed": 1, "home.absent": 1})
        self.assertIn(app.words("results.missing", count=0), [getattr(w, "text", "") for w in results.body()])
        here.append(1)  # It was plugged in later.
        self.assertEqual((home.counts()[1], home.pending()), ((1, 2), found[1:]))
        found[1].present = lambda session: 1 / 0
        self.assertEqual(home.pending(), found[1:])

    def test_counts(self):
        statuses = ["passed", "attention", "cancelled", "failed", "unsupported", "error", "attention", "passed"]
        found = [fake_module("item"+str(i)) for i in range(len(statuses)+1)]
        app, s, h = make(found)
        self.addCleanup(s.folder.cleanup)
        for module, status in zip(found, statuses):
            s.record(module, {"status": status, "seconds": 1})
        s.records[found[7].KEY]["by"] = "person"
        h.results()
        counts, order = app.page.report()
        self.assertEqual(counts, {"status.passed": 1, "status.seen": 1, "status.attention": 2, "status.failed": 1,
                                  "status.error": 1, "status.cancelled": 1, "status.unsupported": 1, "results.none": 1})
        self.assertEqual(order[:3], [found[3], found[1], found[6]])
        app.draw()
        press(app, "enter")
        self.assertIsInstance(app.page, pages.DetailsPage)
        self.assertIs(app.page.module, found[3])

    def test_remote_again(self):
        app, s, h = make([fake_module(), modules.link], identity=None)
        self.addCleanup(s.folder.cleanup)
        s.condition = s.collected
        remote = operations.Operations(app, s, {})
        remote.on_screen = lambda call: call()
        for page in (h, modules.link.page(app, s)):
            if page is not h:
                app.open(page)
            for _ in range(2):
                remote.op_start({"what": "all"}, {})
                app.page.job.thread.join(5)
                app.step()
                self.assertIs(app.page, page)
                self.assertTrue(remote.may_start())
        app.back()
        called = []
        h.run_all(after=lambda: called.append(True))
        settle(app)
        self.assertEqual(called, [True])
        self.assertIs(app.page, h)

    def test_parallel_and_refresh(self):
        a, b = fake_module("a"), fake_module("b")
        app, s, h = make([a, b], identity=None)
        self.addCleanup(s.folder.cleanup)
        s.condition = s.collected
        app.clock = lambda: now
        now = 0
        idle = app.image
        app.step()
        self.assertIs(idle, app.image)
        waiting, finish = threading.Event(), threading.Event()

        def run(session, t, progress, cancelled, others=None):
            progress("reading" if others else "working", .3)
            finish.wait(5)
            return {"status": "passed"}

        b.BESIDE, a.run, b.run = ("a",), run, run
        h.start()
        page = app.page
        try:
            for _ in range(100):
                if all(s.steps.get(k, ("",))[0] for k in ("a", "b")):
                    break
                waiting.wait(.01)
            running = [w.message for w in page.body() if isinstance(w, dashboard.Step) and w.running]
            self.assertEqual(running, ["working", "reading"])
            app.step()
            first = app.image
            for now in (.1, .3, .49):
                page.job.progress("working")
                app.dirty = True
                app.step()
                self.assertIs(first, app.image)
            now = .5
            app.step()
            self.assertIsNot(first, app.image)
        finally:
            finish.set()
            settle(app)
        self.assertIsInstance(app.page, pages.ResultsPage)

    def test_wrap(self):
        font = ui.Fonts(1).get(16)
        for text in ("先に「画面」を開き、確かめる。検査（短いもの）を行う。", "one two three   four", "【次】の「項目」。"):
            for width in range(64, 169, 8):
                lines = ui.wrap(text, font, width)
                self.assertEqual("".join(lines), text)
                for line in lines:
                    self.assertLessEqual(font.getlength(line.rstrip(" ")), width, line)
                    self.assertNotIn(line[-1], "「（【")
                    self.assertNotIn(line[0], "、。）」】")

    def test_no_line_starts_with_a_space(self):
        font = ui.Fonts(1).get(16)
        text = "Nothing is written to the drives in this PC. This only reads and checks."
        for width in range(64, 400):
            lines = ui.wrap(text, font, width)
            self.assertEqual("".join(lines), text)
            self.assertFalse([line for line in lines if line.startswith(" ")], width)

    def test_help_and_link(self):
        keyboard = modules.load(("keyboard",))[0]
        app, session, home = make([keyboard, modules.link])
        self.addCleanup(session.folder.cleanup)
        press(app, "f1")
        self.assertEqual(app.notice[0], "ui.keys")
        home.open(keyboard)
        app.handle(("key", "f1", 59, 1))
        self.assertEqual(app.notice[0], "")
        self.assertIn(59, app.page.held)
        app.close(app.page)
        listener = SimpleNamespace(code="12345678", connected=True, failures=3, port=50000)
        link = SimpleNamespace(state="on", network=SimpleNamespace(address="192.0.2.1"), server=listener, wifi=None,
                               end=lambda: None, renew=lambda: None)
        app.open(modules.link.LinkPage(app, link))
        press(app, "f1")
        self.assertEqual(app.notice[0], "")
        self.assertTrue(app.secret)
        shown = [w.text for w in app.page.body()]
        self.assertIn(app.words("link.connected"), shown)
        listener.failures = 0
        self.assertEqual(shown, [w.text for w in app.page.body()])

    def test_power(self):
        app, s, h = make([])
        self.addCleanup(s.folder.cleanup)
        for name, fields in (("AC", {"type": "Mains", "online": "1"}),
                             ("BAT", {"type": "Battery", "capacity": "72"}),
                             ("bad", {"type": "Battery", "capacity": "SECRET"}),
                             ("mouse", {"type": "Battery", "scope": "Device", "capacity": "18"})):
            path = s.path("/sys/class/power_supply")/name
            path.mkdir(parents=True)
            for key, value in fields.items():
                (path/key).write_text(value)
        with patch.object(s, "sleep", side_effect=InterruptedError) as sleep, \
                patch.object(s, "power_supply", wraps=s.power_supply) as read:
            with self.assertRaises(InterruptedError):
                h.watch_power()
            app.step()
            app.draw()
            sleep.assert_called_once_with(10)
            read.assert_called_once()
        self.assertEqual(h.power_state, ([72], True))
        self.assertIn("72%", str(list(h.facts())))
        self.assertNotIn("SECRET", str(list(h.facts())))

    def test_touch_scroll(self):
        app, s, home = loaded((800, 600), "ja")
        self.addCleanup(s.folder.cleanup)
        home.results()
        app.draw()
        self.assertGreater(app.most, 0)
        for event in (("to", 230, 430), ("press",), ("to", 230, 65), ("release",)):
            app.handle(event)
        app.step()
        self.assertIsInstance(app.page, pages.ResultsPage)
        self.assertGreater(app.scroll, 0)
