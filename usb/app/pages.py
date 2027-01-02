"""The start page, the page of one check, and the unattended run of all checks."""
from collections import Counter

import contents
from dashboard import FocusCard, Step, Tile, Totals, dashboard
from session import STATUSES
from ui import Button, Job, Label, Page, Progress, Row

TONE = {"passed": "good", "attention": "warning", "failed": "danger"}

GROUPS = ("check", "hand", "output", "more")

TEXT = {
    "group.check": ("自動の検査", "Automatic checks"),
    "home.fresh": ("まだ計測していません", "Not measured yet"),
    "home.count": ("自動の検査 {auto}・手と目 {hand}", "Automatic {auto}   By hand {hand}"),
    "home.saveNow": ("USB に保存する", "Save to USB"),
    "home.ready": ("USB あり", "USB ready"),
    "home.windows": ("読めた項目は満たす", "Met where read"),
    "home.guide": ("続けて確かめる", "Continue by hand"),
    "home.results": ("検査結果", "Check results"),
    "home.return": ("ホーム", "Home"),
    "home.details": ("この項目を開く", "Open check"),
    "home.usb": ("USB なし", "No USB"),
    "home.written": ("USB 保存済み", "USB saved"),
    "home.pending": ("USB 未保存", "USB unsaved"),
    "home.ac": ("AC 接続", "AC connected"),
    "home.unplugged": ("AC 未接続", "AC unplugged"),
    "home.battery": ("電池 {value}%", "Battery {value}%"),
    "run.elapsed": ("経過時間　{time}", "Elapsed   {time}"),
    "run.wait": ("待機中", "Waiting"),
    "run.saving": ("保存しています", "Saving"),
    "run.stopping": ("中止しています", "Stopping"),
    "results.missing": ("未確認　{count} 件", "Not yet checked   {count}"),
    "results.none": ("未確認", "Not checked"),
    "guide.absent": ("対象がないため省略", "Skipped, not present"),
    "guide.skipped": ("今回は省略", "Skipped"),
    "guide.end": ("手と目での確認はここまでです。", "End of the hand checks."),
    "guide.stop": ("ここで終わる", "Stop here"),
    "group.hand": ("手と目で確かめる", "Checks by hand and eye"),
    "group.output": ("出品と相談に使う", "For a sale or for advice"),
    "group.more": ("そのほか", "More"),
    "home.title": ("PCミエル USB", "PCMieru USB"),
    "home.about": ("この画面の検査は読み取りだけで、内蔵ドライブには書き込みません。"
                   "データを消去する画面は、起動メニューの Erase drives から開きます。",
                   "Nothing is written to the drives in this PC: the checks here only read. "
                   "The screen that erases data opens from Erase drives in the boot menu."),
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
    "home.absent": ("対象なし", "Not present"),
    "status.passed": ("異常を検出せず", "No fault found"),
    "status.seen": ("問題なし（目視）", "No problem seen"),
    "status.partly": ("一部だけ確認（目視）", "Partly checked by eye"),
    "status.attention": ("注意", "Attention"),
    "status.failed": ("異常を検出", "Fault found"),
    "status.unsupported": ("調べられない", "Cannot be checked"),
    "status.cancelled": ("中止", "Stopped"),
    "status.error": ("検査できず", "Check did not run"),
    "status.running": ("検査中", "Checking"),
    "check.next": ("次に確かめる所", "What to check next"),
    "measure.running": ("計測しています", "Measuring"),
    "measure.failed": ("計測できませんでした。", "The measurement did not work."),
    **contents.TEXT,
}


def partly(record, module):
    """A person found nothing wrong but left a part unchecked. A module that can tell has partly(record)."""
    found = getattr(module, "partly", None)
    return bool(found and record["status"] == "passed" and record.get("by") == "person" and found(record))


def status_key(record, module=None):
    """What a person looked at is "seen", not "no fault found" by a measurement.

    A module may have WORDS {status: key} where "no fault found" would say more than was checked."""
    if record["status"] == "passed" and record.get("by") == "person":
        return "status.partly" if partly(record, module) else "status.seen"
    return getattr(module, "WORDS", {}).get(record["status"], "status." + record["status"])


def status_tone(record, module):
    """The color of that text. A pass with a word of its own leaves something open, so it is not green."""
    status = record["status"]
    open_end = partly(record, module) or status == "passed" and status in getattr(module, "WORDS", {})
    return "" if open_end else TONE.get(status, "")


def compact(t, key):
    # Only the overview uses a short label. Details and saved outputs keep the qualification.
    return t("home.windows" if key == "windows.passed" else key)


def reason(module, record, t):
    if record and record["status"] in ("failed", "attention"):
        for name, value, tone in module.lines(record, t):
            if tone in ("warning", "danger"):
                return "  ".join(str(part) for part in (name, value) if part != "").replace("\n", " ")
    return ""


def next_steps(module, record, t):
    """What a person can look at next, where this check could not tell. Only screens show it, not the outputs."""
    found = getattr(module, "after", None)
    keys = found(record) if found and record else []
    return [Label(t("check.next"), 14, "accent")] + [Label(t(key), 16, gap=12) for key in keys] if keys else []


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
    refresh = min_interval = 0.5

    def __init__(self, app, title, run, done, home=None, module=None):
        super().__init__(app)
        self.name, self.finish = title, done
        self.home, self.module, self.started = home, module, app.clock()
        self.stopping = False
        self.job = Job(app, run, self.ended)

    def ended(self, result, problem):
        self.app.close(self)
        self.finish(result, problem)

    def back(self):
        self.stopping = self.app.dirty = True
        self.job.cancel()
        return False

    def title(self):
        return self.name

    def body(self):
        if getattr(self.app.pages[0][0], "erase_mode", False):
            return [Label(self.job.message or self.t("status.running")), Progress(self.job.fraction)]
        seconds = int(self.app.clock()-self.started)
        widgets = [Label(self.t("run.elapsed", time=f"{seconds//60:02}:{seconds%60:02}"), 18)]
        active = self.t("run.stopping" if self.stopping else "status.running"), "accent"
        if not self.home:
            key = self.module.KEY if self.module else "measure"
            if self.name == self.t("home.save"):
                active = self.t("run.saving"), "accent"
            return widgets + [FocusCard(key, self.name, self.job.message, active, self.job.fraction)]
        session = self.home.session
        if not session.condition:
            widgets.append(Step("measure", self.t("home.measure"), active, True, self.t("measure.running")))
        steps = session.steps.copy()
        for module in self.home.auto():
            name = self.t(module.KEY+".title")
            state = steps.get(module.KEY)
            if not state:
                widgets.append(Step(module.KEY, name, (self.t("run.wait"), "dim")))
            elif state[2]:
                widgets.append(Step(module.KEY, name, self.home.status(module, state[2])))
            else:
                widgets.append(Step(module.KEY, name, active, True, state[0], state[1]))
        if session.identity and session.condition and all(s[2] for s in steps.values()) and (
                self.stopping or len(steps) == len(self.home.auto())):
            widgets.append(Label(self.t("run.saving"), 16, "accent"))
        return widgets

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
            widgets.append(Tile(self.module.KEY, self.title(),
                                (self.t(status_key(record, self.module)), status_tone(record, self.module))))
            if record["status"] != "error":  # A check that broke left no values.
                widgets += [Row(name, value, tone) for name, value, tone in self.module.lines(record, self.t)]
            widgets += next_steps(self.module, record, self.t)
        return widgets

    def buttons(self):
        return super().buttons() + [Button(self.t("ui.start"), self.start, "start", primary=True)]

    def start(self):
        self.app.open(JobPage(self.app, self.title(),
                              lambda progress, cancelled: self.module.run(self.session, self.t, progress, cancelled),
                              lambda record, problem: self.session.record(self.module, record or {"status": "error"}), module=self.module))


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
    wide = grid = True

    def __init__(self, app, session, modules):
        super().__init__(app)
        self.session, self.modules, self.note = session, modules, ("", "")
        app.picture_failure, app.facts = self.picture_failure, self.facts
        self.power_state = ([], None)
        self.removed = False

    def display_state(self):
        return self.session.revision, self.note, self.session.saved, self.saved()

    def watch_power(self):
        # Firmware may take seconds to answer. Never hold up drawing or button presses.
        def update(power, removed):
            if (self.power_state, self.removed) != (power, removed):
                self.power_state, self.removed = power, removed
                self.app.dirty = True

        while self.app.pages:
            try:
                power, removed = self.session.power_supply(), usb_gone(self.session)
                self.app.post(lambda p=power, r=removed: update(p, r))
            except OSError:
                pass
            self.session.sleep(10)

    def saved(self):
        return self.session.saved and bool(self.session.written)

    def facts(self):
        battery, ac = self.power_state
        if not self.session.identity or self.removed:
            yield self.t("home.usb"), "dim"
        elif self.saved():
            yield self.t("home.written"), "good"
        elif self.session.saved:
            yield self.t("home.ready"), "dim"
        else:
            yield self.t("home.pending"), "warning"
        if ac is not None:
            yield self.t("home.ac" if ac else "home.unplugged"), None
        for value in battery:
            yield self.t("home.battery", value=value), None

    def picture_failure(self):
        # Longer in the header than a usual notice: there is something to do before the power goes off.
        return ("home.usbGone", "danger", 30) if usb_gone(self.session) else ("ui.pictureFailed", "danger")

    def title(self):
        return self.t("home.title")

    def back(self):
        return False

    def status(self, module, record=None):
        record = record or self.session.records.get(module.KEY)
        if not record:
            return self.t("home.absent" if self.absent(module) else "home.none"), "dim"
        return compact(self.t, status_key(record, module)), status_tone(record, module)

    def group(self, name):
        return [m for m in self.modules if getattr(m, "GROUP", "check") == name]

    def auto(self):
        return [m for m in self.modules if getattr(m, "AUTO", False)]

    def done(self, module):
        record = self.session.records.get(module.KEY)
        return record is not None and record["status"] not in ("cancelled", "error")

    def absent(self, module):
        """True only when it is sure that this PC has nothing to check. Plugging it in changes the answer."""
        try:
            return hasattr(module, "present") and module.present(self.session) is False
        except Exception:
            return False  # An unreadable device could still be present.

    def unfinished(self):
        return [m for m in self.group("hand") if not self.done(m)]

    def pending(self):
        return [m for m in self.unfinished() if not self.absent(m)]

    def counts(self):
        """(done, all) of the automatic checks and of those by hand. What is not in this PC is in neither number."""
        auto, hand = self.auto(), self.group("hand")
        done = sum(self.done(m) for m in hand)
        return [(sum(self.done(m) for m in auto), len(auto)), (done, done + len(self.pending()))]

    def actions(self):
        """First is the main action. Keep the others in their usual order."""
        auto, hand = self.counts()
        run = "all", self.t("home.all"), self.start
        guide = "hand", self.t("home.guide"), self.guide
        results = "results", self.t("home.results"), self.results
        if auto[0] < auto[1]:
            return [run, guide, results] if hand[0] < hand[1] else [run, results]
        if hand[0] < hand[1]:
            return [guide, run, results]
        if not self.session.saved and self.session.identity and not self.removed:
            return [("save", self.t("home.saveNow"), self.save), run, results]
        return [results, run]

    def places(self, ui, width, height):
        groups = [(g, found) for g in GROUPS if (found := self.group(g))]
        return dashboard(self, ui, width, height, groups)

    def current_note(self):
        if self.note[0] == "home.saved" and not self.session.saved:
            return "home.unsaved", "warning"
        return self.note

    def notes(self):
        key, tone = self.current_note()
        if key:
            yield Label(self.t(key), 13 if key == "home.saved" else 14, tone)
        elif not self.session.saved:
            yield Label(self.t("home.unsaved"), 14, "warning")
        yield Label(self.t("home.about"), 14, "dim")

    def save_button(self):
        return Button(self.t("home.save"), self.save, "save",
                      enabled=self.session.identity is not None and not self.session.saved)

    def buttons(self):
        return [Button("?", self.app.help, "help"),
                Button(self.t("home.language"), self.language, "language"),
                Button(self.t("home.turn"), self.app.turn, "turn"),
                Button(self.t("home.power"), self.power, "power"), self.save_button()]

    def results(self):
        self.app.open(ResultsPage(self))

    def guide(self):
        self.app.open(GuidePage(self))

    def start(self):
        # Only the local button opens results. A remote start returns to its previous page.
        self.run_all(after=self.results)

    def language(self):
        self.app.words.language = self.session.language = "en" if self.app.words.language == "ja" else "ja"

    def power(self):
        text = self.t("home.powerAsk") if self.session.saved else self.t("home.unsaved") + "\n" + self.t("home.powerAsk")
        self.app.open(MessagePage(self.app, self.t("home.power"), text,
                                  [Button(self.t("home.power"), self.app.power_off, "yes", primary=True)]))

    def open(self, module):
        self.app.open(self.module_page(module))

    def module_page(self, module):
        page = getattr(module, "page", None)
        self.note = ("", "")
        return page(self.app, self.session) if page else CheckPage(self.app, self.session, module)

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
        modules = self.auto()
        self.session.steps = {}  # Hide the last run before the worker gets its first turn.

        def ended(result, problem):
            if problem:
                self.note = save_failure(self.session) if self.session.condition else ("measure.failed", "danger")
            else:
                self.note = ("home.saved", "good") if self.session.identity is not None else ("home.noUsb", "warning")
            if after:
                after()

        self.app.open(JobPage(self.app, self.t("home.all"),
                              lambda progress, cancelled: self.session.run_all(modules, self.t, progress, cancelled), ended, home=self))

    def save(self):
        def ended(result, problem):
            self.note = save_failure(self.session) if problem else ("home.saved", "good")
        self.app.open(JobPage(self.app, self.t("home.save"), lambda progress, cancelled: self.session.save(), ended))


class DetailsPage(CheckPage):
    """A hand check's own page may start taking input immediately. Show its record first."""

    def __init__(self, home, module):
        super().__init__(home.app, home.session, module)
        self.home = home

    def buttons(self):
        return Page.buttons(self) + [Button(self.t("home.details"), lambda: self.home.open(self.module), "open")]


class ResultsPage(Page):
    grid = True

    def __init__(self, home):
        super().__init__(home.app)
        self.home = home

    def title(self):
        return self.t("home.results")

    def display_state(self):
        return self.home.display_state()

    def report(self):
        records = self.home.session.records
        checks = [m for m in self.home.modules if hasattr(m, "lines")]
        priority = ("status.failed", "status.attention", "status.error", "status.unsupported",
                    "status.cancelled", "status.partly", "status.passed", "status.seen")

        def key(m):
            if m.KEY in records:
                return status_key(records[m.KEY], m)
            return "home.absent" if self.home.absent(m) else "results.none"

        # A person's answer and a qualified pass must never inflate the machine's pass count.
        checks.sort(key=lambda m: priority.index(key(m)) if key(m) in priority else len(priority))
        return Counter(key(m) for m in checks), checks

    def body(self):
        counts, checks = self.report()
        missing = counts.pop("results.none", 0)
        counts.pop("home.absent", None)
        totals = [(compact(self.t, key), "good" if key == "status.seen" else TONE.get(key.removeprefix("status."), ""), n)
                  for key, n in counts.items()]
        widgets = [Totals(totals)] if totals else []
        key, tone = self.home.current_note()
        if key:
            widgets.append(Label(self.t(key), 14, tone, 1))
        widgets.append(Label(self.t("results.missing", count=missing), 16, "dim", 2))
        for module in checks:
            record = self.home.session.records.get(module.KEY)
            status = (self.home.status(module) if record or self.home.absent(module)
                      else (self.t("results.none"), "dim"))
            widgets.append(Tile(module.KEY, self.t(module.KEY+".title"), status, lambda m=module: self.show(m),
                                reason(module, record, self.t)))
        return widgets

    def show(self, module):
        if module.KEY in self.home.session.records:
            self.app.open(DetailsPage(self.home, module))
        else:
            self.home.open(module)

    def buttons(self):
        return [Button(self.t("home.return"), self.app.back, "home"), self.home.save_button(),
                Button(self.t("home.guide"), self.home.guide, "guide", primary=True, enabled=bool(self.home.pending()))]


class GuidePage(Page):
    def __init__(self, home):
        super().__init__(home.app)
        self.home, self.steps = home, home.unfinished()
        self.at, self.skipped, self.current = 0, {}, None

    def opened(self):
        while self.at < len(self.steps):
            module = self.steps[self.at]
            if not self.home.absent(module):
                break
            self.skipped[module.KEY] = "guide.absent"
            self.at += 1

    def title(self):
        if self.at == len(self.steps):
            return self.t("home.guide")
        return f"{self.at+1}/{len(self.steps)}  " + self.t("home.guide")

    def body(self):
        widgets = []
        if self.at == len(self.steps):
            widgets.append(Label(self.t("guide.end"), 18))
        else:
            key = self.steps[self.at].KEY
            widgets.append(FocusCard(key, self.t(key+".title"), self.t(key+".about"), None))
        for i, module in enumerate(self.steps):
            if module.KEY in self.skipped:
                status = self.t(self.skipped[module.KEY]), "dim"
            elif i == self.at:
                status = self.t("ui.next"), "accent"
            else:
                status = self.home.status(module)
            widgets.append(Tile(module.KEY, self.t(module.KEY+".title"), status))
        return widgets

    def start(self):
        self.current = self.home.module_page(self.steps[self.at])
        self.app.open(self.current)

    def resumed(self, closed):
        if closed is self.current:
            self.current = None
            self.advance()

    def advance(self, skip=False):
        module = self.steps[self.at]
        if skip or module.KEY not in self.home.session.records:
            self.skipped[module.KEY] = "guide.skipped"
        self.at += 1
        self.app.hits = []
        self.opened()
        self.app.focus, self.app.scroll = None, 0

    def buttons(self):
        if self.at == len(self.steps):
            return super().buttons()
        return [Button(self.t("guide.stop"), self.app.back, "stop"),
                Button(self.t("ui.skip"), lambda: self.advance(skip=True), "skip"),
                Button(self.t("ui.start"), self.start, "start", primary=True)]


assert set("status." + s for s in STATUSES) <= set(TEXT)
