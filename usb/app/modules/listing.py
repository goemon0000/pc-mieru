"""The text to paste into a sale and a picture for its photos. docs/SPEC-RESALE.md, sections 3 and 4."""
import importlib
import io

from PIL import Image, ImageDraw

import pages
import ui
from collector import normalize, words
from ui import Button, Label, Page, Picture

KEY, KIND, AUTO, GROUP = "listing", None, False, "output"

TEXT = {
    "listing.title": ("出品用の文と画像", "Text and picture for a sale"),
    "listing.about": ("フリマアプリやオークションに貼る文と、写真として載せる画像を作ります。",
                      "Makes a text to paste into a sale, and a picture to add to its photos."),
    "listing.notMeasuredYet": ("まだ計測していません。先に計測してください。", "Not measured yet. Measure the PC first."),
    "listing.measure": ("計測する", "Measure"),
    "listing.measureFailed": ("計測できませんでした。", "The measurement did not work."),
    "listing.showPicture": ("画像を見る", "Picture"),
    "listing.showText": ("文を見る", "Text"),
    "listing.length": ("文は {count} 文字です。↑↓ キーか PageUp・PageDown で送れます。",
                       "The text has {count} characters. Scroll with the up and down keys or PageUp and PageDown."),
    "listing.shortened": ("{limit} 文字に収めるため、細かい行を省きました。",
                          "Some detail lines were left out to fit {limit} characters."),
    "listing.long": ("{limit} 文字を超えています。貼る所に合わせて削ってください。",
                     "Longer than {limit} characters. Trim it where you paste it."),
    "listing.fill": ("「（ここに記入）」の所は、貼った後に自分で書いてください。",
                     "Fill in every \"(write here)\" yourself after pasting."),
}

# The words of the text and the picture. They are not screen words: build() has no screen,
# and the fields a seller fills in include the warranty.
DOC = {
    "sample": ("【サンプル】実際の計測ではありません", "[SAMPLE] Not a real measurement"),
    "configuration": ("【PC の構成（計測）】", "[PC configuration (measured)]"),
    "health": ("【記憶媒体の状態（計測）】", "[Storage condition (measured)]"),
    "batteryHead": ("【電池（計測）】", "[Battery (measured)]"),
    "checksHead": ("【動作の点検】", "[Checks]"),
    "system": ("【機種の細目（計測）】", "[System details (measured)]"),
    "peripheral": ("【画面・ネットワーク（計測）】", "[Display and network (measured)]"),
    "caution": ("【注意（機器・点検の報告）】", "[Caution (device and check reports)]"),
    "missingHead": ("【測れなかった物】", "[Items not measured]"),
    "seller": ("【出品者の記入】", "[Seller's notes]"),
    "missing": ("測れませんでした", "not measured"),
    "notRun": ("調べていません", "not checked"),
    "noMeasurement": ("計測していません", "not measured"),
    "none": ("なし", "none"),
    "model": ("機種", "Model"),
    "cpu": ("CPU", "CPU"),
    "cores": ("{n}コア", "{n} cores"),
    "threads": ("{n}スレッド", "{n} threads"),
    "coreCount": ("コア数", "cores"),
    "threadCount": ("スレッド数", "threads"),
    "memory": ("メモリ", "Memory"),
    "emptySlots": ("空き {n}", "{n} free slots"),
    "saidSlots": ("PC の報告では空き {n}", "{n} free slots reported by the PC"),
    "slots": ("総スロット数", "total slots"),
    "storage": ("記憶媒体", "Storage"),
    "storageN": ("記憶媒体 {n}", "Storage {n}"),
    "capacity": ("容量", "capacity"),
    "gpu": ("GPU", "GPU"),
    "display": ("画面", "Display"),
    "inches": ("{n} インチ", "{n} in"),
    "network": ("ネットワーク", "Network"),
    "ethernet": ("有線 LAN", "Ethernet"),
    "wifi": ("Wi-Fi", "Wi-Fi"),
    "bluetooth": ("Bluetooth", "Bluetooth"),
    "notebook": ("ノート", "Notebook"),
    "desktop": ("デスクトップ", "Desktop"),
    "allInOne": ("一体型", "All-in-one"),
    "tablet": ("タブレット", "Tablet"),
    "mini": ("ミニ PC", "Mini PC"),
    "server": ("サーバー", "Server"),
    "state": ("状態", "condition"),
    "hours": ("使用時間", "power-on time"),
    "hoursReported": ("使用時間（ドライブの報告値）", "power-on time (drive report)"),
    "hoursValue": ("{n} 時間", "{n} h"),
    "powerCycles": ("電源投入回数", "power cycles"),
    "times": ("{n} 回", "{n}"),
    "written": ("書き込み", "data written"),
    "wear": ("消耗の目安（ドライブの報告）", "wear estimate (drive report)"),
    "spare": ("予備領域", "available spare"),
    "driveWarning": ("ドライブの警告", "drive warning"),
    "reported": ("あり", "reported"),
    "mediaErrors": ("媒体エラー", "media errors"),
    "reallocated": ("再割り当てセクター", "reallocated sectors"),
    "pending": ("保留中のセクター", "pending sectors"),
    "uncorrectable": ("回復不能セクター", "uncorrectable sectors"),
    "warnDrive": ("ドライブが警告を報告", "the drive reports a warning"),
    "warnWear": ("消耗の目安 100% 以上", "reported wear estimate at least 100%"),
    "warnSpare": ("予備領域がしきい値未満", "reported spare below threshold"),
    "battery": ("電池", "Battery"),
    "design": ("設計容量", "design capacity"),
    "full": ("満充電容量", "full charge capacity"),
    "oddBattery": ("設計の {ratio}（PC の報告した容量は不自然です）",
                   "{ratio} of design (implausible capacity reported by PC)"),
    "cell": ("電池 {n}", "Battery {n}"),
    "cardOmitted": ("一部の項目を省略（詳細は説明文へ）", "Some rows omitted. See the description."),
    "batteryValue": ("設計 {design} → 満充電 {full}（{ratio}）", "design {design} -> full charge {full} ({ratio})"),
    "cycles": ("充電回数", "charge cycles"),
    "bios": ("BIOS 日付", "BIOS date"),
    "secureBoot": ("セキュアブート", "Secure Boot"),
    "tpm": ("TPM", "TPM"),
    "on": ("有効", "On"),
    "off": ("無効", "Off"),
    "byEye": ("（目視）", " (by eye)"),
    "partlyByEye": ("一部だけ確認（目視）", "partly checked (by eye)"),
    "noProblemByEye": ("問題なし（目視）", "no problem (by eye)"),
    "warnFound": ("{name}: {status}", "{name}: {status}"),
    "warnUnfinished": ("{name}: 最後まで調べられていません（{status}）", "{name}: the check did not finish ({status})"),
    "write": ("（ここに記入）", "(write here)"),
    "cosmetic": ("傷・汚れ（外観）", "Cosmetic condition"),
    "defects": ("分かっている不具合", "Known defects"),
    "repairs": ("交換・修理", "Replacements and repairs"),
    "accessories": ("付属品", "Accessories"),
    "warranty": ("動作の保証・返品", "Warranty and returns"),
    "purchasedAt": ("購入時期", "Purchase date"),
    "usage": ("使い方", "Usage"),
    "smoking": ("喫煙・ペット", "Smoking and pets"),
    "osIncluded": ("OS・使用権", "OS and license"),
    "wiped": ("データ消去", "Data wiping"),
    "measured": ("PCミエル USB 版で測った日: {date}", "Measured with PCMieru USB: {date}"),
    "clock": ("（日時は PC の時計による）版 {version}", "(according to the PC's clock), version {version}"),
    "disclaimer": ("計測した時点の値で、今後の動作を保証する物ではありません。",
                   "These values were measured at the time shown and do not guarantee future operation."),
    "withheld": ("（この PC の識別番号と同じ文字があるため省きました）",
                 "(left out: it matched an identification number of this PC)"),
    "footer": ("PCミエル USB 版で測定 {date}（PC の時計）", "Measured with PCMieru USB {date} (PC clock)"),
    "footerPlain": ("PCミエル USB 版", "PCMieru USB"),
    "moreDrives": ("ほか {n} 台", "{n} more drives"),
    "moreCautions": ("ほか {n} 件の注意（詳細は説明文へ）", "{n} more cautions (see the text)"),
    "cardCaution": ("注意", "Caution"),
    "cardChecks": ("動作の点検", "Checks"),
    "cardBattery": ("設計の {ratio}（{full} / {design}）・充電回数: {cycles}",
                    "{ratio} of design ({full} / {design}), charge cycles: {cycles}"),
}

# The checks that are always listed, so that one that was not run says so.
CHECKS = {"cpu": ("CPU", "CPU"), "memory": ("メモリ", "Memory"), "drives": ("記憶媒体", "Storage"),
          "windows": ("Windows", "Windows"), "keyboard": ("キーボード", "Keyboard"), "screen": ("画面", "Screen"),
          "pointer": ("マウス・タッチ", "Mouse and touch")}

LIMIT = 1000  # characters of a description in the common flea market apps, counted like SPEC-RESALE section 4
# What goes first when the text is too long; 0 stays.
KEEP, HEALTH, BATTERY, SELLER, CHECK_DETAIL, SYSTEM, PERIPHERAL = 0, 4, 5, 6, 7, 8, 9


def ok(value):
    """The value of a measured field, or None."""
    return value.get("value") if isinstance(value, dict) and value.get("status") == "ok" else None


def decimal_size(count):
    return f"{count / 1e12:.3g} TB" if count >= 1e12 else f"{count / 1e9:.3g} GB"


def memory_size(count):
    return f"{count / 1024 ** 3:.3g} GB"


def leaks(text, identifiers):
    """The rule of Collector.text: a short identifier counts only as a word of its own."""
    whole, separate = normalize(text), words(text)
    return any(marker in separate if len(marker) < 5 else marker in whole for marker in identifiers)


class Facts:
    """Everything the text and the picture say, in one language."""

    def __init__(self, session, language):
        self.session, self.language = session, language
        self.missing, self.warnings, self.sections = {}, [], []
        self.specs, self.drives, self.checks = [], [], []  # for the picture
        self.observations, self.has_looks = [], False
        self.keep_on_card = set()
        self.model = self.s("noMeasurement")
        condition = session.condition
        self.date = condition["measuredAtUtc"][:16].replace("T", " ") if condition else self.s("noMeasurement")
        if condition:
            self.describe(condition)
        else:
            self.section("configuration", [(self.s("noMeasurement"), KEEP)])
        self.read_checks()
        self.close()

    def s(self, key, **values):
        return DOC[key][0 if self.language == "ja" else 1].format(**values)

    def section(self, head, lines):
        self.sections.append((head, lines))

    def value(self, raw, part, label, show=str):
        """The text of a measured field. A field that was not read is said so and listed."""
        found = ok(raw)
        if found is None:
            self.lack(part, label)
            return self.s("missing")
        return show(found)

    def lack(self, part, label):
        labels = self.missing.setdefault(part, [])
        if label != part and label not in labels:
            labels.append(label)

    def pair(self, name, value):
        return f"{name}: {value}"

    def join(self, parts):
        return ("／" if self.language == "ja" else " / ").join(parts)

    def paren(self, text):
        return f"（{text}）" if self.language == "ja" else f" ({text})"

    def describe(self, d):
        system, cpu, memory = d.get("system", {}), d.get("cpu", {}), d.get("memory", {})
        model_part = self.s("model")
        names = [ok(system.get("manufacturer")), ok(system.get("product"))]
        if names[1] is None:
            self.lack(model_part, model_part)
            names[1] = self.s("missing")
        self.model = " ".join(n for n in names if n)
        chassis = ok(system.get("chassis"))
        main = [(self.pair(model_part, self.model + (self.paren(self.s(chassis)) if chassis in DOC else "")), KEEP)]

        part = self.s("cpu")
        name = self.value(cpu.get("name"), part, part)
        counts = [self.s(key, n=ok(cpu.get(key))) if ok(cpu.get(key)) else
                  f"{self.s(label)} {self.value(cpu.get(key), part, self.s(label))}"
                  for key, label in (("cores", "coreCount"), ("threads", "threadCount"))]
        text = f"{name} {(' ' if self.language == 'ja' else ', ').join(counts)}"
        main.append((self.pair(part, text), KEEP))
        self.specs += [(part, name), ("", (" " if self.language == "ja" else ", ").join(counts))]

        part = self.s("memory")
        text = self.value(memory.get("totalBytes"), part, part, memory_size)
        modules, slots = ok(memory.get("modules")), ok(memory.get("slotsTotal"))
        if modules:
            sizes, kinds = {}, []
            for module in modules:
                size = ok(module.get("capacityBytes"))
                size = memory_size(size) if size else self.s("missing")
                sizes[size] = sizes.get(size, 0) + 1
                kind, speed = ok(module.get("type")), ok(module.get("speedMtPerSec"))
                kind = "-".join(str(v) for v in (kind.upper() if kind and kind != "other" else None, speed) if v)
                if kind and kind not in kinds:
                    kinds.append(kind)
            details = [", ".join(f"{size}×{count}" for size, count in sizes.items())] + kinds
            if slots is not None and slots >= len(modules):
                # The firmware of some notebooks also counts sockets that are not on the board.
                free = slots - len(modules)
                details.append(self.s("saidSlots" if free else "emptySlots", n=free))
            else:
                self.lack(part, self.s("slots"))
            text += self.paren(("・" if self.language == "ja" else ", ").join(details))
        main.append((self.pair(part, text), KEEP))
        self.specs.append((part, text))

        gpus = ok(d.get("gpus"))
        if gpus is None:
            main.append((self.pair("GPU", self.value(d.get("gpus"), "GPU", "GPU")), KEEP))
        for gpu in gpus or []:
            main.append((self.pair("GPU", self.value(gpu.get("name"), "GPU", "GPU")), KEEP))

        health = self.describe_storage(d.get("storage"), main)
        battery = self.describe_battery(d.get("battery"))
        self.section("configuration", main)
        self.section("health", health)
        self.section("batteryHead", battery)
        self.describe_rest(d, system)

    def describe_storage(self, storage, main):
        part, health = self.s("storage"), []
        drives = ok(storage)
        if drives is None:
            text = self.value(storage, part, part)
            main.append((self.pair(part, text), KEEP))
            self.drives.append((part, text))
        elif not drives:
            main.append((self.pair(part, self.s("none")), KEEP))
            self.drives.append((part, self.s("none")))
        for number, drive in enumerate(drives or [], 1):
            label = self.s("storageN", n=number)
            model = self.value(drive.get("model"), label, self.s("model"))
            size = self.value(drive.get("capacityBytes"), label, self.s("capacity"), decimal_size)
            bus, media = ok(drive.get("bus")), ok(drive.get("mediaType"))
            kind = " ".join({"ssd": "SSD", "hdd": "HDD", "emmc": "eMMC", "nvme": "NVMe", "sata": "SATA",
                             "raid": "RAID", "usb": "USB"}[v] for v in (bus, media if media != bus else None)
                            if v not in (None, "other"))
            text = f"{size}{self.paren(kind) if kind else ''}"
            main.append((self.pair(label, f"{model} {text}"), KEEP))
            self.drives.append((label, f"{text} {model}"))
            health += self.describe_health(label, drive.get("health"))
        return health

    def describe_health(self, label, raw):
        h = ok(raw)
        if h is None:
            return [(self.pair(label, self.pair(self.s("state"), self.value(raw, label, self.s("state")))), KEEP)]
        nvme = h.get("kind") == "nvme"
        count = lambda v: f"{int(v):,}"

        def read(key, name, show):
            return self.pair(self.s(name), self.value(h.get(key), label, self.s(name), show))

        use = [read("powerOnHours", "hours" if nvme else "hoursReported",
                    lambda v: self.s("hoursValue", n=count(v))),
               read("powerCycles", "powerCycles", lambda v: self.s("times", n=count(v)))]
        if nvme or ok(h.get("dataWrittenBytes")) is not None:
            use.append(read("dataWrittenBytes", "written", lambda v: decimal_size(int(v))))
        critical, passed = h.get("criticalWarning"), h.get("smartPassed")
        flagged = ok(critical) not in (None, 0) or ok(passed) is False
        judged = critical if nvme else passed
        if flagged:
            warning = self.s("reported")
        else:
            warning = self.value(judged, label, self.s("driveWarning"), lambda v: self.s("none"))
        state = [self.pair(self.s("driveWarning"), warning)]
        if flagged:
            self.warnings.append(self.pair(label, self.s("warnDrive")))
        if nvme:
            state += [read("percentageUsed", "wear", lambda v: f"{v:g}%"),
                      read("availableSparePercent", "spare", lambda v: f"{v:g}%")]
            used, spare, floor = (ok(h.get(k)) for k in
                                  ("percentageUsed", "availableSparePercent", "availableSpareThresholdPercent"))
            if used is not None and used >= 100:
                self.warnings.append(self.pair(label, f"{self.s('warnWear')} ({used:g}%)"))
            if spare is not None and floor is not None and spare < floor:
                self.warnings.append(self.pair(label, self.s("warnSpare")))
        counters = [("mediaErrors", "mediaErrors")] if nvme else [
            ("reallocatedSectors", "reallocated"), ("pendingSectors", "pending"),
            ("offlineUncorrectable", "uncorrectable")]
        for key, name in counters:
            line = read(key, name, count)
            if ok(h.get(key)) is not None and int(ok(h.get(key))) > 0:
                self.warnings.append(self.pair(label, line))
                state.append(line)
            elif ok(h.get(key)) is None:
                state.append(line)
        # What the drive warns about stays even in a short text.
        # One entry per drive, so that no name is left without its lines.
        return [("\n".join([label, "  " + self.join(use), "  " + self.join(state)]), KEEP if flagged else HEALTH)]

    def describe_battery(self, raw):
        part = self.s("battery")
        measured = self.session.records.get("battery", {})
        if measured.get("batteries") and measured.get("status") in ("passed", "attention"):
            return []  # The check below has an entry for each battery.
        battery, short = ok(raw), None
        if battery is None:
            text = self.value(raw, part, part)
        elif ok(battery.get("present")) is False:
            text = self.s("none")
        elif not any(ok(battery.get(name)) is not None for name in ("present", "designMwh", "fullMwh", "cycleCount")):
            # One line, not one "could not measure" for every number.
            text = self.value(battery.get("present"), part, part)
        else:
            design, full = ok(battery.get("designMwh")), ok(battery.get("fullMwh"))
            wh = lambda name: self.value(battery.get(name + "Mwh"), part, self.s(name), lambda v: f"{v / 1000:.1f} Wh")
            ratio = self.s("missing")
            if design and full is not None:
                percent = full / design * 100
                ratio = f"{percent:.0f}%"
                if 79.5 <= percent < 80 or 100 < percent <= 100.5:
                    ratio = f"{percent:.3f}".rstrip("0").rstrip(".") + "%"
            if design and design < 10000:
                text = self.s("oddBattery", ratio=ratio)
                self.specs.append((part, text))
                return [(text, KEEP)]
            text = self.s("batteryValue", design=wh("design"), full=wh("full"), ratio=ratio)
            cycles = self.value(battery.get("cycleCount"), part, self.s("cycles"),
                                lambda v: self.s("times", n=f"{v:,}"))
            text = self.join([text, self.pair(self.s("cycles"), cycles)])
            short = self.s("cardBattery", ratio=ratio, full=wh("full"), design=wh("design"), cycles=cycles)
        self.specs.append((part, short or text))
        return [(text, BATTERY)]

    def describe_rest(self, d, system):
        details = []
        for key, name, show in (("biosDate", "bios", str), ("secureBoot", "secureBoot",
                                lambda v: self.s("on" if v else "off")), ("tpmVersion", "tpm", str)):
            found = ok(system.get(key))
            details.append(self.pair(self.s(name), self.s("missing") if found is None else show(found)))
        self.section("system", [(self.join(details), SYSTEM)])

        lines = []
        displays = ok(d.get("displays"))
        part = self.s("display")
        if displays is None:
            lines.append((self.pair(part, self.value(d.get("displays"), part, part)), PERIPHERAL))
        for display in displays or []:
            if ok(display.get("internal")) is False:
                continue  # A monitor on the desk is not part of the sale.
            size = [self.s("inches", n=f"{v:g}") for v in [ok(display.get("diagonalInches"))] if v]
            width, height = ok(display.get("widthPx")), ok(display.get("heightPx"))
            size.append(f"{width}×{height}" if width and height else self.s("missing"))
            text = " ".join(size)
            lines.append((self.pair(part, text), PERIPHERAL))
            self.specs.append((part, text))
        adapters = ok(d.get("network"))
        part = self.s("network")
        if adapters is None:
            lines.append((self.pair(part, self.value(d.get("network"), part, part)), PERIPHERAL))
        else:
            kinds = dict.fromkeys(self.s(ok(a.get("kind"))) for a in adapters if ok(a.get("kind")) in DOC)
            lines.append((self.pair(part, ", ".join(kinds) or self.s("none")), PERIPHERAL))
        self.section("peripheral", lines)

    def cell(self, cell, t):
        ratio = cell["fullPercentOfDesign"]
        design, full = cell["designWh"], cell["fullWh"]
        value = f"{ratio:.2f}".rstrip("0").rstrip(".") + "%" if ratio is not None else self.s("missing")
        if design is not None and design < 10:
            return self.s("oddBattery", ratio=value)
        if not design or full is None:
            return t("battery.ratio", n=value.rstrip("%")) if ratio is not None else value
        return self.s("batteryValue", design=f"{design:.1f} Wh", full=f"{full:.1f} Wh", ratio=value)

    def observation(self, key, record, module, t, name, lines):
        if key == "battery":
            cells = record["batteries"]
            for i, cell in enumerate(cells, 1):
                label = self.s("cell", n=i) if len(cells) > 1 else self.s("battery")
                detail = self.cell(cell, t)
                self.observations.append((label, detail))
                self.keep_on_card.add(label)
                lines.append((self.pair(label, detail), KEEP))
                ratio = cell["fullPercentOfDesign"]
                if ratio is not None and ratio < 80:
                    self.warnings.append(self.s("warnFound", name=label, status=t("status.attention")))
            return

        if key == "ports":
            detail = module.sale_summary(record, t, self.language)
        else:
            rows = module.lines(record, t)
            if key in ("looks", "sound"):
                rows = [r for r in rows if r[1] != t(key + ".skip")]
            detail = self.join([self.pair(label, value) if label else value for label, value, _ in rows])
        if not detail:
            return
        if key == "looks":
            self.has_looks = True
        if record["status"] == "attention" or key == "looks":
            self.keep_on_card.add(name)
        self.observations.append((name, detail))
        lines.append((self.pair(name, detail), KEEP))
        if record["status"] == "attention":
            warning = t("status.attention")
            if record.get("by") == "person":
                warning += self.s("byEye")
            self.warnings.append(self.s("warnFound", name=name, status=warning))

    def read_checks(self):
        records = self.session.records
        lines = []
        for key in [*CHECKS, *(k for k in records if k not in CHECKS and k != KEY)]:
            try:
                module = importlib.import_module("modules." + key)
            except ImportError:
                module = None
            t = ui.Words(self.language)
            t.add(ui.COMMON)
            t.add(pages.TEXT)
            t.add(getattr(module, "TEXT", {}))
            if key + ".title" in t.table:
                name = t(key + ".title")
            elif key in CHECKS:
                name = CHECKS[key][0 if self.language == "ja" else 1]
            else:
                continue
            record = records.get(key)
            if not record:
                lines.append((self.pair(name, self.s("notRun")), KEEP))
                self.checks.append((name, self.s("notRun"), "dim"))
                continue
            status, by_person = record["status"], record.get("by") == "person"
            if key in ("battery", "looks", "sound", "camera", "ports"):
                if status in ("passed", "attention") and module:
                    try:
                        self.observation(key, record, module, t, name, lines)
                    except (KeyError, TypeError, ValueError):
                        self.lack(name, self.s("missing"))
                continue
            word = t(getattr(module, "WORDS", {}).get(status, "status." + status))
            if pages.partly(record, module):
                word = self.s("partlyByEye")
                self.lack(name, word)
            elif by_person and status == "passed":
                word = self.s("noProblemByEye")
            elif by_person and status in ("attention", "failed"):
                word += self.s("byEye")
            lines.append((self.pair(name, word), KEEP))
            if status in ("unsupported", "cancelled", "error"):
                self.lack(name, word)
            self.checks.append((name, word, pages.status_tone(record, module) if status in pages.TONE else "dim"))
            if status in ("failed", "attention"):
                self.warnings.append(self.s("warnFound", name=name, status=word))
            elif status in ("cancelled", "error"):
                self.warnings.append(self.s("warnUnfinished", name=name, status=word))
            if status == "error" or not hasattr(module, "lines"):
                continue
            try:
                found = list(module.lines(record, t))
            except Exception:  # The status above stays; only the details of a broken record are lost.
                lines.append(("  " + self.s("missing"), KEEP))
                continue
            for label, value, tone in found:
                text = self.pair(label, value) if label else str(value)
                lines.append(("  " + text, KEEP if tone in ("warning", "danger") else CHECK_DETAIL))
        self.section("checksHead", lines)

    def close(self):
        """What follows the measured parts: cautions, what is missing, the seller's fields and the date."""
        self.section("caution", [("・" + w, KEEP) for w in self.warnings])
        lacking = [self.pair(part, ", ".join(labels)) if labels else part for part, labels in self.missing.items()]
        if not self.session.condition:
            lacking.insert(0, self.pair(self.s("configuration").strip("【】[]"), self.s("noMeasurement")))
        self.section("missingHead", [("・" + line, KEEP) for line in lacking] or [(self.s("none"), KEEP)])
        seller = [(self.pair(self.s(key), self.s("write")), KEEP)
                  for key in ("cosmetic", "defects", "repairs", "accessories", "warranty")
                  if key != "cosmetic" or not self.has_looks]
        seller += [(self.pair(self.s(key), self.s("write")), SELLER)
                   for key in ("purchasedAt", "usage", "smoking", "osIncluded", "wiped")]
        self.section("seller", seller)

    def safe(self, text):
        """The last look before anything leaves: no serial number or address of this PC."""
        return self.s("withheld") if leaks(text, self.session.identifiers) else text

    def is_sample(self):
        def sources(node):
            if isinstance(node, dict):
                yield str(node.get("source", ""))
                node = node.values()
            elif not isinstance(node, list):
                return
            for item in node:
                yield from sources(item)
        return any(source.startswith("fake") for source in sources(self.session.condition))

    def text(self):
        """(text, lines were left out). The least important lines go first, from the bottom."""
        sections = [(head, list(lines)) for head, lines in self.sections]
        head = [self.s("sample")] if self.is_sample() else []
        footer = [self.s("measured", date=self.date), self.s("clock", version=self.session.version),
                  self.s("disclaimer")]

        def join():
            body = [line for name, lines in sections if lines
                    for line in [self.s(name)] + [text for text, _ in lines]]
            return "\n".join(self.safe(line) for entry in head + body + footer
                             for line in entry.split("\n")) + "\n"

        result, cut = join(), False
        while len(result.encode("utf-16-le")) // 2 > LIMIT:
            droppable = [(priority, at, i) for at, (_, lines) in enumerate(sections)
                         for i, (_, priority) in enumerate(lines) if priority]
            if not droppable:
                break
            _, at, i = max(droppable)
            del sections[at][1][i]
            result, cut = join(), True
        return result, cut


# --- the picture

SIDE, MARGIN = 1080, 44


def clipped(text, font, width, most):
    """At most this many lines; a long model name ends in an ellipsis."""
    lines = list(ui.wrap(text, font, width))
    if len(lines) > most:
        last = lines[most - 1]
        while last and font.getlength(last + "…") > width:
            last = last[:-1]
        lines = lines[:most - 1] + [last + "…"]
    return lines


def render(facts, scale, drives_shown, compact=0, cautions=None):
    """(image, height used). The sizes stay readable when the picture is shown small."""
    fonts = ui.Fonts(scale)
    image = Image.new("RGB", (SIDE, SIDE), ui.SURFACE)
    pen = ImageDraw.Draw(image)
    px = lambda size: round(size * scale)
    inner = SIDE - 2 * MARGIN

    def write(x, y, text, size, color, width, most=2):
        font = fonts.get(size)
        for line in clipped(facts.safe(text), font, width, most):
            pen.text((x, y), line, color, font)
            y += px(size * 1.3)
        return y

    # The name of the PC on the accent color.
    name = facts.safe(facts.model)
    if facts.is_sample():
        name = facts.s("sample").split(("】" if facts.language == "ja" else "]"))[0].strip("【[") + ": " + name
    title = clipped(name, fonts.get(64), inner, 2)
    head = px(28) * 2 + len(title) * px(64 * 1.25)
    pen.rectangle((0, 0, SIDE, head), ui.ACCENT)
    y = px(28)
    for line in title:
        pen.text((MARGIN, y), line, ui.SURFACE, fonts.get(64))
        y += px(64 * 1.25)
    y = head + px(16)

    drives = facts.drives[:drives_shown]
    omitted = len(facts.drives) > drives_shown
    if omitted:
        drives = drives + [(facts.s("storage"), facts.s("moreDrives", n=len(facts.drives) - drives_shown))]
    specs = facts.specs[:3] + drives + facts.specs[3:]
    checks, details = facts.checks, facts.observations
    # First remove repeated verdicts (the cautions below stay), then the
    # peripheral specs, then routine observations. Keep the person's damage report.
    if compact:
        checks = []
    if compact >= 2:
        specs = facts.specs[:3] + drives
    if compact >= 3:
        details = [(name, value) for name, value in details if name in facts.keep_on_card]
    if compact >= 4:
        specs = []
    omitted |= (len(specs) < len(facts.specs) + len(drives) or len(checks) < len(facts.checks)
                or len(details) < len(facts.observations))
    column = px(230)
    for number, (label, value) in enumerate(specs):
        left = write(MARGIN, y + px(6), label, 34, ui.DIM, column - px(12))
        # A drive is one line: its size and kind come first, a long model name is cut.
        right = write(MARGIN + column, y, value, 44, ui.TEXT, inner - column, 1 if 3 <= number < 3 + len(drives) else 2)
        y = max(left, right) + px(8)

    warnings = facts.warnings
    if cautions is not None and cautions < len(warnings):
        warnings = warnings[:cautions] + [facts.s("moreCautions", n=len(warnings) - cautions)]
    if warnings:
        # Balance the full warning texts across two columns on a busy card.
        columns = 2 if len(warnings) > 3 else 1
        width = (inner - px(24)) // columns
        step = px(36 * 1.3)
        groups = [[] for _ in range(columns)]
        for warning in warnings:
            shortest = min(groups, key=len)
            shortest.extend(ui.wrap(facts.safe(warning), fonts.get(36), width - px(12)))
        tall = step * (max(map(len, groups)) + 1) + px(20)
        pen.rectangle((MARGIN - 12, y + px(6), SIDE - MARGIN + 12, y + px(6) + tall), (253, 236, 236), ui.DANGER, 4)
        at = y + px(14)
        pen.text((MARGIN + px(8), at), facts.s("cardCaution"), ui.DANGER, fonts.get(36))
        for i, lines in enumerate(groups):
            for j, line in enumerate(lines, 1):
                pen.text((MARGIN + px(8) + i * width, at + j * step), line, ui.DANGER, fonts.get(36))
        y += tall + px(18)

    if checks:
        pen.line((MARGIN, y + px(6), SIDE - MARGIN, y + px(6)), ui.BORDER, 3)
        y = write(MARGIN, y + px(16), facts.s("cardChecks"), 34, ui.DIM, inner) + px(4)
        third = inner // 3
        for first in range(0, len(checks), 3):
            bottom = y
            for at, (name, word, tone) in enumerate(checks[first:first + 3]):
                x = MARGIN + at * third
                below = write(x, y, name, 30, ui.DIM, third - px(12))
                bottom = max(bottom, write(x, below, word, 36, ui.TONES[tone], third - px(12), 4))
            y = bottom + px(8)

    for name, detail in details:
        y = write(MARGIN, y, facts.pair(name, detail), 32, ui.TEXT, inner, 100) + px(8)

    if omitted:
        y = write(MARGIN, y, facts.s("cardOmitted"), 32, ui.DIM, inner) + px(8)
    foot = SIDE - px(30 * 1.3) - px(16)
    footer = facts.s("footer", date=facts.date[:10]) if facts.session.condition else facts.s("footerPlain")
    write(MARGIN, foot, footer, 30, ui.DIM, inner, 1)
    return image, y + (SIDE - foot)


def card(facts):
    for scale in (1.15, 1.0, 0.92, 0.84, 0.76, 0.68, 0.6):
        for drives in range(min(3, max(1, len(facts.drives))), 0, -1):
            image, used = render(facts, scale, drives)
            if used <= SIDE:
                return image
    for compact in range(1, 5):
        image, used = render(facts, 0.6, 1, compact)
        if used <= SIDE:
            return image
    # A PC with very many cautions: say how many are left out. A picture that cannot be made would also fail the save.
    for cautions in range(len(facts.warnings) - 1, -1, -1):
        image, used = render(facts, 0.6, 1, 4, cautions)
        if used <= SIDE:
            break
    return image


def text_file(session):
    return Facts(session, session.language).text()[0].encode("utf-8")


def card_file(session):
    data = io.BytesIO()
    card(Facts(session, session.language)).save(data, "PNG")
    return data.getvalue()


OUTPUTS = {"listing": ("txt", text_file), "card": ("png", card_file)}


# --- the page

class ListingPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.picture, self.note, self.made = session, False, ("", ""), None

    def title(self):
        return self.t("listing.title")

    def content(self):
        """(text, lines were left out, picture), made again only when something changed."""
        key = (self.session.language, id(self.session.condition),
               [(name, record.get("finishedAtUtc")) for name, record in self.session.records.items()])
        if not self.made or self.made[0] != key:
            facts = Facts(self.session, key[0])
            self.made = key, (*facts.text(), card(facts))
        return self.made[1]

    def body(self):
        widgets = [Label(self.t(self.note[0]), 16, self.note[1])] if self.note[0] else []
        if not self.session.condition:
            return widgets + [Label(self.t("listing.about"), tone="dim"), Label(self.t("listing.notMeasuredYet"))]
        text, cut, image = self.content()
        if self.picture:
            return widgets + [Picture(image)]
        count = len(text.encode("utf-16-le")) // 2
        widgets.append(Label(self.t("listing.length", count=count), 13, "dim"))
        if cut:
            widgets.append(Label(self.t("listing.shortened", limit=LIMIT), 13, "warning"))
        if count > LIMIT:
            widgets.append(Label(self.t("listing.long", limit=LIMIT), 13, "warning"))
        widgets.append(Label(self.t("listing.fill"), 13, "dim"))
        return widgets + [Label(text.rstrip("\n"))]

    def buttons(self):
        if not self.session.condition:
            return super().buttons() + [Button(self.t("listing.measure"), self.measure, "measure", primary=True)]
        return super().buttons() + [
            Button(self.t("listing.showText" if self.picture else "listing.showPicture"), self.switch, "switch"),
            Button(self.t("home.save"), self.save, "save", primary=True, enabled=self.session.identity is not None)]

    def raw(self, event):
        # Up and down read on; left and right still move between the buttons.
        if event[0] == "key" and event[1] in ("up", "down"):
            if event[3]:
                self.app.scroll += self.app.px(60) * (1 if event[1] == "down" else -1)
            return True
        return False

    def switch(self):
        self.picture, self.app.scroll = not self.picture, 0

    def measure(self):
        def ended(result, problem):
            self.note = ("listing.measureFailed", "danger") if problem else ("", "")
        self.app.open(pages.JobPage(self.app, self.t("listing.measure"),
                                    lambda progress, cancelled: self.session.measure(), ended))

    def save(self):
        def ended(result, problem):
            self.note = pages.save_failure(self.session) if problem else ("home.saved", "good")
        self.app.open(pages.JobPage(self.app, self.t("home.save"),
                                    lambda progress, cancelled: self.session.save(), ended))


page = ListingPage
