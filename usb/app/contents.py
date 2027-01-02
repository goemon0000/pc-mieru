"""What is in this PC, from pcm-condition/1: the same range as collector.summary(), in the words of the screen.

Only the fields named here are shown, and a value only when its status is ok."""
from session import collector
from ui import Label, Row

TEXT = {
    "in.system": ("PC の構成（計測）", "PC configuration (measured)"),
    "in.clock": ("PC の時計", "PC clock"),
    "in.clockNote": ("PC の時計。合っているかは確かめていません", "The clock of this PC. Whether it is right was not checked"),
    "in.product": ("機種", "Model"),
    "in.cpu": ("CPU", "CPU"),
    "in.secureBoot": ("セキュアブート", "Secure Boot"),
    "in.on": ("有効", "On"),
    "in.off": ("無効", "Off"),
    "in.cores": ("コア数", "Cores"),
    "in.threads": ("スレッド数", "Threads"),
    "in.memory": ("メモリ", "Memory"),
    "in.module": ("メモリモジュール {number}", "Memory module {number}"),
    "in.otherType": ("不明（BIOS が「その他」と回答）", "Unknown (the BIOS answers “Other”)"),
    "in.partNumber": ("部品番号: {value}", "Part number: {value}"),
    "in.listSeparator": ("、", ", "),
    "in.health": ("記憶媒体の状態（計測）", "Storage condition (measured)"),
    "in.drives": ("内蔵ドライブ", "Internal drives"),
    "in.drivesCount": ("{number} 台", "{number}"),
    "in.drivesNone": ("見つかっていません", "None found"),
    "in.hidden": ("ファームウェアの RAID で隠れたドライブ", "Drives hidden by the firmware RAID mode"),
    "in.unread": ("あるが読めないドライブ・接続部", "Drives or storage controllers found but not readable"),
    "in.drive": ("ドライブ {number}", "Drive {number}"),
    "in.model": ("型番", "Model"),
    "in.capacity": ("容量", "Capacity"),
    "in.smart": ("状態（SMART）", "Condition (SMART)"),
    "in.reported": ("ドライブが警告にあたる値を報告しています", "The drive reports warning values"),
    "in.powerOnHours": ("使用時間（ドライブの報告値）", "Power-on time (drive report)"),
    "in.powerCycles": ("電源投入回数", "Power cycles"),
    "in.temperatureC": ("温度", "Temperature"),
    "in.dataWrittenBytes": ("書き込み", "Data written"),
    "in.dataReadBytes": ("読み込み", "Data read"),
    "in.criticalWarning": ("ドライブの警告", "Drive warning"),
    "in.percentageUsed": ("消耗の目安（ドライブの報告）", "Wear estimate (drive report)"),
    "in.availableSparePercent": ("予備領域", "Available spare"),
    "in.availableSpareThresholdPercent": ("予備領域のしきい値", "Spare threshold"),
    "in.mediaErrors": ("媒体エラー", "Media errors"),
    "in.unsafeShutdowns": ("安全でない電源断", "Unsafe shutdowns"),
    "in.smartPassed": ("ドライブの警告", "Drive warning"),
    "in.reallocatedSectors": ("再割り当てセクター", "Reallocated sectors"),
    "in.pendingSectors": ("保留中のセクター", "Pending sectors"),
    "in.offlineUncorrectable": ("回復不能セクター", "Offline uncorrectable sectors"),
    "in.crcErrors": ("CRC エラー", "CRC errors"),
    "in.noWarning": ("なし", "None"),
    "in.warningCode": ("あり（コード {code}）", "Reported (code {code})"),
    "in.smartFailed": ("あり（SMART の自己判定が不合格）", "Reported (SMART self-assessment failed)"),
    "in.hours": ("{value} 時間", "{value} h"),
    "in.times": ("{value} 回", "{value}"),
    "in.battery": ("電池（計測）", "Battery (measured)"),
    "in.batteryPresent": ("電池", "Battery"),
    "in.batteryNone": ("なし", "None"),
    "in.design": ("設計容量", "Design capacity"),
    "in.full": ("満充電容量", "Full charge capacity"),
    "in.ratio": ("満充電 / 設計", "Full / design"),
    "in.oddBattery": ("PC の報告した容量は不自然です。", "The capacity reported by the PC is implausible."),
    "in.cycles": ("充電回数", "Charge cycles"),
    "in.atThatTime": ("計測した時点の値です。今後の動作は分かりません。",
                      "Values at the time of measurement. They do not tell how the PC will work later."),
    "in.missing": ("測れません（{reason}）", "Not measured ({reason})"),
    "in.unsupported": ("この PC では読めません", "cannot be read on this PC"),
    "in.denied": ("読み取りを拒否されました", "reading was refused"),
    "in.timeout": ("時間内に返事がありません", "no answer in time"),
    "in.error": ("読み取りに失敗しました", "reading failed"),
    "in.gone": ("途中で見えなくなりました", "disappeared while reading"),
    "in.notCollected": ("記録していません", "not recorded"),
}

REASONS = ("unsupported", "denied", "timeout", "error", "gone", "notCollected")
BROKEN = (AttributeError, KeyError, IndexError, TypeError, ValueError, OverflowError)


def text_of(value):
    if not isinstance(value, str):
        raise ValueError()
    return value


def count(value):
    """A number, or a counter that is too large for a JSON number and so is written as digits."""
    if isinstance(value, bool) or not isinstance(value, (int, str)) or int(value) < 0:
        raise ValueError()
    return int(value)


def decimal(value):
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError()
    return value


def flag(value):
    if type(value) is not bool:
        raise ValueError()
    return value


def get(node, *names):
    """node[name]..., or None when the document is not shaped that way."""
    for name in names:
        node = node.get(name) if isinstance(node, dict) else None
    return node


def status(wrapped):
    return get(wrapped, "status")


def ok(wrapped, convert):
    """The converted value, or None when it was not measured or does not have the right type."""
    try:
        return convert(wrapped["value"]) if wrapped["status"] == "ok" else None
    except BROKEN:
        return None


class View:
    def __init__(self, t):
        self.t, self.widgets = t, []

    def heading(self, key, **values):
        self.widgets.append(Label(self.t(key, **values), 14, "dim", 2))

    def row(self, name, value, tone="", detail=""):
        self.widgets.append(Row(name, value, tone, detail))

    def missing(self, reason):
        return self.t("in.missing", reason=self.t("in." + (reason if reason in REASONS else "error")))

    def field(self, name, wrapped, convert, show=str, warn=lambda x: False, tone="warning", detail=""):
        """One row. warn is only what the device itself says."""
        value = ok(wrapped, convert)
        if value is None:
            reason = status(wrapped)
            self.row(name, self.missing("error" if reason == "ok" else reason), "dim", detail)
        else:
            self.row(name, show(value), tone if warn(value) else "", detail)

    def bytes(self, name, wrapped, binary=False):
        self.field(name, wrapped, count, lambda n: collector.readable_bytes(n, binary))


def widgets(document, t):
    view = View(t)
    system(view, document)
    storage(view, get(document, "storage"))
    battery(view, get(document, "battery"))
    view.widgets.append(Label(t("in.atThatTime"), 14, "dim"))
    return view.widgets


def system(view, document):
    t = view.t
    view.heading("in.system")
    measured = get(document, "measuredAtUtc")
    view.row(t("in.clock"), measured.removesuffix("Z").replace("T", " ") if isinstance(measured, str)
             else view.missing("error"), "", t("in.clockNote"))
    view.field(t("in.product"), get(document, "system", "product"), text_of)
    view.field(t("in.cpu"), get(document, "cpu", "name"), text_of)
    view.field(t("in.secureBoot"), get(document, "system", "secureBoot"), flag, lambda on: t("in.on" if on else "in.off"))
    view.field(t("in.cores"), get(document, "cpu", "cores"), count)
    view.field(t("in.threads"), get(document, "cpu", "threads"), count)
    view.bytes(t("in.memory"), get(document, "memory", "totalBytes"), True)
    for number, module in enumerate(ok(get(document, "memory", "modules"), list) or [], 1):
        memory_module(view, number, module)


def memory_module(view, number, module):
    def part(wrapped, convert, show):
        value = ok(wrapped, convert)
        if value is not None:
            return show(value)
        return view.missing("error" if status(wrapped) == "ok" else status(wrapped))

    kind = get(module, "type")
    name = ok(get(module, "partNumber"), text_of)
    other = ok(kind, text_of) == "other"
    values = [part(get(module, "capacityBytes"), count, lambda n: collector.readable_bytes(n, True)),
              part(kind, text_of, lambda k: view.t("in.otherType") if k == "other" else k.upper())]
    view.row(view.t("in.module", number=number), view.t("in.listSeparator").join(values), "",
             view.t("in.partNumber", value=name) if other and name else "")


def storage(view, wrapped):
    t = view.t
    view.heading("in.health")
    drives = ok(wrapped, list)
    if drives is None:
        view.field(t("in.drives"), wrapped, list)
        return
    view.row(t("in.drives"), t("in.drivesCount", number=len(drives)) if drives else t("in.drivesNone"))
    hidden = sum(get(d, "bus", "value") == "raid" for d in drives)
    if hidden:
        view.row(t("in.hidden"), t("in.drivesCount", number=hidden), "warning")
    unread = sum(all(status(get(d, key)) == "notCollected" for key in ("model", "capacityBytes", "health"))
                 and get(d, "bus", "value") != "raid" for d in drives)
    if unread:
        view.row(t("in.unread"), t("in.drivesCount", number=unread), "warning")
    for position, drive in enumerate(drives):
        index = get(drive, "index")
        view.heading("in.drive", number=(index if type(index) is int else position) + 1)
        view.field(t("in.model"), get(drive, "model"), text_of)
        view.bytes(t("in.capacity"), get(drive, "capacityBytes"))
        health(view, get(drive, "health"))


def health(view, wrapped):
    t = view.t
    values = ok(wrapped, dict)
    if values is None:
        view.field(t("in.smart"), wrapped, dict)
        return
    hours = lambda n: t("in.hours", value=f"{n:,}")
    times = lambda n: t("in.times", value=f"{n:,}")
    positive = lambda n: n > 0
    percent = lambda n: f"{n}%"
    spare, threshold = (ok(values.get(k), count) for k in ("availableSparePercent", "availableSpareThresholdPercent"))
    low = spare is not None and threshold is not None and spare < threshold
    # convert, show, what the device reports as a warning, its color
    readings = {
        "powerOnHours": (count, hours),
        "powerCycles": (count, times),
        "temperatureC": (decimal, lambda n: f"{n:g} ℃"),
        "dataWrittenBytes": (count, collector.readable_bytes),
        "dataReadBytes": (count, collector.readable_bytes),
        "criticalWarning": (count, lambda n: t("in.warningCode", code=n) if n else t("in.noWarning"),
                            positive, "danger"),
        "percentageUsed": (count, percent, lambda n: n >= 100),
        "availableSparePercent": (count, percent, lambda n: low),
        "availableSpareThresholdPercent": (count, percent),
        "mediaErrors": (count, lambda n: f"{n:,}", positive),
        "unsafeShutdowns": (count, times),
        "smartPassed": (flag, lambda passed: t("in.noWarning" if passed else "in.smartFailed"),
                        lambda passed: not passed, "danger"),
        "reallocatedSectors": (count, lambda n: f"{n:,}", positive),
        "pendingSectors": (count, lambda n: f"{n:,}", positive),
        "offlineUncorrectable": (count, lambda n: f"{n:,}", positive),
        "crcErrors": (count, lambda n: f"{n:,}"),
    }
    before = len(view.widgets)
    for key, (_, _, kind) in collector.HEALTH_LABELS.items():
        # A reading this kind of drive does not have is not listed as missing.
        if status(values.get(key)) == "ok" or kind in (None, values.get("kind")):
            view.field(t("in." + key), values.get(key), *readings[key])
    if any(row.tone in ("warning", "danger") for row in view.widgets[before:]):
        view.widgets.append(Label(t("in.reported"), 14, "warning"))


def battery(view, wrapped):
    t = view.t
    view.heading("in.battery")
    values = ok(wrapped, dict)
    if values is None:
        view.field(t("in.batteryPresent"), wrapped, dict)
        return
    present = ok(values.get("present"), flag)
    if present is False:
        view.row(t("in.batteryPresent"), t("in.batteryNone"))
    elif present is None:
        view.field(t("in.batteryPresent"), values.get("present"), flag)
    else:
        design, full = ok(values.get("designMwh"), count), ok(values.get("fullMwh"), count)
        if design and design < 10000:  # Some PCs report a tenth of it. The ratio still holds.
            view.row(t("in.ratio"), f"{full * 100 / design:.0f}%" if full is not None else view.missing("error"),
                     "warning", t("in.oddBattery"))
        else:
            for key, name in (("designMwh", "in.design"), ("fullMwh", "in.full")):
                view.field(t(name), values.get(key), count, lambda mwh: f"{mwh / 1000:.1f} Wh")
        view.field(t("in.cycles"), values.get("cycleCount"), count, lambda n: t("in.times", value=f"{n:,}"))


def summary(document, t):
    """Same filtered measurement as the details, with just the drive count and capacities."""
    model = " ".join(filter(None, (ok(get(document, "system", k), text_of) for k in ("manufacturer", "product"))))
    cpu = ok(get(document, "cpu", "name"), text_of)
    memory = ok(get(document, "memory", "totalBytes"), count)
    drives = ok(get(document, "storage"), list)
    disk = "—"
    if drives is not None:
        sizes = [ok(get(d, "capacityBytes"), count) for d in drives]
        disk = t("in.drivesCount", number=len(drives))
        if sizes:
            disk += "   " + " + ".join(collector.readable_bytes(n) if n else "?" for n in sizes)
    return model or "—", cpu or "—", collector.readable_bytes(memory, True) if memory else "—", disk
