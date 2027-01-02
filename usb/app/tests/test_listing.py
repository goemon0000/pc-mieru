import io
import types
import unittest
from unittest import mock

from PIL import Image

import modules
import pages
import screen
import session as sessions
import ui
from tests.test_app import settle

listing = modules.load(("listing",))[0]


def v(value):
    return {"status": "ok", "value": value, "source": "linux"}


def gone(status="unsupported"):
    return {"status": status, "value": None, "source": "linux"}


def drive(model="Testdrive T1", **health):
    h = {"kind": "nvme", "powerOnHours": v("4321"), "powerCycles": v("1234"),
         "dataWrittenBytes": v("23400000000000"), "percentageUsed": v(3), "availableSparePercent": v(100),
         "availableSpareThresholdPercent": v(10), "criticalWarning": v(0), "mediaErrors": v("0")}
    h.update(health)
    return {"index": 0, "model": v(model), "bus": v("nvme"), "mediaType": v("ssd"),
            "capacityBytes": v(1000204886016), "health": v(h)}


def condition(drives=(), model="Examplebook 14", **parts):
    module = {"slot": "1", "capacityBytes": v(8 * 1024 ** 3), "type": v("ddr5"), "speedMtPerSec": v(5600)}
    d = {"system": {"manufacturer": v("Acme"), "product": v(model), "chassis": v("notebook"),
                    "biosDate": v("2025-01-31"), "secureBoot": v(True), "tpmVersion": v("2.0")},
         "cpu": {"name": v("Acme Fictional Processor 1200"), "cores": v(8), "threads": v(16)},
         "memory": {"totalBytes": v(16 * 1024 ** 3), "slotsTotal": v(2), "modules": v([module, dict(module)])},
         "gpus": v([{"name": v("Acme Graphics")}]), "storage": v(list(drives) or [drive()]),
         "battery": v({"present": v(True), "designMwh": v(57000), "fullMwh": v(49200), "cycleCount": v(212)}),
         "displays": v([{"widthPx": v(1920), "heightPx": v(1080), "diagonalInches": v(14.0), "internal": v(True)}]),
         "network": v([{"kind": v("wifi")}]),
         "measuredAtUtc": "2031-02-03T04:05:00Z", "clockTrusted": False}
    d.update(parts)
    return d


def make(measured=None, records=None, identifiers=()):
    return types.SimpleNamespace(condition=measured, records=records or {}, identifiers=set(identifiers),
                                 version="9.9.9", identity=("8:1", "sda"), language="ja")


def passed(**more):
    return {"status": "passed", **more}


def empty():
    return make()


def normal():
    return make(condition(), {"cpu": passed(), "memory": passed(), "keyboard": passed(by="person")})


def bad():
    hurt = drive("Testdrive Worn", criticalWarning=v(1), percentageUsed=v(104), mediaErrors=v("7"))
    return make(condition([hurt]), {"cpu": passed(), "memory": {"status": "failed"}, "drives": {"status": "attention"},
                                     "screen": {"status": "failed", "by": "person"}, "windows": {"status": "error"}})


def many():
    long = "Extraordinarily Long Fictional Model Name Ultra Performance Edition ZZ-9000X (2031) Rev.B"
    drives = [drive(f"{long} {n}", criticalWarning=v(1), mediaErrors=v("9")) for n in range(6)]
    return make(condition(drives, model=long), {key: {"status": "failed"} for key in listing.CHECKS})


def text_of(session, language="ja"):
    return listing.Facts(session, language).text()[0]


class TextTest(unittest.TestCase):
    def test_measured_values_and_seller_fields(self):
        text = text_of(normal())
        for part in ("機種: Acme Examplebook 14（ノート）", "8コア 16スレッド", "メモリ: 16 GB（8 GB×2・DDR5-5600・空き 0）",
                     "使用時間: 4,321 時間", "電源投入回数: 1,234 回", "書き込み: 23.4 TB", "ドライブの警告: なし",
                     "設計 57.0 Wh → 満充電 49.2 Wh（86%）／充電回数: 212 回", "キーボード: 問題なし（目視）",
                     "分かっている不具合: （ここに記入）", "付属品: （ここに記入）",
                     "PCミエル USB 版で測った日: 2031-02-03 04:05", "日時は PC の時計による）版 9.9.9"):
            self.assertIn(part, text)
        self.assertNotIn("不具合なし", text)

    def test_english(self):
        text = text_of(normal(), "en")
        for part in ("Model: Acme Examplebook 14 (Notebook)", "Windows 11 requirements: not checked", "Known defects: (write here)",
                     "no problem (by eye)"):
            self.assertIn(part, text)
        self.assertNotRegex(text, "[ぁ-んァ-ヶ一-龠]")

    def test_a_part_left_unchecked_is_not_called_fine(self):
        record = passed(by="person", answer="restUnknown", keysPressed=70, keysTotal=75, notPressed=["Q"],
                        stuckKeys=[])
        facts = listing.Facts(make(condition(), {"keyboard": record}), "ja")
        text = facts.text()[0]
        self.assertIn("キーボード: 一部だけ確認（目視）\n", text)
        self.assertIn("・キーボード: 一部だけ確認（目視）", text)
        self.assertNotIn("キーボード: 問題なし", text)
        self.assertIn(("キーボード", "一部だけ確認（目視）", ""), facts.checks)

    def test_checks_not_run_are_said_so(self):
        text = text_of(normal())
        for name in ("内蔵ドライブの読み取り検査", "Windows 11 の要件", "画面の表示", "マウス・タッチ"):
            self.assertIn(f"{name}: 調べていません", text)

    def test_unread_values_are_said_so_and_listed(self):
        worn = drive(powerOnHours=gone(), criticalWarning=gone("permissionDenied"))
        battery = v({"present": v(True), "designMwh": v(0), "fullMwh": v(100), "cycleCount": gone()})
        text = text_of(make(condition([worn], cpu={"name": gone("error"), "cores": gone(), "threads": v(2)},
                                      battery=battery, displays=gone())))
        for part in ("CPU: 測れませんでした コア数 測れませんでした 2スレッド", "使用時間: 測れませんでした",
                     "ドライブの警告: 測れませんでした", "（測れませんでした）", "画面: 測れませんでした",
                     "・記憶媒体 1: 使用時間, ドライブの警告", "・電池: 充電回数"):
            self.assertIn(part, text)
        self.assertNotIn("ドライブの警告: なし", text)

    def test_nothing_measured(self):
        text = text_of(empty())
        self.assertIn("計測していません", text)
        self.assertIn("CPU の検査: 調べていません", text)

    def test_free_memory_slots_are_what_the_pc_said(self):
        measured = condition()
        measured["memory"]["slotsTotal"] = v(4)
        self.assertIn("・PC の報告では空き 2）", text_of(make(measured)))
        self.assertIn(", 2 free slots reported by the PC)", text_of(make(measured), "en"))

    def test_no_battery_and_battery_over_design(self):
        self.assertIn("【電池（計測）】\nなし", text_of(make(condition(battery=v({"present": v(False)})))))
        battery = v({"present": v(True), "designMwh": v(50000), "fullMwh": v(52000), "cycleCount": v(1)})
        self.assertIn("（104%）", text_of(make(condition(battery=battery))))

    def test_battery_that_cannot_be_seen_is_one_short_line(self):
        battery = v({"present": gone("unsupported"), "designMwh": gone(), "fullMwh": gone(), "cycleCount": gone()})
        text = text_of(make(condition(battery=battery)))
        self.assertIn("【電池（計測）】\n測れませんでした\n", text)
        self.assertNotIn("設計 測れませんでした", text)

    def test_bad_results_are_not_hidden(self):
        text = text_of(bad())
        caution = text.split("【注意（機器・点検の報告）】")[1].split("【")[0]
        for part in ("記憶媒体 1: ドライブが警告を報告", "消耗の目安 100% 以上 (104%)", "媒体エラー: 7",
                     "メモリ: 異常を検出", "内蔵ドライブの読み取り検査: 注意", "画面の表示: 異常を検出（目視）",
                     "Windows 11 の要件: 最後まで調べられていません"):
            self.assertIn(part, caution)
        self.assertIn("・Windows 11 の要件: 検査できず", text.split("【測れなかった物】")[1])

    def test_drive_warning_limits(self):
        def cautions(**health):
            return listing.Facts(make(condition([drive(**health)])), "ja").warnings
        self.assertEqual(cautions(percentageUsed=v(99), availableSparePercent=v(10)), [])
        self.assertTrue(cautions(percentageUsed=v(100)))
        self.assertTrue(cautions(availableSparePercent=v(9)))
        ata = {"kind": "ata", "smartPassed": v(True), "reallocatedSectors": v("0"), "pendingSectors": v("0"),
               "offlineUncorrectable": v("0")}

        def sata(**more):
            d = drive()
            d["health"] = v({**ata, **more})
            return listing.Facts(make(condition([d])), "ja").warnings
        self.assertEqual(sata(), [])
        self.assertTrue(sata(smartPassed=v(False)))
        self.assertTrue(sata(pendingSectors=v("1")))

    def test_short_text_keeps_what_matters(self):
        session = bad()
        session.condition["storage"]["value"] += [drive(f"Testdrive Spare {n}") for n in range(3)]
        text, cut = listing.Facts(session, "ja").text()
        self.assertTrue(cut)
        for part in ("【注意", "【測れなかった物】", "メモリ: 異常を検出", "Windows 11 の要件: 検査できず", "キーボード: 調べていません",
                     "分かっている不具合: （ここに記入）", "版 9.9.9"):
            self.assertIn(part, text)
        self.assertLessEqual(len(text), listing.LIMIT)
        self.assertNotIn("【画面・ネットワーク", text)
        # A kept warning line still says which drive it is about.
        health = text.split("【記憶媒体の状態（計測）】\n")[1].split("【")[0]
        self.assertRegex(health, r"\A記憶媒体 1\n  使用時間[^\n]*\n  ドライブの警告: あり")
        self.assertNotRegex(health, r"記憶媒体 \d\n(?!  )")

    def test_warnings_stay_even_over_the_limit(self):
        text = listing.Facts(many(), "ja").text()[0]
        self.assertGreater(len(text), listing.LIMIT)
        for part in ("・記憶媒体 6: 媒体エラー: 9", "マウス・タッチ: 異常を検出", "分かっている不具合: （ここに記入）"):
            self.assertIn(part, text)

    def test_text_that_fits_is_whole(self):
        text, cut = listing.Facts(normal(), "ja").text()
        self.assertFalse(cut)
        self.assertIn("【画面・ネットワーク", text)

    def test_sample_is_marked(self):
        sample = condition()
        sample["cpu"]["name"]["source"] = "fake:sample"
        self.assertTrue(text_of(make(sample)).startswith("【サンプル】"))
        self.assertNotIn("サンプル", text_of(normal()))
        drawn = []
        with mock.patch.object(listing.ImageDraw.ImageDraw, "text", lambda self, xy, s, *a, **k: drawn.append(s)):
            listing.card(listing.Facts(make(sample), "ja"))
        self.assertTrue([s for s in drawn if s.startswith("サンプル: Acme")])

    def test_lines_of_a_check_module_and_a_broken_one(self):
        def lines(record, t):
            if "boom" in record:
                raise KeyError("boom")
            return [("細目", "値 1", ""), ("", "悪い値", "danger")]
        fake = types.SimpleNamespace(TEXT={"cpu.title": ("演算装置", "Processor")}, lines=lines)
        real = listing.importlib.import_module
        with mock.patch.object(listing.importlib, "import_module",
                               lambda name: fake if name == "modules.cpu" else real(name)):
            text = text_of(make(records={"cpu": passed()}))
            self.assertIn("演算装置: 異常を検出せず\n  細目: 値 1\n  悪い値", text)
            broken = text_of(make(records={"cpu": {"status": "failed", "boom": 1}}))
            self.assertIn("演算装置: 異常を検出\n  測れませんでした", broken)
            self.assertNotIn("細目", text_of(make(records={"cpu": {"status": "error"}})))

    def test_identifiers_never_leave(self):
        session = make(condition([drive("Disk SN-ZQ98 76")], model="Host ab12"), identifiers={"snzq9876", "ab12"})
        facts = listing.Facts(session, "ja")
        text = facts.text()[0]
        for part in ("ZQ98", "ab12"):
            self.assertNotIn(part, text)
        self.assertIn("省きました", text)
        drawn = []
        with mock.patch.object(listing.ImageDraw.ImageDraw, "text", lambda self, xy, s, *a, **k: drawn.append(s)):
            listing.card(facts)
        for part in ("ZQ98", "ab12"):
            self.assertFalse([s for s in drawn if part in s])
        # A short identifier inside a longer word is a coincidence, as in the collector.
        self.assertIn("Zab123", text_of(make(condition(model="Zab123"), identifiers={"ab12"})))


class CardTest(unittest.TestCase):
    def test_everything_fits(self):
        for make_session in (empty, normal, bad, many):
            for language in ("ja", "en"):
                with self.subTest(case=make_session.__name__, language=language):
                    facts = listing.Facts(make_session(), language)
                    used = []
                    render = listing.render

                    def record(*args):
                        image, height = render(*args)
                        used.append(height)
                        return image, height
                    with mock.patch.object(listing, "render", record):
                        self.assertEqual(listing.card(facts).size, (1080, 1080))
                    self.assertLessEqual(used[-1], 1080)

    def test_too_many_cautions_are_counted_instead_of_failing(self):
        for language, words in (("ja", "ほか {} 件の注意"), ("en", "{} more cautions")):
            with self.subTest(language=language):
                facts = listing.Facts(bad(), language)
                facts.warnings = [f"Caution {n}: " + "long words " * 4 for n in range(120)]
                drawn, text = [], listing.ImageDraw.ImageDraw.text

                def record(self, xy, line, *args, **options):
                    drawn.append((xy[1], line))
                    return text(self, xy, line, *args, **options)
                heights, render = [], listing.render

                def measure(*args):
                    drawn.clear()
                    image, height = render(*args)
                    heights.append(height)
                    return image, height
                with mock.patch.object(listing.ImageDraw.ImageDraw, "text", record), \
                        mock.patch.object(listing, "render", measure):
                    self.assertEqual(listing.card(facts).size, (1080, 1080))
                self.assertLessEqual(heights[-1], 1080)
                shown = sum(line.startswith("Caution ") and line[8:9].isdigit() for _, line in drawn)
                self.assertGreater(shown, 10)
                self.assertIn(words.format(120 - shown), " ".join(line for _, line in drawn))

    def test_a_pass_that_leaves_something_open_is_whole_and_not_green(self):
        session = normal()
        session.records["windows"] = passed(items={})
        for language, word in (("ja", "読めた項目は満たす（対応 CPU は未確認）"),
                               ("en", "Met where read (CPU list not checked)")):
            with self.subTest(language=language):
                facts = listing.Facts(session, language)
                tones = {text: tone for _, text, tone in facts.checks}
                self.assertEqual(tones[word], "")
                self.assertIn("good", tones.values())
                drawn, clipped = [], listing.clipped

                def record(text, *args):
                    drawn.append((text, "".join(clipped(text, *args))))
                    return clipped(text, *args)
                with mock.patch.object(listing, "clipped", record):
                    listing.card(facts)
                shown = [lines for text, lines in drawn if text == word]
                self.assertTrue(shown)
                self.assertEqual({lines.replace(" ", "") for lines in shown}, {word.replace(" ", "")})

    def test_an_unread_cycle_count_is_named_on_the_picture(self):
        battery = v({"present": v(True), "designMwh": v(48200), "fullMwh": v(43200), "cycleCount": gone()})
        for language, words in (("ja", "充電回数: 測れませんでした"), ("en", "charge cycles: not measured")):
            specs = dict(listing.Facts(make(condition(battery=battery)), language).specs)
            self.assertIn(words, " ".join(specs.values()))

    def test_outputs_are_files(self):
        session = normal()
        session.language = "en"
        self.assertIn("Model:", listing.OUTPUTS["listing"][1](session).decode("utf-8"))
        image = Image.open(io.BytesIO(listing.OUTPUTS["card"][1](session)))
        self.assertEqual((image.format, image.size), ("PNG", (1080, 1080)))


class PageTest(unittest.TestCase):
    def open(self, session, size=(640, 480), language="ja"):
        session.language = language
        words = ui.Words(language)
        words.add(pages.TEXT)
        words.add(listing.TEXT)
        app = ui.App(screen.MemoryScreen(*size), None, words)
        page = listing.page(app, session)
        app.open(page)
        app.draw()
        return app, page

    def test_draws_text_and_picture(self):
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                for session in (empty(), many()):
                    app, page = self.open(session, size, language)
                    if session.condition:
                        page.switch()
                        app.draw()

    def test_keys_scroll_the_text(self):
        app, page = self.open(normal())
        self.assertTrue(page.raw(("key", "down", None, True)))
        app.draw()
        self.assertGreater(app.scroll, 0)
        self.assertFalse(page.raw(("key", "left", None, True)))

    def test_a_new_result_changes_the_open_page(self):
        session = normal()
        app, page = self.open(session)
        before = page.content()
        self.assertIs(page.content(), before)
        session.records["qr"] = passed(finishedAtUtc="2031-02-03T04:06:00Z")
        self.assertIsNot(page.content(), before)

    def test_the_button_on_the_start_page_changes_the_language_of_the_files(self):
        session = normal()
        app, _ = self.open(session)
        home = pages.HomePage(app, session, [])
        home.language()
        self.assertEqual((app.words.language, session.language), ("en", "en"))
        self.assertIn("Model:", listing.OUTPUTS["listing"][1](session).decode("utf-8"))

    def test_save_needs_a_drive(self):
        session = normal()
        session.identity = None
        app, page = self.open(session)
        self.assertFalse(page.buttons()[-1].enabled)

    def test_a_failed_save_says_whether_the_drive_is_gone(self):
        for gone, words in ((False, "home.saveFailed"), (True, "home.usbGone")):
            app, page = self.open(normal())
            page.session.save = mock.Mock(side_effect=OSError)
            with mock.patch.object(pages, "usb_gone", return_value=gone):
                page.save()
                settle(app)
            self.assertEqual(page.note, (words, "danger"))


if __name__ == "__main__":
    unittest.main()
