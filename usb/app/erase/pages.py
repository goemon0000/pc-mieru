"""The pages of the erase mode: the drives, the confirmation, the progress, and the record."""
import secrets

from pages import HomePage, JobPage, MessagePage, save_failure
from ui import RED, Button, Check, Job, Label, Page, Progress, Row
from . import TEXT as ERASE_TEXT, Stop, last4, lines, real_io
from .desk import Desk

DIGITS = "0123456789"
TONE = {"completed": "good", "failed": "danger"}
# Notes and reasons that ask the person to do something. They come first on the page of the record.
URGENT = ("passwordLeft", "readOnlyNotRestored")
PERMIT_SECONDS = 2 * 60 * 60  # that a permission for the other side lasts

TEXT = {
    "erase.page.title": ("内蔵ドライブの消去", "Erase drives"),
    "erase.page.about": ("選んだドライブの中身をすべて消します。消したデータは元に戻せません。",
                         "Erases everything on the drive you choose. Erased data cannot be brought back."),
    "erase.page.choose": ("消すドライブを選びます。選んだ後に、もう一度確かめる画面が出ます。",
                          "Choose the drive to erase. You will be asked to confirm on the next page."),
    "erase.page.scanning": ("ドライブを調べています", "Looking for drives"),
    "erase.page.scanFailed": ("ドライブを調べられませんでした。", "Could not look for drives."),
    "erase.page.none": ("ドライブが見つかりません。", "No drives were found."),
    "erase.page.hiding": ("この一覧に出ないドライブがあるかもしれません。PC の設定（BIOS）で RAID や Intel RST が"
                          "有効だと、見えないことがあります。",
                          "Some drives may be missing from this list. RAID or Intel RST in the PC's setup (BIOS) "
                          "can hide them."),
    "erase.page.noBoot": ("どれがこの USB メモリなのか分からないため、消去は始められません。"
                          "電源を切り、USB メモリを差し直して起動し直してください。",
                          "Erasing cannot start because it is unclear which drive is this USB drive. "
                          "Power off, plug the USB drive in again and start again."),
    "erase.page.noSave": ("起動した USB メモリに書き込めないため、消去記録は保存できません。",
                          "The erasure record cannot be saved because the USB drive cannot be written to."),
    "erase.page.again": ("調べ直す", "Look again"),
    "erase.page.can": ("消せます", "Can be erased"),
    "erase.page.cannot": ("消せません", "Cannot be erased"),
    "erase.page.unreached": ("直接届かないドライブ", "A drive that cannot be reached"),
    "erase.page.noModel": ("型番が分からないドライブ", "A drive of unknown model"),
    "erase.page.last4": ("シリアルの末尾 {last}", "Serial ends with {last}"),
    "erase.page.records": ("この起動での消去の記録", "Erase records since this start"),
    "erase.page.unsaved": ("USB に保存していない消去記録があります。", "Some erasure records are not saved to the USB drive."),
    "erase.page.confirm": ("消去の確認", "Confirm erasing"),
    "erase.page.all": ("このドライブの中身がすべて消えます。元には戻せません。",
                       "Everything on this drive will be erased. This cannot be undone."),
    "erase.page.model": ("型番", "Model"),
    "erase.page.size": ("容量", "Size"),
    "erase.page.serial": ("シリアル番号", "Serial number"),
    "erase.page.connection": ("つなぎ方", "Connection"),
    "erase.page.unknown": ("不明", "Unknown"),
    "erase.page.method": ("消し方", "Method"),
    "erase.page.others": ("失敗した時は、次の順に試します: {names}", "If it fails, these are tried in order: {names}"),
    "erase.page.type": ("このドライブの容量の数字 {number} を、キーボードの数字キーで入力すると「消去する」を選べます。",
                        "Type the size of this drive, {number}, with the number keys to enable \"Erase\"."),
    "erase.page.keyboard": ("内蔵キーボードの数字が使えない時は、USB のキーボードをつないでください。",
                            "If the number keys of this PC do not work, connect a USB keyboard."),
    "erase.page.typed": ("入力した数字", "Typed number"),
    "erase.page.erase": ("消去する", "Erase"),
    "erase.page.busy": ("消去しています", "Erasing"),
    "erase.page.wait": ("終わるまで電源を切らず、電源ケーブルと USB メモリも抜かないでください。",
                        "Until it ends, do not turn the power off, and do not unplug the power cable or the USB drive."),
    "erase.page.stopAsk": ("消去を中止しますか？ 途中で止めたドライブは、消えていないものとして扱ってください。",
                           "Stop erasing? Treat a drive that was stopped half way as not erased."),
    "erase.page.stop": ("中止する", "Stop erasing"),
    "erase.page.goOn": ("消去を続ける", "Keep erasing"),
    "erase.page.minutes": ("始めてから {minutes} 分", "{minutes} min since the start"),
    "erase.page.broken": ("途中でエラーになりました。このドライブは消えていないものとして扱ってください。",
                          "An error stopped it. Treat this drive as not erased."),
    "erase.page.record": ("PCミエル 消去記録", "PCMieru erasure record"),
    "erase.page.at": ("日時（UTC）: {at}（PC の時計。合っているかは確かめていません）",
                      "Time (UTC): {at} (clock of the PC, not checked)"),
    "erase.page.canRelease": ("選ぶと、パスワードを外す画面が開きます", "Choose it to open the page that removes the password"),
    "erase.page.triedRelease": ("この起動では、パスワードを外せませんでした",
                                "The password could not be removed since this start"),
    "erase.page.release": ("パスワードを外す", "Remove password"),
    "erase.page.releaseAbout": ("このドライブにはパスワードがかかっています。この USB の消去が途中で止まって残った"
                                "パスワードなら、ここで外せます。ほかの人が付けたパスワードは外せません。"
                                "外しても中身は消えません。",
                                "This drive has a password. If it was left when an erasure by this USB drive was "
                                "interrupted, it can be removed here. A password that someone else set cannot be "
                                "removed. Removing it erases nothing."),
    "erase.page.releasing": ("パスワードを外しています", "Removing the password"),
    "erase.page.releaseWait": ("終わるまで電源を切らないでください。", "Do not turn the power off until it ends."),
    "erase.page.released": ("パスワードを外しました。前の消去は終わっていないかもしれないので、もう一度消してください。",
                            "The password was removed. The earlier erasure may not have finished, so erase the drive "
                            "again."),
    "erase.page.stillSet": ("パスワードを外せませんでした。この USB が付けたパスワードではないかもしれません。"
                            "この起動では、このドライブでもう一度は試せません。",
                            "The password could not be removed. This USB drive may not have set it. It cannot be "
                            "tried again on this drive since this start."),
    "erase.page.releaseUnknown": ("パスワードを外せたか確かめられません。", "Could not confirm whether the password was removed."),
    "erase.page.releaseNot": ("ドライブを確かめ直すと、選んだ時と違っていました。何もしていません。",
                              "The drive was not as it was when it was chosen. Nothing was done."),
    "erase.page.saved": ("この記録を USB メモリに保存しました。", "This record was saved to the USB drive."),
    "erase.page.notSaved": ("この記録はまだ USB メモリに保存していません。", "This record is not saved to the USB drive yet."),
    "erase.page.allow": ("母艦から始められるようにする", "Let the main PC start"),
    "erase.page.noLink": ("母艦とつなぐ部分を使えません。消去はこの PC の操作でできます。",
                          "The connection to the main PC cannot be used. You can still erase from this PC."),
    "erase.permit.title": ("母艦を待っています", "Waiting for the main PC"),
    "erase.permit.about": ("母艦の PCミエルで消去を始めると、このドライブがすぐに消えます。消したデータは元に戻せません。",
                           "When erasing is started in PCMieru on the main PC, this drive is erased at once. "
                           "Erased data cannot be brought back."),
    "erase.permit.left": ("あと {minutes} 分で取り消されます。", "Cancelled by itself in {minutes} min."),
    "erase.permit.cancel": ("取り消す", "Cancel"),
    "erase.permit.expired": ("2 時間たったため、取り消しました。消去は始めていません。",
                             "Cancelled after 2 hours. Nothing was erased."),
    "erase.permit.disconnected": ("母艦との接続が切れたため、取り消しました。消去は始めていません。",
                                  "Cancelled because the connection to the main PC ended. Nothing was erased."),
}
RELEASED = {"disabled": ("erase.page.released", "good"), "enabled": ("erase.page.stillSet", "danger"),
            "unknown": ("erase.page.releaseUnknown", "warning")}
CONNECTIONS = {"pcie": "NVMe（PCIe）", "sata": "SATA", "mmc": "eMMC", "usb": "USB", "raid": "RAID / RST"}


def gigabytes(facts):
    """The size as makers print it. The person types this number."""
    return max(1, round(facts["bytes"] / 1e9)) if facts.get("bytes") else None


def label(facts, t):
    if facts["name"] is None:
        return t("erase.page.unreached")
    size = gigabytes(facts)
    return (facts.get("model") or t("erase.page.noModel")) + (f"  {size} GB" if size else "")


def start(app, session, io=None):
    """The first page of the erase mode."""
    app.words.add(ERASE_TEXT)
    app.words.add(TEXT)
    try:  # Erasing must work when the parts of the connection do not.
        from modules import link
        app.words.add(link.TEXT)
    except Exception:
        link = None
    return DrivesPage(app, Desk(session, io or real_io(session), app.words), link)


def outlast(home, say):
    """The screen broke. An erasure goes on without it, and this returns when the program is done with it:
    True when a drive may still be erasing by itself.

    The text console has no Japanese letters."""
    if not home.erasing:
        return False
    if not home.erasing.finished:
        say("Still erasing. Do not turn the power off, and do not unplug the USB drive")
    home.erasing.thread.join()
    try:
        home.desk.save()
    except Exception:  # Said below.
        pass
    say("Erase records since this start (a drive that is not in this list was not erased):")
    for entry in home.desk.entries:
        say(f"{label({'name': '', **entry.record['drive']}, lambda key: TEXT[key][1])}: "
            f"{ERASE_TEXT['erase.verdict.' + entry.record['verdict']][1]}"
            f" ({'record saved' if entry.saved else 'record NOT saved'})")
        for key in URGENT:
            if key in entry.record["notes"]:
                say(ERASE_TEXT["erase.note." + key][1])
    if home.desk.running:
        say(ERASE_TEXT["erase.reason.stillRunning"][1])
    return home.desk.running


class DrivesPage(HomePage):
    erase_mode = True
    wide = grid = False
    places = Page.places

    def __init__(self, app, desk, link=None):
        super().__init__(app, desk.session, [])
        app.header = RED
        self.desk, self.job, self.erasing = desk, None, None
        self.target = None  # the drive of the erasure that self.erasing does
        self.link = link  # the module of the connection screen, or None
        if desk.ready:
            self.look()

    def saved(self):
        return self.session.saved and bool(self.desk.entries)

    @property
    def refresh(self):
        return 0.5 if self.job and not self.job.finished else None

    def title(self):
        return self.t("erase.page.title")

    def look(self):
        if self.refresh:  # The button on the screen can be older than the last key.
            return
        self.note = ("", "")
        self.job = Job(self.app, lambda progress, cancelled: self.desk.scan(), self.looked)

    def looked(self, result, problem):
        if problem:
            self.note = ("erase.page.scanFailed", "danger")

    def body(self):
        widgets = [Label(self.t("erase.page.about"), 16, "danger")]
        if not self.desk.ready:
            return widgets + [Label(self.t("erase.page.noBoot"), 16, "warning")]
        if self.desk.running:
            widgets.append(Label(self.t("erase.reason.stillRunning"), 16, "danger"))
        if self.session.identity is None:
            widgets.append(Label(self.t("erase.page.noSave"), 16, "warning"))
        if self.note[0]:
            widgets.append(Label(self.t(self.note[0]), 16, self.note[1]))
        elif not self.session.saved:
            widgets.append(Label(self.t("erase.page.unsaved"), 16, "warning"))
        if self.refresh:
            widgets += [Label(self.t("erase.page.scanning")), Progress(None)]
        elif self.note[0] != "erase.page.scanFailed":
            if not self.desk.running:
                widgets.append(Label(self.t("erase.page.choose" if self.desk.drives else "erase.page.none"), 14, "dim"))
            widgets += [self.row(at, drive) for at, drive in enumerate(self.desk.drives)]
            widgets.append(Label(self.t("erase.page.hiding"), 13, "dim"))
        if self.desk.entries:
            widgets.append(Label(self.t("erase.page.records"), 14, "dim", 2))
        for at, entry in enumerate(self.desk.entries):
            widgets.append(Row(label({"name": "", **entry.record["drive"]}, self.t),
                               self.t("erase.verdict." + entry.record["verdict"]),
                               TONE.get(entry.record["verdict"], "warning"), self.ending(entry.record["drive"]["serialLast4"]),
                               f"record{at}", lambda e=entry: self.app.open(RecordPage(self, e))))
        if self.link:  # Last, so that Enter does not open it by itself.
            widgets.append(Row(self.t("link.title"), "", "", "", "link", None if self.refresh else self.connect))
        return widgets

    def connect(self):
        if self.refresh:  # The name of this PC is read by the first look.
            return
        try:
            if not hasattr(self.app, "link"):
                from link.erasing import EraseOperations
                from link.service import Link
                self.app.link = Link(self.app, self.session, operations=EraseOperations, machine=self.desk.machine)
            page = self.link.LinkPage(self.app, self.app.link, "link.aboutErase")
        except Exception:
            self.note = ("erase.page.noLink", "warning")
            return
        self.app.open(page)

    def connection(self):
        """The number of the connection to the other side that is open now, or None."""
        try:
            return self.app.link.connection
        except Exception:
            return None

    def ending(self, last):
        return self.t("erase.page.last4", last=last) if last else ""

    def row(self, at, drive):
        facts, refusals = drive["facts"], drive["plan"]["refusals"]
        detail = [self.ending(last4(facts.get("serial")))] + [self.t("erase.refuse." + key) for key in refusals]
        closed = refusals or self.desk.running
        state, tone = ("erase.page.cannot", "warning") if closed else ("erase.page.can", "")
        action = None if closed else lambda: self.app.open(ConfirmPage(self, drive))
        if drive["plan"]["release"] and not self.desk.running:
            if not self.desk.releasable(drive):
                detail.append(self.t("erase.page.triedRelease"))
            elif closed:  # Locked: it cannot be erased before the password is gone.
                detail.append(self.t("erase.page.canRelease"))
                action = lambda: self.app.open(ReleasePage(self, drive))
        return Row(label(facts, self.t), self.t(state), tone, "\n".join(filter(None, detail)), f"drive{at}", action)

    def buttons(self):
        idle = not self.refresh
        return [Button(self.t("home.language"), self.language, "language"),
                Button(self.t("home.power"), self.power, "power"),
                Button(self.t("erase.page.again"), self.look, "again",
                       enabled=idle and self.desk.ready and not self.desk.running),
                Button(self.t("home.save"), self.save, "save",
                       enabled=idle and self.session.identity is not None and not self.session.saved)]

    def power(self):
        """While a drive may still be erasing, the button that turns the PC off is not the one Enter presses."""
        text = [self.t("erase.reason.stillRunning")] if self.desk.running else []
        text += [] if self.session.saved else [self.t("erase.page.unsaved")]
        self.app.open(MessagePage(self.app, self.t("home.power"), "\n".join(text + [self.t("home.powerAsk")]),
                                  [Button(self.t("home.power"), self.app.power_off, "yes", primary=not text)]))

    def save(self):
        def ended(result, problem):
            self.note = save_failure(self.session) if problem else ("home.saved", "good")
        self.app.open(JobPage(self.app, self.t("home.save"), lambda progress, cancelled: self.desk.save(), ended))

    def release(self, drive):
        def ended(result, problem):
            # Anything but a refusal may have reached the drive.
            key, tone = (("erase.page.releaseNot", "warning") if isinstance(problem, Stop)
                         else RELEASED["unknown" if problem else result])
            self.app.open(ReleasedPage(self.app, drive, key, tone))
            self.look()
        self.note = ("", "")
        self.app.open(ReleasingPage(self.app, drive, lambda progress, cancelled: self.desk.release(drive), ended))

    def erase(self, drive, agreed):
        def ended(entry, problem):
            if problem:
                self.app.open(MessagePage(self.app, self.title(), self.t("erase.page.broken")))
            else:
                self.app.open(RecordPage(self, entry))
            # Asking a drive that is still busy could disturb it.
            if not self.desk.running:
                self.look()
        self.note = ("", "")
        page = ErasePage(self.app, drive, lambda progress, cancelled: self.desk.erase(
            drive, agreed, lambda key, part=None: progress(self.t(key), part), cancelled), ended)
        self.erasing, self.target = page.job, drive
        self.app.open(page)


class ConfirmPage(Page):
    """Shows which drive it is. The person types its size, so that Enter alone never erases anything."""
    private = True

    def __init__(self, home, drive):
        super().__init__(home.app)
        self.home, self.drive = home, drive
        self.typed, self.agreed = "", set()

    def title(self):
        return self.t("erase.page.confirm")

    @property
    def number(self):
        return str(gigabytes(self.drive["facts"]))

    def body(self):
        facts, plan, unknown = self.drive["facts"], self.drive["plan"], self.t("erase.page.unknown")
        methods = [self.t("erase.method." + one["id"]) for one in plan["methods"]]
        widgets = [Label(self.t("erase.page.all"), 20, "danger"),
                   Row(self.t("erase.page.model"), facts.get("model") or unknown),
                   Row(self.t("erase.page.size"), f"{self.number} GB"),
                   Row(self.t("erase.page.serial"), facts.get("serial") or unknown),
                   Row(self.t("erase.page.connection"), CONNECTIONS.get(facts.get("connection"), unknown)),
                   Row(self.t("erase.page.method"), methods[0], "",
                       self.t("erase.page.others", names=" → ".join(methods[1:])) if methods[1:] else "")]
        widgets += [Label(self.t("erase.note." + key), 14, "warning") for key in plan["notes"]]
        if self.home.session.identity is None:
            widgets.append(Label(self.t("erase.page.noSave"), 14, "warning"))
        widgets += [Check(self.t("erase.confirm." + key), key in self.agreed, "agree." + key,
                          lambda k=key: self.agreed.symmetric_difference_update({k})) for key in plan.get("confirm", ())]
        widgets += [Label(self.t("erase.page.type", number=self.number), 16),
                    Row(self.t("erase.page.typed"), self.typed or "＿", "accent"),
                    Label(self.t("erase.page.keyboard"), 13, "dim")]
        return widgets

    @property
    def ready(self):
        return self.typed == self.number and set(self.drive["plan"].get("confirm", ())) <= self.agreed

    def buttons(self):
        release = []
        if self.home.desk.releasable(self.drive):
            release = [Button(self.t("erase.page.release"),
                              lambda: self.app.open(ReleasePage(self.home, self.drive)), "release")]
        allow = []
        if self.home.connection() is not None:
            allow = [Button(self.t("erase.page.allow"), self.allow, "allow", enabled=self.ready)]
        return super().buttons() + release + allow + [
            Button(self.t("erase.page.erase"), self.erase, "erase", danger=True, enabled=self.ready)]

    def raw(self, event):
        if event[0] != "key" or event[1] not in (*DIGITS, "backspace"):
            return False
        if event[3] == 1:  # A key that hangs repeats, and must not type by itself.
            self.typed = self.typed[:-1] if event[1] == "backspace" else (self.typed + event[1])[:8]
        return True

    def erase(self):
        # The button on the screen can be older than the last key.
        if self.app.page is not self or not self.ready:
            return
        self.app.back()
        self.home.erase(self.drive, tuple(sorted(self.agreed)))

    def allow(self):
        connection = self.home.connection()
        if self.app.page is not self or not self.ready or connection is None:
            return
        self.app.back()  # Cancelling goes to the drives: what was confirmed here is used up.
        self.app.open(PermitPage(self.home, self.drive, tuple(sorted(self.agreed)), connection))


class PermitPage(Page):
    """Waits for the other side to start this one erasure. It is the permission itself: there is one only while
    this page is on top, and nothing else remembers it."""
    private = True
    refresh = 0.5

    def __init__(self, home, drive, agreed, connection):
        super().__init__(home.app)
        self.home, self.drive, self.agreed, self.connection = home, drive, agreed, connection
        self.id, self.expires = secrets.token_hex(16), home.app.clock() + PERMIT_SECONDS

    def lapsed(self):
        """Why the permission is over, or None."""
        if self.app.clock() >= self.expires:
            return "erase.permit.expired"
        if self.home.connection() != self.connection:
            return "erase.permit.disconnected"
        return None

    def allows(self, connection):
        """Whether a request that came over this connection may use the permission now."""
        return self.app.page is self and connection == self.connection and self.lapsed() is None

    def matches(self, ident):
        return isinstance(ident, str) and secrets.compare_digest(ident.encode("utf-8", "replace"), self.id.encode())

    def expire(self):
        reason = self.lapsed()
        if reason is None or self.app.page is not self:
            return
        self.app.close(self)
        self.app.open(MessagePage(self.app, self.t("erase.permit.title"), self.t(reason)))

    def title(self):
        return self.t("erase.permit.title")

    def body(self):
        if self.lapsed():
            self.app.post(self.expire)  # Not while drawing.
        minutes = max(0, int((self.expires - self.app.clock() + 59) // 60))
        return which(self.drive, self.t) + [Label(self.t("erase.permit.about"), 16, "danger"),
                                            Label(self.t("erase.permit.left", minutes=minutes), 14, "dim")]

    def buttons(self):
        return [Button(self.t("erase.permit.cancel"), self.app.back, "back", primary=True)]


def which(drive, t):
    last = last4(drive["facts"].get("serial"))
    return [Label(label(drive["facts"], t), 20)] + (
        [Label(t("erase.page.last4", last=last), 14, "dim")] if last else [])


class ReleasePage(Page):
    """Says what removing the password can and cannot do. Enter goes back."""
    private = True

    def __init__(self, home, drive):
        super().__init__(home.app)
        self.home, self.drive = home, drive

    def title(self):
        return self.t("erase.page.release")

    def body(self):
        return which(self.drive, self.t) + [Label(self.t("erase.page.releaseAbout"), 16)]

    def buttons(self):
        return super().buttons() + [Button(self.t("erase.page.release"), self.release, "release")]

    def release(self):
        # A button of a page that is gone must not send a second try.
        if self.app.page is not self or not self.home.desk.releasable(self.drive):
            return
        self.app.close(self.app.pages[1][0])  # Back to the drives: what was confirmed before is stale.
        self.home.release(self.drive)


class ReleasingPage(JobPage):
    """Nothing can be done until the drive has answered."""

    def __init__(self, app, drive, run, done):
        self.drive = drive
        super().__init__(app, app.words("erase.page.releasing"), run, done)

    def body(self):
        return which(self.drive, self.t) + [Progress(None), Label(self.t("erase.page.releaseWait"), 16, "warning")]

    def buttons(self):
        return []


class ReleasedPage(Page):
    private = True

    def __init__(self, app, drive, key, tone):
        super().__init__(app)
        self.drive, self.key, self.tone = drive, key, tone

    def title(self):
        return self.t("erase.page.release")

    def body(self):
        return which(self.drive, self.t) + [Label(self.t(self.key), 16, self.tone)]


class ErasePage(JobPage):
    def __init__(self, app, drive, run, done):
        self.drive, self.began = drive, app.clock()
        super().__init__(app, app.words("erase.page.busy"), run, done)

    def body(self):
        minutes = int((self.app.clock() - self.began) // 60)
        return which(self.drive, self.t) + super().body() + [
            Label(self.t("erase.page.minutes", minutes=minutes), 14, "dim"),
            Label(self.t("erase.page.wait"), 16, "warning")]

    def back(self):
        if not self.stopping:
            self.app.open(StopPage(self))
        return False


class StopPage(Page):
    """Asks before hours of work are thrown away. A double click on "Erase" ends up here, so the button in the
    same corner is the one that goes on."""

    def __init__(self, erasing):
        super().__init__(erasing.app)
        self.erasing = erasing

    def title(self):
        return self.erasing.title()

    def body(self):
        return [Label(self.t("erase.page.stopAsk"), 16, "warning")]

    def buttons(self):
        return [Button(self.t("erase.page.stop"), self.stop, "stop", danger=True),
                Button(self.t("erase.page.goOn"), self.app.back, "back", primary=True)]

    def stop(self):
        self.app.close(self)
        self.erasing.stopping = True
        self.erasing.job.cancel()


class RecordPage(Page):
    def __init__(self, home, entry):
        super().__init__(home.app)
        self.home, self.entry = home, entry

    def title(self):
        return self.t("erase.record.title")

    def body(self):
        record = self.entry.record
        widgets = [Label(self.t("erase.note." + key), 16, "danger") for key in URGENT if key in record["notes"]]
        if self.entry.running:
            widgets.append(Label(self.t("erase.reason.stillRunning"), 16, "danger"))
        widgets += [Row(*row) for row in lines(record, self.t)]
        saved = ("erase.page.saved", "good") if self.entry.saved else ("erase.page.notSaved", "warning")
        if not self.entry.saved and self.home.session.identity is not None:
            problem, tone = save_failure(self.home.session)
            widgets.append(Label(self.t(problem), 16, tone))
        return widgets + [Label(self.t(saved[0]), 14, saved[1])]

    def buttons(self):
        session = self.home.session
        return super().buttons() + ([] if self.entry.saved or session.identity is None else [
            Button(self.t("home.save"), self.home.save, "save", primary=True)])
