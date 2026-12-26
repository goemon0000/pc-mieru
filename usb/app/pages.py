"""The start page, the page of one check, and the unattended run of all checks."""
import contents
from session import STATUSES
from ui import Button, Job, Label, Page, Progress, Row

TONE = {"passed": "good", "attention": "warning", "failed": "danger"}

GROUPS = ("check", "hand", "output", "more")

TEXT = {
    "group.check": ("検査", "Checks"),
    "group.hand": ("手と目で確かめる", "Checks by hand and eye"),
    "group.output": ("出品と相談に使う", "For a sale or for advice"),
    "group.more": ("そのほか", "More"),
    "home.title": ("PCミエル USB", "PCMieru USB"),
    "home.about": ("内蔵ドライブには書き込みません。読み取りと検査だけを行います。",
                   "Nothing is written to the drives in this PC. This only reads and checks."),
    "home.all": ("まとめて検査する", "Run all checks"),
    "home.allAbout": ("計測と、時間のかからない検査を続けて行い、USB メモリに保存します。",
                      "Measures the PC, runs the shorter checks and saves the results to the USB drive."),
    "home.measure": ("この PC の中身", "What is in this PC"),
    "home.save": ("USB に保存", "Save to USB"),
    "home.unsaved": ("USB に保存していない結果があります。", "Some results are not saved to the USB drive yet."),
    "home.saved": ("USB メモリの PCMieru フォルダーの results に保存しました。",
                   "Saved to the results folder in the PCMieru folder of the USB drive."),
    "home.saveFailed": ("USB メモリに保存できませんでした。", "Could not save to the USB drive."),
    "home.noUsb": ("起動した USB メモリが見つからないため、保存できません。",
                   "Cannot save because the USB drive this PC started from was not found."),
    "home.usbGone": ("USB メモリが見つかりません。抜けている場合は、差し直しても続けて保存できないことがあります。"
                     "電源を切る前に、画面を写真に撮っておいてください。",
                     "The USB drive was not found. If it was pulled out, saving may not work again even after "
                     "you put it back. Before you power off, take photos of the screens."),
    "home.power": ("電源を切る", "Power off"),
    "home.powerAsk": ("電源を切りますか？", "Power off?"),
    "home.turn": ("画面を回す", "Turn the screen"),
    "home.language": ("English", "日本語"),
    "home.none": ("まだ", "Not yet"),
    "status.passed": ("異常を検出せず", "No fault found"),
    "status.seen": ("問題なし（目視）", "No problem seen"),
    "status.attention": ("注意", "Attention"),
    "status.failed": ("異常を検出", "Fault found"),
    "status.unsupported": ("調べられない", "Cannot be checked"),
    "status.cancelled": ("中止", "Stopped"),
    "status.error": ("検査できず", "Check did not run"),
    "status.running": ("検査中", "Checking"),
    "measure.running": ("計測しています", "Measuring"),
    "measure.failed": ("計測できませんでした。", "The measurement did not work."),
    **contents.TEXT,
}


def status_key(record, module=None):
    """What a person looked at is "seen", not "no fault found" by a measurement.

    A module may have WORDS {status: key} where "no fault found" would say more than was checked."""
    if record["status"] == "passed" and record.get("by") == "person":
        return "status.seen"
    return getattr(module, "WORDS", {}).get(record["status"], "status." + record["status"])


def status_tone(record, module):
    """The color of that text. A pass with a word of its own leaves something open, so it is not green."""
    status = record["status"]
    return "" if status == "passed" and status in getattr(module, "WORDS", {}) else TONE.get(status, "")


def usb_gone(session):
    """Whether the USB drive this PC started from is no longer there, by its device number at the start."""
    return session.identity is not None and not session.path("/sys/dev/block/" + session.identity[0]).exists()


def save_failure(session):
    """The words and the tone for a save that did not work."""
    return ("home.usbGone" if usb_gone(session) else "home.saveFailed"), "danger"


class MessagePage(Page):
    def __init__(self, app, title, text, buttons=None):
        super().__init__(app)
        self.name, self.text, self.extra = title, text, buttons or []

    def title(self):
        return self.name

    def body(self):
        return [Label(self.text)]

    def buttons(self):
        return super().buttons() + self.extra


class JobPage(Page):
    """Shows a running job. Stop asks the job to end; the page closes when it has ended."""
    refresh = 0.5

    def __init__(self, app, title, run, done):
        super().__init__(app)
        self.name, self.finish = title, done
        self.stopping = False
        self.job = Job(app, run, self.ended)

    def ended(self, result, problem):
        self.app.close(self)
        self.finish(result, problem)

    def back(self):
        self.stopping = True
        self.job.cancel()
        return False

    def title(self):
        return self.name

    def body(self):
        return [Label(self.job.message or self.t("status.running")), Progress(self.job.fraction)]

    def buttons(self):
        return [Button(self.t("ui.cancel"), self.app.back, "cancel", enabled=not self.stopping)]


class CheckPage(Page):
    """About a check, its last result, and the button that starts it."""

    def __init__(self, app, session, module):
        super().__init__(app)
        self.session, self.module = session, module

    def title(self):
        return self.t(self.module.KEY + ".title")

    def body(self):
        widgets = [Label(self.t(self.module.KEY + ".about"), tone="dim")]
        record = self.session.records.get(self.module.KEY)
        if record:
            widgets.append(Label(self.t(status_key(record, self.module)), 20, status_tone(record, self.module)))
            if record["status"] != "error":  # A check that broke left no values.
                widgets += [Row(name, value, tone) for name, value, tone in self.module.lines(record, self.t)]
        return widgets

    def buttons(self):
        return super().buttons() + [Button(self.t("ui.start"), self.start, "start", primary=True)]

    def start(self):
        self.app.open(JobPage(self.app, self.title(),
                              lambda progress, cancelled: self.module.run(self.session, self.t, progress, cancelled),
                              lambda record, problem: self.session.record(self.module, record or {"status": "error"})))


class MeasurePage(Page):
    def title(self):
        return self.t("home.measure")

    def __init__(self, app, session):
        super().__init__(app)
        self.session = session

    def body(self):
        return contents.widgets(self.session.condition, self.t)

    def raw(self, event):
        # Nothing here takes the focus, so the arrows are free to move through a long list.
        if event[0] != "key" or event[1] not in ("up", "down"):
            return False
        if event[3]:
            self.app.scroll += self.app.px(80) * (1 if event[1] == "down" else -1)
        return True


class HomePage(Page):
    def __init__(self, app, session, modules):
        super().__init__(app)
        self.session, self.modules, self.note = session, modules, ("", "")
        app.picture_failure = self.picture_failure

    def picture_failure(self):
        # Longer in the header than a usual notice: there is something to do before the power goes off.
        return ("home.usbGone", "danger", 30) if usb_gone(self.session) else ("ui.pictureFailed", "danger")

    def title(self):
        return self.t("home.title")

    def back(self):
        return False

    def status(self, module):
        record = self.session.records.get(module.KEY)
        if not record:
            return self.t("home.none"), "dim"
        return self.t(status_key(record, module)), status_tone(record, module)

    def body(self):
        widgets = [Label(self.t("home.about"), 14, "dim")]
        if self.note[0]:
            widgets.append(Label(*[self.t(self.note[0]), 16, self.note[1]]))
        elif not self.session.saved:
            widgets.append(Label(self.t("home.unsaved"), 16, "warning"))
        widgets.append(Row(self.t("home.all"), "", "", self.t("home.allAbout"), "all", self.run_all))
        widgets.append(Row(self.t("home.measure"), "", "", "", "measure", self.measure))
        for group in GROUPS:
            found = [m for m in self.modules if getattr(m, "GROUP", "check") == group]
            if found:
                widgets.append(Label(self.t("group." + group), 14, "dim", 2))
            for module in found:
                # A page without a result of its own, like the text for a sale, shows no "Not yet".
                name, tone = self.status(module) if hasattr(module, "lines") else ("", "")
                widgets.append(Row(self.t(module.KEY + ".title"), name, tone, "", module.KEY, lambda m=module: self.open(m)))
        return widgets

    def buttons(self):
        return [Button(self.t("home.language"), self.language, "language"),
                Button(self.t("home.turn"), self.app.turn, "turn"),
                Button(self.t("home.power"), self.power, "power"),
                Button(self.t("home.save"), self.save, "save",
                       enabled=self.session.identity is not None and not self.session.saved)]

    def language(self):
        self.app.words.language = self.session.language = "en" if self.app.words.language == "ja" else "ja"

    def power(self):
        text = self.t("home.powerAsk") if self.session.saved else self.t("home.unsaved") + "\n" + self.t("home.powerAsk")
        self.app.open(MessagePage(self.app, self.t("home.power"), text,
                                  [Button(self.t("home.power"), self.app.power_off, "yes", primary=True)]))

    def open(self, module):
        page = getattr(module, "page", None)
        self.note = ("", "")
        self.app.open(page(self.app, self.session) if page else CheckPage(self.app, self.session, module))

    def measure(self):
        if self.session.condition:
            self.app.open(MeasurePage(self.app, self.session))
            return
        self.app.open(JobPage(self.app, self.t("measure.running"),
                              lambda progress, cancelled: self.session.measure(lambda text: progress(self.t("measure.running"))),
                              self.measured))

    def measured(self, result, problem):
        if problem:
            self.note = ("measure.failed", "danger")
        else:
            self.app.open(MeasurePage(self.app, self.session))

    def run_all(self, after=None):
        modules = [m for m in self.modules if getattr(m, "AUTO", False)]

        def ended(result, problem):
            if problem:
                self.note = save_failure(self.session) if self.session.condition else ("measure.failed", "danger")
            else:
                self.note = ("home.saved", "good") if self.session.identity is not None else ("home.noUsb", "warning")
            if after:
                after()

        self.app.open(JobPage(self.app, self.t("home.all"),
                              lambda progress, cancelled: self.session.run_all(modules, self.t, progress, cancelled), ended))

    def save(self):
        def ended(result, problem):
            self.note = save_failure(self.session) if problem else ("home.saved", "good")
        self.app.open(JobPage(self.app, self.t("home.save"), lambda progress, cancelled: self.session.save(), ended))


assert set("status." + s for s in STATUSES) <= set(TEXT)
