import sys
import threading
import types
import unittest
from unittest.mock import patch

import modules
import pages
import screen
import session as sessions
import ui

qr, = modules.load(("qr",))


def ok(value):
    return {"status": "ok", "value": value, "source": "sysfs"}


NO = {"status": "unsupported", "source": "sysfs"}


def drive(capacity=512 * 10**9, hours="1234"):
    return {"model": ok("ExampleModel SERIAL-LIKE-000"), "capacityBytes": ok(capacity), "mediaType": ok("ssd"),
            "health": ok({"powerOnHours": NO if hours is None else ok(hours)})}


def condition():
    return {"measuredAtUtc": "2026-12-24T00:00:00Z",
            "system": {"manufacturer": ok("架空電機"), "product": ok("Sample Book 14")},
            "cpu": {"name": ok("Imaginary CPU 9000 @ 2.40GHz"), "cores": ok(4), "threads": ok(8)},
            "memory": {"totalBytes": ok(16 * 1024**3), "modules": ok([{"partNumber": ok("PART-SECRET")}])},
            "storage": ok([drive()]),
            "battery": ok({"present": ok(True), "designMwh": ok(50000), "fullMwh": ok(41000), "cycleCount": ok(321)})}


def words(language="ja"):
    table = ui.Words(language)
    table.add(pages.TEXT)
    table.add(qr.TEXT)
    table.add({f"c{n}.title": (f"とても長い名前の検査その{n}", f"A check with a long name {n}") for n in range(40)})
    return table


def fake_library(side=45):
    """Stands for python3-qrcode, which is not on every PC that runs the tests."""
    seen = []

    class Code:
        def __init__(self, **options):
            pass

        def add_data(self, data, optimize=None):
            seen.append(data)

        def make(self, fit=True):
            pass

        def get_matrix(self):
            return [[(x + y) % 2 == 0 for x in range(side)] for y in range(side)]
    module = types.SimpleNamespace(QRCode=Code, constants=types.SimpleNamespace(ERROR_CORRECT_M=0))
    return patch.dict(sys.modules, {"qrcode": module}), seen


class Summary(unittest.TestCase):
    def session(self, **records):
        session = sessions.Session()
        session.condition = condition()
        session.records = records
        return session

    def test_what_is_in_it_and_what_is_not(self):
        session = self.session(c1={"status": "passed"}, c2={"status": "passed", "by": "person"},
                               c3={"status": "attention", "serialNumber": "SECRET-RECORD"})
        text = qr.summary(session, words())
        for part in ("架空電機 Sample Book 14", "4コア8スレッド", "16GB", "SSD 512GB", "1234時間", "82%", "321回",
                     "異常を検出せず: とても長い名前の検査その1", "問題なし（目視）: とても長い名前の検査その2",
                     "注意: とても長い名前の検査その3"):
            self.assertIn(part, text)
        for part in ("SERIAL", "SECRET", "ExampleModel", "://"):
            self.assertNotIn(part, text)

    def test_a_module_with_words_of_its_own(self):
        # The list of supported processors is not checked, so "no problem found" would say too much.
        windows, = modules.load(("windows",))
        table = words()
        table.add(windows.TEXT)
        text = qr.summary(self.session(windows={"status": "passed"}), table)
        self.assertIn("読めた項目は満たす（対応 CPU は未確認）: Windows 11 の要件", text)
        self.assertNotIn("異常を検出せず: Windows", text)

    def test_a_part_left_unchecked_is_not_called_fine(self):
        found = modules.load(("keyboard", "sound", "looks"))
        table = words()
        for module in found:
            table.add(module.TEXT)
        mine = {"status": "passed", "by": "person"}
        for left, word in ((True, "一部だけ確認（目視）"), (False, "問題なし（目視）")):
            answers = {"answers": {"a": "yes", "b": "skip" if left else "yes"}}
            text = qr.summary(self.session(keyboard={**mine, "notPressed": ["Q"] if left else []},
                                           sound={**mine, **answers}, looks={**mine, **answers}), table)
            self.assertEqual([line for line in text.splitlines() if "目視" in line],
                             [word + ": " + "、".join(table(m.KEY + ".title") for m in found)])

    def test_unread_values_are_said_and_links_are_left_out(self):
        session = self.session()
        pc = session.condition
        pc["system"] = {"manufacturer": ok("http://www.example.invalid/"), "product": NO}
        pc["storage"] = ok([drive(hours=None)])
        pc["battery"] = NO
        text = qr.summary(session, words())
        self.assertIn("機種: 測れず", text)
        self.assertIn("使用時間は測れず", text)
        self.assertIn("電池: 測れず", text)
        self.assertIn("検査はしていません", text)
        self.assertNotIn("example", text)
        pc["battery"] = ok({"present": ok(False), "designMwh": NO, "fullMwh": NO})
        pc["storage"] = NO
        text = qr.summary(session, words())
        self.assertIn("電池: なし", text)
        self.assertIn("ドライブ: 測れず", text)

    def test_never_longer_than_the_screen_can_show(self):
        session = self.session(**{f"c{n}": {"status": "passed"} for n in range(40)})
        session.condition["storage"] = ok([drive()] * 30)
        for language in ("ja", "en"):
            t = words(language)
            text = qr.summary(session, t)
            self.assertLessEqual(len(text.encode()), qr.LIMIT)
            self.assertTrue(text.endswith(t("qr.cut")))
            self.assertIn(t("qr.moreDrives", count=26), text)


class Screen(unittest.TestCase):
    def open(self, size=(640, 480), language="ja", measured=True):
        app = ui.App(screen.MemoryScreen(*size), None, words(language))
        session = sessions.Session()
        if measured:
            session.condition = condition()
        app.open(qr.page(app, session))
        app.draw()
        return app, session

    def test_the_largest_code_keeps_three_pixels_a_module(self):
        patcher, seen = fake_library(117)
        with patcher:
            app, _ = self.open()
            code = app.page.body()[0]
            self.assertGreaterEqual(code.unit(app, 640), 3)
            self.assertLessEqual(code.height(app, 640), 480 - app.px(56) - app.px(64) - app.px(16))

    def test_the_code_is_drawn_from_the_text(self):
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                patcher, seen = fake_library()
                with patcher:
                    app, session = self.open(size, language)
                    self.assertEqual(seen, [qr.summary(session, app.words).encode()])
                    code = app.page.body()[0]
                    unit = code.unit(app, size[0])
                    # The top left module is dark and its neighbour is light.
                    left, top = (size[0] - unit * 45) // 2, app.px(56) + app.px(12)
                    near = [app.image.getpixel((left + unit // 2 + at * unit, top + unit // 2)) for at in (0, 1)]
                    self.assertEqual(near, [(0, 0, 0), (255, 255, 255)])

    def test_without_the_library_the_text_is_still_shown(self):
        with patch.dict(sys.modules, {"qrcode": None}):
            app, _ = self.open()
            labels = [w.text for w in app.page.body()]
        self.assertEqual(labels[0], app.words("qr.noCode"))
        self.assertIn("架空電機", labels[-1])

    def test_it_measures_first(self):
        def measure(session, progress=None):
            session.condition = condition()
        patcher, seen = fake_library()
        with patcher, patch.object(sessions.Session, "measure", measure):
            app, _ = self.open(measured=False)
            self.assertEqual(seen, [])
            app.handle(("key", "enter", 0, 1))
            app.page.job.thread.join(5)
            app.step()
            self.assertIsInstance(app.page, qr.QrPage)
            self.assertEqual(len(seen), 1)


if __name__ == "__main__":
    unittest.main()
