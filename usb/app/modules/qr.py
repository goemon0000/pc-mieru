"""A short summary of the results as a QR code, so a phone can take it along as text."""
import re
import sys

import pages
from pages import JobPage
from ui import Button, Label, Page, Widget

KEY, KIND, AUTO, GROUP = "qr", None, False, "output"

# Bytes of UTF-8. Up to here the code has at most 117 modules with its margin: 3 pixels each on 640x480.
LIMIT = 850
DRIVES = 4
# A phone turns these into links.
LINK = re.compile(r"(?i)://|www\.")
ORDER = ("failed", "attention", "passed", "unsupported", "cancelled", "error")

TEXT = {
    "qr.title": ("スマホに結果を渡す（QR）", "Take the results to a phone (QR)"),
    "qr.about": ("結果の短いまとめを QR コードにします。スマホで読むと文として使えます。シリアル番号は入りません。",
                 "Makes a QR code of a short summary. A phone reads it as text. No serial numbers are in it."),
    "qr.needMeasure": ("先にこの PC を計測します。", "This PC has to be measured first."),
    "qr.measure": ("計測する", "Measure"),
    "qr.failed": ("計測できませんでした。", "The measurement did not work."),
    "qr.noCode": ("この起動では QR コードを作れません。", "A QR code cannot be made in this start."),
    "qr.below": ("読み取ると次の文になります（下へは PageDown）。", "The code reads as this text (PageDown to see more)."),
    "qr.head": ("PCミエル USB の計測 {date}（PC の時計）", "PCMieru USB, measured {date} (PC clock)"),
    "qr.model": ("機種", "Model"),
    "qr.cpu": ("CPU", "CPU"),
    "qr.cores": ("（{cores}コア{threads}スレッド）", " ({cores} cores, {threads} threads)"),
    "qr.memory": ("メモリ", "Memory"),
    "qr.drive": ("ドライブ{number}", "Drive {number}"),
    "qr.hours": ("使用{hours}時間（ドライブの報告値）", "{hours} hours on (drive's figure)"),
    "qr.noHours": ("使用時間は測れず", "hours not measured"),
    "qr.moreDrives": ("ほかのドライブ {count} 台", "{count} more drives"),
    "qr.noDrive": ("内蔵ドライブは見つからず", "no internal drive found"),
    "qr.drives": ("ドライブ", "Drives"),
    "qr.battery": ("電池", "Battery"),
    "qr.health": ("満充電の容量は新品時の{percent}%", "holds {percent}% of its design capacity"),
    "qr.cycles": ("・充放電{count}回", ", {count} cycles"),
    "qr.noBattery": ("なし", "none"),
    "qr.unread": ("測れず", "not measured"),
    "qr.checks": ("検査（ここに無い検査はしていません）", "Checks (others were not run)"),
    "qr.noChecks": ("検査はしていません", "No checks were run"),
    "qr.seen": ("問題なし（目視）", "No problem (by eye)"),
    "qr.partly": ("一部だけ確認（目視）", "Partly checked (by eye)"),
    "qr.byEye": ("（目視）", " (by eye)"),
    "qr.join": ("、", ", "),
    "qr.cut": ("（続きは USB に保存した結果にあります）", "(The rest is in the results saved to the USB drive)"),
}


def known(field):
    return field["value"] if field and field["status"] == "ok" else None


def words(field):
    text = known(field)
    return None if text is None or LINK.search(text) else text


def size(number):
    return f"{number / 10**12:.1f}TB" if number >= 10**12 else f"{round(number / 10**9)}GB"


def summary(session, t):
    """Only the fields named here go in, so nothing that identifies this PC can."""
    pc, unread = session.condition, t("qr.unread")
    lines = [t("qr.head", date=pc["measuredAtUtc"][:10])]

    def line(name, value):
        lines.append(f"{t(name) if name.startswith('qr.') else name}: {value or unread}")

    model = [words(pc["system"][key]) for key in ("manufacturer", "product")]
    line("qr.model", " ".join(part for part in model if part))
    cpu = words(pc["cpu"]["name"])
    cores, threads = known(pc["cpu"]["cores"]), known(pc["cpu"]["threads"])
    line("qr.cpu", (cpu or unread) + (t("qr.cores", cores=cores, threads=threads) if cores and threads else ""))
    memory = known(pc["memory"]["totalBytes"])
    line("qr.memory", memory and f"{memory / 1024**3:g}GB")
    drives = known(pc["storage"])
    if not drives:
        line("qr.drives", unread if drives is None else t("qr.noDrive"))
    for number, drive in enumerate((drives or [])[:DRIVES], 1):
        capacity, media = known(drive["capacityBytes"]), known(drive["mediaType"])
        hours = known((known(drive["health"]) or {}).get("powerOnHours"))
        kind = {"ssd": "SSD ", "hdd": "HDD ", "emmc": "eMMC "}.get(media, "")
        lines.append(f"{t('qr.drive', number=number)}: {kind}{size(capacity) if capacity else unread} "
                     + (t("qr.noHours") if hours is None else t("qr.hours", hours=hours)))
    if drives and len(drives) > DRIVES:
        lines.append(t("qr.moreDrives", count=len(drives) - DRIVES))
    battery = known(pc["battery"]) or {}
    present = known(battery.get("present"))
    design, full = known(battery.get("designMwh")), known(battery.get("fullMwh"))
    text = None
    if present is False:
        text = t("qr.noBattery")
    elif design and full:
        text = t("qr.health", percent=round(full * 100 / design))
        cycles = known(battery.get("cycleCount"))
        if cycles:
            text += t("qr.cycles", count=cycles)
    line("qr.battery", text)
    found = {}
    for key, record in session.records.items():
        status, person = record["status"], record.get("by") == "person"
        module = sys.modules.get("modules." + key)
        word = t(getattr(module, "WORDS", {}).get(status, "status." + status))
        if pages.partly(record, module):
            word = t("qr.partly")
        elif person:
            word = t("qr.seen") if status == "passed" else word + t("qr.byEye")
        found.setdefault((ORDER.index(status), word), []).append(t(key + ".title"))
    lines.append(t("qr.checks") if found else t("qr.noChecks"))
    for (_, word), titles in sorted(found.items()):
        line(word, t("qr.join").join(titles))
    if len("\n".join(lines).encode()) > LIMIT:
        while len("\n".join(lines + [t("qr.cut")]).encode()) > LIMIT:
            lines.pop()
        lines.append(t("qr.cut"))
    return "\n".join(lines)


def matrix(text):
    """The modules of the code with its margin, or None without the library."""
    try:
        import qrcode
    except ImportError:
        return None
    code = qrcode.QRCode(error_correction=qrcode.constants.ERROR_CORRECT_M, border=4)
    # One run of bytes: readers guess UTF-8 best when the text is not split into modes.
    code.add_data(text.encode("utf-8"), optimize=0)
    code.make(fit=True)
    return code.get_matrix()


class Code(Widget):
    """Black on white with whole pixels, as large as fits between the header and the buttons."""

    def __init__(self, modules):
        self.modules = modules

    def unit(self, ui, width):
        room = ui.screen.height - ui.px(56) - ui.px(64) - ui.px(16)
        return max(1, min(width, room) // len(self.modules))

    def height(self, ui, width):
        return self.unit(ui, width) * len(self.modules)

    def draw(self, ui, box, focused):
        unit = self.unit(ui, box[2] - box[0])
        side = unit * len(self.modules)
        left, top = (box[0] + box[2] - side) // 2, box[1]
        ui.pen.rectangle((left, top, left + side - 1, top + side - 1), (255, 255, 255))
        for y, row in enumerate(self.modules):
            for x, dark in enumerate(row):
                if dark:
                    ui.pen.rectangle((left + x * unit, top + y * unit, left + (x + 1) * unit - 1,
                                      top + (y + 1) * unit - 1), (0, 0, 0))


class QrPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.failed, self.made = session, False, (None, None)

    def title(self):
        return self.t("qr.title")

    def body(self):
        if not self.session.condition:
            widgets = [Label(self.t("qr.about")), Label(self.t("qr.needMeasure"))]
            return widgets + ([Label(self.t("qr.failed"), tone="danger")] if self.failed else [])
        text = summary(self.session, self.t)
        if text != self.made[0]:
            self.made = text, matrix(text)
        first = Code(self.made[1]) if self.made[1] else Label(self.t("qr.noCode"), tone="warning")
        return [first, Label(self.t("qr.below"), 13, "dim"), Label(text, 13)]

    def buttons(self):
        buttons = super().buttons()
        if not self.session.condition:
            buttons.append(Button(self.t("qr.measure"), self.measure, "measure", primary=True))
        return buttons

    def measure(self):
        def done(result, problem):
            self.failed = bool(problem)
        self.app.open(JobPage(self.app, self.title(), lambda progress, cancelled: self.session.measure(), done))


page = QrPage
