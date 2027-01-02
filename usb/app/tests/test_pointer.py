import json
import types
import unittest

import inputs
import modules
import pages
import screen
import session as sessions
import ui

module = modules.load(("pointer",))[0]


class Case(unittest.TestCase):
    def open(self, size=(1366, 768), language="ja"):
        words = ui.Words(language)
        words.add(pages.TEXT)
        words.add(module.TEXT)
        fake = types.SimpleNamespace(kinds=lambda: {"mouse", "pad"}, shift=False)
        self.app = ui.App(screen.MemoryScreen(*size), fake, words)
        self.session = sessions.Session(clock=lambda: 5.0)
        self.home = pages.HomePage(self.app, self.session, [module])
        self.app.open(self.home)
        self.app.open(module.page(self.app, self.session))
        self.page = self.app.page
        self.app.draw()

    def send(self, *event):
        self.app.handle(event)
        self.app.draw()

    def test_a_long_move_marks_the_squares_between_and_the_edges(self):
        self.open()
        self.send("move", -5000, -5000)
        self.send("move", 5000, 0)
        self.assertTrue({(c, 0) for c in range(module.COLUMNS)} <= self.page.visited)
        self.assertEqual(self.page.edges, {"left", "top", "right"})
        self.assertIsNotNone(self.page.trail.getbbox())

    def test_a_finger_that_lands_elsewhere_did_not_travel(self):
        self.open()
        self.send("to", 0, 0)
        self.send("to", 1365, 767)
        self.assertEqual(len(self.page.visited), 2)
        self.assertIsNone(self.page.trail.getbbox())
        self.send("press")
        self.send("to", 0, 767)
        self.assertEqual(len({c for c, r in self.page.visited if r == module.ROWS - 1}), module.COLUMNS)

    def test_the_edge_needs_the_last_two_percent(self):
        self.open((1000, 500))
        self.page.reach(21, 250)
        self.assertEqual(self.page.edges, set())
        self.page.reach(20, 250)
        self.assertEqual(self.page.edges, {"left"})

    def test_buttons_are_counted_and_a_click_elsewhere_does_not_end(self):
        self.open()
        self.send("to", 100, 100)
        for event in (("press",), ("release",), ("right", 1), ("right", 0)):
            self.send(*event)
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.page.clicks, {"left": 1, "right": 1})

    def test_finish_and_answers(self):
        for answer, status in (("noProblem", "passed"), ("somethingWrong", "attention"), ("stopped", "cancelled")):
            for size in ((640, 480), (1366, 768)):
                for language in ("ja", "en"):
                    self.open(size, language)
                    box = self.page.button
                    self.assertTrue(0 <= box[0] < box[2] <= size[0] and 0 <= box[1] < box[3] <= size[1])
                    self.send("to", box[0] + 2, box[1] + 2)
                    self.send("press")
                    self.send("release")
                    self.assertIsInstance(self.app.page, pages.MessagePage)
                    self.assertGreaterEqual(min(b[0] for _, b in self.app.hits), 0, (size, language))
                    next(w for w, _ in self.app.hits if w.id == answer).action()
                    self.assertIs(self.app.page, self.home)
                    record = self.session.records["pointer"]
                    self.assertEqual((record["status"], record["by"], record["touchDevices"]),
                                     (status, "person", ["pad"]))
                    json.dumps(record)
                    self.assertTrue(module.lines(record, self.app.words))

    def test_esc_ends_and_enter_on_the_question_only_goes_back(self):
        self.open()
        self.send("key", "esc", 1, 1)
        self.assertIsInstance(self.app.page, pages.MessagePage)
        self.send("key", "enter", 28, 1)
        self.assertIs(self.app.page, self.page)
        self.assertEqual(self.session.records, {})

    def test_two_mice_stay_separate_even_with_identical_names(self):
        self.open()
        first, second = inputs.Pointer("mouse"), inputs.Pointer("mouse")
        first.name = second.name = "Mouse"
        first.connection = second.connection = "usb"
        pad = inputs.Pointer("pad")
        pad.connection = "i2c"
        keys = inputs.Device()
        keys.kind = "keyboard"
        source = self.app.inputs
        source.devices = {i: ("event", d) for i, d in enumerate((first, second, keys, pad, inputs.Gamepad([], {})))}
        for mouse, event in ((first, ("to", 0, 0)), (first, ("press",)), (second, ("to", 1365, 767)),
                             (second, ("side", 1)), (second, ("middle", 1)), (second, ("extra", 1)),
                             (first, ("scroll", 2)), (second, ("hscroll", -1)), (second, ("hscroll", 1))):
            self.app.handle(inputs.Event(mouse, *event))
        self.app.draw()
        self.assertEqual(self.page.unused(), [pad])
        self.assertEqual(self.page.active.down, {"side", "middle", "extra"})
        record = self.page.record("noProblem")
        self.assertEqual(record["cellsVisited"], 2)
        self.assertEqual(record["leftPresses"], 1)
        self.assertEqual(len(record["devices"]), 3)
        a, b, unused = record["devices"]
        self.assertEqual((a["edgesReached"], b["edgesReached"]), (["left", "top"], ["right", "bottom"]))
        self.assertEqual((a["leftPresses"], b["leftPresses"]), (1, 0))
        self.assertEqual((a["sidePresses"], b["sidePresses"]), (0, 1))
        self.assertEqual((a["verticalSteps"], b["horizontalSteps"]), (2, 2))
        self.assertEqual((b["verticalSteps"], a["horizontalSteps"]), (0, 0))
        self.assertEqual(unused, {**pad.info(), "used": False})
        self.assertEqual(module.lines(record, self.app.words)[-1][1], self.app.words("pointer.unused"))

    def test_what_was_left_alone_is_only_partly_checked(self):
        pad, mouse, touch = ({"kind": kind, "used": True} for kind in ("pad", "mouse", "screen"))
        whole = {"status": "passed", "by": "person", "edgesReached": list(module.EDGES), "leftPresses": 1,
                 "rightPresses": 1, "devices": [pad]}
        for change, expected in (({}, False), ({"edgesReached": ["left"]}, True), ({"rightPresses": 0}, True),
                                 ({"leftPresses": 0}, True), ({"devices": [pad, {**mouse, "used": False}]}, False),
                                 ({"devices": [mouse, {**pad, "used": False}]}, True),
                                 ({"devices": [touch], "leftPresses": 0, "rightPresses": 0}, False)):
            self.assertEqual(module.partly({**whole, **change}), expected, change)
        self.assertFalse(pages.partly({**whole, "status": "attention", "rightPresses": 0}, module))
        self.assertEqual(pages.status_tone({**whole, "rightPresses": 0}, module), "")

    def test_the_right_button_reaches_the_page(self):
        pointer = inputs.Pointer("mouse")
        pointer.feed(inputs.EV_KEY, inputs.BTN_RIGHT, 1)
        self.assertEqual(pointer.feed(inputs.EV_SYN, 0, 0), [("right", 1)])

    def push(self, pad, *fingers):
        """The events of one push and release, with the numbers of a real laptop."""
        events = []
        for slot, (x, y) in enumerate(fingers):
            events += [(3, 0x2F, slot), (3, 0x39, slot + 7), (3, 0x35, x), (3, 0x36, y)]
        events += [(1, inputs.BTN_TOUCH, 1), (1, inputs.BTN_DOUBLETAP, 1)][:len(fingers)]
        events += [(3, 0, fingers[0][0]), (3, 1, fingers[0][1]), (1, inputs.BTN_LEFT, 1), (0, 0, 0)]
        found = [e for event in events for e in pad.feed(*event)]
        # The finger slides to the other side before the button comes up.
        for event in ((3, 0x35, 2000), (1, inputs.BTN_LEFT, 0), (0, 0, 0)):
            found += pad.feed(*event)
        for event in ((3, 0x2F, 0), (3, 0x39, -1), (3, 0x2F, 1), (3, 0x39, -1), (1, inputs.BTN_DOUBLETAP, 0),
                      (1, inputs.BTN_TOUCH, 0), (0, 0, 0)):
            pad.feed(*event)
        return [e for e in found if e[0] not in ("move", "scroll")]

    def test_a_touchpad_that_is_one_big_button(self):
        """It only ever sends "left": the right button of a real laptop was counted as left."""
        left, right = [("press",), ("release",)], [("right", 1), ("right", 0)]
        pad = inputs.Pointer("pad", (1264, 5678), (1122, 4732))
        pad.clickpad = True
        self.assertEqual(self.push(pad, (5000, 4600)), right)
        self.assertEqual(self.push(pad, (2000, 4600)), left)
        self.assertEqual(self.push(pad, (5000, 2000)), left)
        self.assertEqual(self.push(pad, (3000, 2000), (4000, 2100)), right)
        self.assertEqual(self.push(pad, (3000, 2000), (2000, 4600)), left)
        self.assertEqual(self.push(pad, (3000, 2000), (5000, 4600)), right)
        self.assertEqual((pad.slots, pad.holding), ({}, None))
        pad.mt = False  # Only the one position is known.
        self.assertEqual(self.push(pad, (5000, 4600)), right)
        pad.apple = True
        self.assertEqual(self.push(pad, (5000, 4600)), left)


if __name__ == "__main__":
    unittest.main()
