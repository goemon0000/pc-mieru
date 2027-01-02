import tempfile
import unittest
from pathlib import Path

import contents
import pages
import screen
import session as sessions
import ui

SECRET = "SECRET-SERIAL-12345"
SIZES = ((640, 480), (1366, 768))


def ok(value):
    return {"status": "ok", "value": value, "source": "test"}


def no(status):
    return {"status": status, "value": None, "source": "test", "detail": SECRET, "reason": SECRET}


def nvme(**readings):
    values = {"powerOnHours": "4321", "powerCycles": "1234", "temperatureC": 35.0, "dataWrittenBytes": "12300000000000", "dataReadBytes": "999",
              "criticalWarning": 0, "percentageUsed": 3, "availableSparePercent": 100,
              "availableSpareThresholdPercent": 10, "mediaErrors": "0", "unsafeShutdowns": "5", **readings}
    return {"kind": "nvme", **{key: ok(value) for key, value in values.items()}}


def ata(**readings):
    values = {"powerOnHours": "100", "smartPassed": True, "reallocatedSectors": "0", "pendingSectors": "0", **readings}
    return {"kind": "ata", **{key: ok(value) for key, value in values.items()}}


def drive(index, health, model="Sample Drive 500"):
    return {"index": index, "bus": ok("nvme"), "model": ok(model), "capacityBytes": ok(512_110_190_592),
            "serial": ok(SECRET), "health": ok(health)}


def document(drives=(), battery=None, **memory):
    module = {"slot": ok(SECRET), "capacityBytes": ok(8 << 30), "type": ok("ddr4"), "partNumber": ok("FAKE-PART-1"),
              **memory}
    return {
        "format": "pcm-condition/1", "measuredAtUtc": "2026-01-02T03:04:05Z",
        "system": {"product": ok("Sample Book 14"), "secureBoot": ok(True), "serial": ok(SECRET)},
        "cpu": {"name": ok("Sample CPU"), "cores": ok(4), "threads": ok(8)},
        "memory": {"totalBytes": ok(16 << 30), "modules": ok([module])},
        "storage": ok(list(drives)),
        "battery": ok(battery or {"present": ok(True), "designMwh": ok(57000), "fullMwh": ok(50100),
                                  "cycleCount": ok(123), "serial": ok(SECRET)}),
    }


class Contents(unittest.TestCase):
    def setUp(self):
        self.words = ui.Words()
        self.words.add(pages.TEXT)

    def shown(self, doc):
        """(rows by name, every text on the page)"""
        widgets = contents.widgets(doc, self.words)
        rows, texts = {}, []
        for widget in widgets:
            if isinstance(widget, ui.Row):
                rows.setdefault(widget.name, []).append(widget)
                texts += [widget.name, widget.value, widget.detail]
            else:
                texts.append(widget.text)
        return rows, "\n".join(texts)

    def test_an_implausible_battery_has_only_the_ratio(self):
        odd = {"present": ok(True), "designMwh": ok(4500), "fullMwh": ok(3667), "cycleCount": ok(0)}
        rows, text = self.shown(document(battery=odd))
        self.assertEqual(rows["満充電 / 設計"][0].value, "81%")
        self.assertIn("不自然", rows["満充電 / 設計"][0].detail)
        self.assertNotIn("Wh", text)

    def test_values_in_readable_units(self):
        rows, text = self.shown(document([drive(0, nvme())]))
        for name, value in (("PC の時計", "2026-01-02 03:04:05"), ("メモリ", "16 GB"), ("メモリモジュール 1", "8 GB、DDR4"),
                            ("容量", "512.1 GB"), ("使用時間（ドライブの報告値）", "4,321 時間"), ("温度", "35 ℃"),
                            ("書き込み", "12.3 TB"), ("ドライブの警告", "なし"), ("設計容量", "57.0 Wh"),
                            ("充電回数", "123 回"), ("セキュアブート", "有効")):
            self.assertEqual(rows[name][0].value, value, name)
        self.assertIn("合っているかは確かめていません", text)
        # Nothing is colored unless the drive itself says so.
        self.assertEqual({r.tone for group in rows.values() for r in group}, {""})
        self.assertNotIn("警告にあたる値", text)

    def test_only_what_the_device_reports_is_colored(self):
        for health, name, tone in (
                (nvme(criticalWarning=4), "ドライブの警告", "danger"),
                (nvme(percentageUsed=100), "消耗の目安（ドライブの報告）", "warning"),
                (nvme(availableSparePercent=9), "予備領域", "warning"),
                (nvme(mediaErrors="1"), "媒体エラー", "warning"),
                (ata(smartPassed=False), "ドライブの警告", "danger"),
                (ata(reallocatedSectors="8"), "再割り当てセクター", "warning"),
                (ata(pendingSectors="1"), "保留中のセクター", "warning"),
                (ata(offlineUncorrectable="1"), "回復不能セクター", "warning")):
            rows, text = self.shown(document([drive(0, health)]))
            self.assertEqual(rows[name][0].tone, tone, name)
            self.assertIn("警告にあたる値", text, name)
        rows, _ = self.shown(document([drive(0, nvme(percentageUsed=99, availableSparePercent=10))]))
        self.assertEqual({r.tone for group in rows.values() for r in group}, {""})

    def test_missing_values_say_why_in_the_words_of_the_screen(self):
        health = nvme()
        health["temperatureC"] = no("denied")
        doc = document([drive(0, health), {**drive(1, ata()), "health": no("unsupported")}])
        doc["cpu"]["name"] = no("timeout")
        doc["battery"] = no("notCollected")
        rows, text = self.shown(doc)
        self.assertEqual(rows["温度"][0].value, "測れません（読み取りを拒否されました）")
        self.assertEqual(rows["CPU"][0].value, "測れません（時間内に返事がありません）")
        self.assertEqual(rows["状態（SMART）"][0].value, "測れません（この PC では読めません）")
        self.assertEqual(rows["電池"][0].value, "測れません（記録していません）")
        self.assertNotIn(SECRET, text)
        # A reading this kind of drive does not have is not listed as missing.
        self.assertNotIn("CRC エラー", rows)

    def test_memory_type_the_bios_calls_other(self):
        rows, _ = self.shown(document(type=ok("other")))
        row = rows["メモリモジュール 1"][0]
        self.assertEqual((row.value, row.detail), ("8 GB、不明（BIOS が「その他」と回答）", "部品番号: FAKE-PART-1"))
        rows, _ = self.shown(document(type=ok("other"), partNumber=no("unsupported")))
        self.assertEqual(rows["メモリモジュール 1"][0].detail, "")

    def test_drive_counts_and_no_battery(self):
        rows, _ = self.shown(document([], {"present": ok(False)}))
        self.assertEqual((rows["内蔵ドライブ"][0].value, rows["電池"][0].value), ("見つかっていません", "なし"))
        self.assertNotIn("設計容量", rows)
        raid = {"index": 4, "bus": ok("raid"), **{k: no("notCollected") for k in ("model", "capacityBytes", "health")}}
        unread = {**raid, "index": 5, "bus": no("error")}
        rows, _ = self.shown(document([drive(i, nvme()) for i in range(4)] + [raid, unread]))
        self.assertEqual(rows["内蔵ドライブ"][0].value, "6 台")
        self.assertEqual(rows["ファームウェアの RAID で隠れたドライブ"][0].value, "1 台")
        self.assertEqual(rows["あるが読めないドライブ・接続部"][0].value, "1 台")

    def test_broken_documents_are_not_measured_and_leak_nothing(self):
        bad = ({}, [], None, "x", 3, SECRET)
        broken = [None, {}, {"measuredAtUtc": 5, "system": SECRET, "cpu": [SECRET], "memory": None,
                             "storage": ok(SECRET), "battery": ok([SECRET])}]
        broken += [document([item]) for item in bad]
        broken += [document([drive(0, {"kind": SECRET, "powerOnHours": ok(SECRET), "temperatureC": ok(True),
                                       "percentageUsed": ok(-1), "criticalWarning": ok([SECRET])})])]
        broken += [document(type=item) for item in bad]
        odd = document()
        odd["system"]["secureBoot"] = ok(SECRET)
        odd["cpu"]["cores"] = {"status": SECRET, "value": 4}
        odd["memory"]["modules"] = ok([SECRET, None])
        for doc in broken + [odd]:
            _, text = self.shown(doc)
            self.assertNotIn(SECRET, text, doc)

    def test_both_languages_draw_at_both_sizes(self):
        doc = document([drive(i, nvme(criticalWarning=1) if i % 2 else ata(smartPassed=False),
                              "Sample Drive With A Very Long Model Name " * 3) for i in range(4)])
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        for size in SIZES:
            for language in ("ja", "en"):
                self.words.language = language
                app = ui.App(screen.MemoryScreen(*size), None, self.words)
                session = sessions.Session(Path(folder.name))
                session.condition = doc
                app.open(pages.MeasurePage(app, session))
                app.draw()
                _, text = self.shown(doc)
                self.assertNotIn(SECRET, text)
                if language == "en":
                    self.assertNotRegex(text, "[぀-鿿]")
                before = app.scroll
                app.handle(("key", "down", False, True))
                app.draw()
                self.assertGreater(app.scroll, before, (size, language))
                app.handle(("key", "up", False, True))
                app.draw()
                self.assertEqual(app.scroll, before)


if __name__ == "__main__":
    unittest.main()
