"""Direct ALSA, with anonymous RAM files for the two commands that need a filename."""
import array
import math
import os
import re
import sys

from modules._worker import Worker
from pages import may_leave, next_steps
from session import collector
from ui import Button, Label, Page, Progress, Row

KEY, KIND, AUTO, GROUP = "sound", None, False, "hand"
ITEMS = ("speakerLeft", "speakerRight", "phonesLeft", "phonesRight", "mic")
# How loud the test itself is, as a share of full scale. This is the only volume step:
# Master and Speaker add up in dB, so lowering both to 15% once left about -111 dB.
LEVELS = (10, 25, 50, 100)
RATE = 48000
PLAYS = re.compile(r"Master|PCM|Speaker|Headphone|Headset|Front|Surround|Center|LFE|Side|Line Out|\bLO\b|IEC958|DAC", re.I)
NEAR_EARS = re.compile(r"Headphone|Headset", re.I)
NOT_PLAYS = re.compile(r"Mic|Boost|Beep|Capture|Loopback|Auto|Input", re.I)
HEARS = re.compile(r"^(Capture|Mic|Headset Mic|Internal Mic|Dmic\d*|Digital)$", re.I)
TEXT = {
    "sound.busy": ("前の音声処理がまだ終わりません。少し待って開き直してください。",
                   "The previous audio check is still waiting for a device. Wait a moment and reopen it."),
    "sound.title": ("音とマイク", "Sound and microphone"),
    "sound.about": ("左、右、両方の順に鳴ります。聞こえなければ音量を上げてもう一度。イヤホンは耳から離して小さい音から。",
                    "Listen for left, right, then both. Raise the volume if you hear nothing. Keep headphones away from your ears at first."),
    "sound.jack": ("イヤホン端子", "Headphone socket"),
    "sound.jackOn": ("挿さっている（イヤホンから鳴る）", "In use (plays there)"),
    "sound.jackOff": ("空き（スピーカーから鳴る）", "Empty (speakers play)"),
    "sound.micHint": ("録音中の 3 秒は、声を出すか手をたたいてください。",
                      "Speak or clap during the 3 seconds of recording."),
    "sound.micResult": ("マイクに入った音", "What the microphone got"),
    "sound.micHeard": ("音を拾った", "Picked up sound"),
    "sound.micFlat": ("雑音だけ（声や手拍子が無い）", "Steady noise only"),
    "sound.micSilent": ("何も入っていない", "Nothing at all"),
    "sound.none": ("サウンドカードが見つかりません。この起動ではドライバーがない場合があります。",
                   "No sound card found. This start may lack a driver."),
    "sound.unavailable": ("この機器を使えません。接続と出力先を確認してください。",
                          "Could not use this device. Check the connection and selected output."),
    "sound.noInput": ("この起動では録音の入力が見つかりません。", "No recording input on this start."),
    "sound.noOutput": ("この起動では再生の出力が見つかりません。", "No playback output on this start."),
    "sound.output": ("出力を切り替える", "Change output"),
    "sound.input": ("入力を切り替える", "Change input"),
    "sound.analog": ("アナログ・内蔵など", "Analog / internal or other"),
    "sound.pick": ("行を選んで切り替えます。● は選択中です。", "Select a row to switch. A dot marks the current device."),
    "sound.volume": ("音量を変える", "Volume step"),
    "sound.play": ("音を鳴らす", "Play test"),
    "sound.record": ("3 秒録音して再生", "Record 3 s and play"),
    "sound.stop": ("止める", "Stop"),
    "sound.answer": ("各行を押して答えてください。録音はメモリ内で再生後に消えます。",
                     "Tap each row to answer. The recording is discarded after playback."),
    "sound.finish": ("記録する", "Record answers"),
    "sound.speakerLeft": ("スピーカー 左", "Left speaker"),
    "sound.speakerRight": ("スピーカー 右", "Right speaker"),
    "sound.phonesLeft": ("イヤホン 左", "Left headphone"),
    "sound.phonesRight": ("イヤホン 右", "Right headphone"),
    "sound.mic": ("マイク", "Microphone"),
    "sound.yes": ("聞こえた", "Heard"),
    "sound.no": ("聞こえなかった", "Did not hear"),
    "sound.skip": ("試していない", "Not tried"),
    "sound.left": ("左", "Left"),
    "sound.right": ("右", "Right"),
    "sound.both": ("両方", "Both"),
    "sound.level": ("録音中・入力レベル", "Recording · input level"),
    "sound.replay": ("録音を再生中", "Playing recording"),
    "sound.idle": ("待機中", "Ready"),
    "sound.nextWindows": ("Windows が使える場合は、サウンド設定で入力と出力の機器を確認してください。",
                          "If Windows is available, check the input and output devices in its sound settings."),
}


def present(session):
    return any(session.path("/sys/class/sound").glob("card[0-9]*"))


def devices(session, command):
    found = []
    try:
        output = session.command([command, "-l"], timeout=2)
        for line in output.splitlines():
            match = re.match(r"card (\d+): .*?, device (\d+): (.*)", line)
            if match:
                digital = bool(re.search(r"HDMI|DisplayPort|\bDP\b", line, re.I))
                found.append((int(match[1]), int(match[2]), digital))
    except (collector.Unavailable, UnicodeError):
        pass
    return sorted(found, key=lambda d: d[2])


def controls(session, card):
    """The mixer names of a card, each with its index: "Master,0"."""
    try:
        output = session.command(["amixer", "-c", str(card), "scontrols"], timeout=2) or ""
    except (collector.Unavailable, UnicodeError):
        return []  # A USB device may have no mixer.
    return [f"{name},{index}" for name, index in re.findall(r"^Simple mixer control '(.+)',(\d+)$", output, re.M)]


def plugged(session, card):
    """True or False for the headphone socket; None when the card does not say."""
    try:
        output = session.command(["amixer", "-c", str(card), "contents"], timeout=2) or ""
    except (collector.Unavailable, UnicodeError):
        return None
    # "Phantom" sockets are the ones the card cannot sense; they always read as on.
    found = re.findall(r"name='([^'\n]*(?:Headphone|Headset)[^'\n]*Jack)'[^\n]*\n[^\n]*\n\s*: values=(on|off)", output)
    found = [value for name, value in found if "Phantom" not in name and "Mic" not in name]
    return "on" in found if found else None


def tone(side, volume=LEVELS[0]):
    pcm = array.array("h")
    length = RATE * 4 // 5
    for i in range(length):
        fade = min(1, i / 800, (length - i) / 800)
        sample = int(32000 * (volume / 100) * fade * math.sin(2 * math.pi * 1000 * i / RATE))
        pcm.extend((0 if side == "right" else sample, 0 if side == "left" else sample))
    return pcm.tobytes()


def swing(samples):
    """Half the distance between the highest and lowest sample: a constant offset is not sound."""
    return (max(samples) - min(samples)) / 65536 if samples else 0


def decibels(value):
    return 20 * math.log10(value) if value > 0 else -99


def peak(fd):
    """The last quarter second, on a 60 dB scale: speech often stays below 5% of full scale."""
    size = os.fstat(fd).st_size // 4 * 4
    samples = os.pread(fd, min(size, RATE), max(0, size - RATE))
    return max(0, min(1, decibels(swing(memoryview(samples[:len(samples) // 4 * 4]).cast("h")[::2].tolist())) / 60 + 1))


def judge(samples):
    """Whether a recording holds a sound that comes and goes. A dead input is flat; an open one only hisses."""
    block = RATE // 50 * 2
    best, result = 0, "silent"
    for side in (0, 1):  # Many laptops have one microphone: either side will do.
        # The first moments are the input settling, not the room.
        sizes = [swing(samples[at + side:at + block:2]) for at in range(RATE // 2 * 2, len(samples) - block + 1, block)]
        if not sizes:
            continue
        loud, quiet = max(sizes), sorted(sizes)[len(sizes) // 10]
        best = max(best, loud)
        if loud > 0.0003 and result == "silent":
            result = "flat"
        if loud > 0.003 and (loud > 4 * quiet or loud > 0.2):
            result = "heard"
    return {"result": result, "peakDb": round(decibels(best))}


def partly(record):
    return "skip" in record.get("answers", {}).values()


def after(record):
    return ["sound.nextWindows"] if record.get("reason") == "noSound" else []


def lines(record, t):
    if record.get("reason") == "noSound":
        return [("", t("sound.none"), "dim")]
    found = [(t("sound." + key), t("sound." + answer), {"no": "warning", "skip": "dim"}.get(answer, ""))
             for key, answer in record["answers"].items()]
    if record.get("mic"):
        found.append(heard(record["mic"], t))
    return found


def heard(mic, t):
    result = mic["result"]
    value = t("sound.mic" + result.capitalize())
    if result != "silent":
        value += f"  {mic['peakDb']} dB"
    return t("sound.micResult"), value, "good" if result == "heard" else "warning"


class Audio(Worker):
    def __init__(self, session, post):
        super().__init__(session)
        self.post = post
        self.state, self.level, self.mic, self.jack = "idle", 0, None, None

    def work(self, outputs, inputs, volume, mic):
        self.outputs, self.inputs, self.volume = outputs, inputs, volume
        try:
            self.play(mic)
        finally:
            if not self.stop.is_set():
                self.post(lambda: None)  # Draw the idle controls once after the last meter update.

    def sset(self, card, control, *wanted):
        """Use the first setting this control accepts."""
        for values in wanted:
            if self.stop.is_set():
                return
            try:
                # "--": a level such as -20dB would otherwise be read as an option.
                self.session.command(["amixer", "-q", "-c", str(card), "--", "sset", control, *values],
                                     timeout=1, cancelled=self.stop.is_set)
                return
            except collector.Unavailable:
                pass

    def open_output(self, card):
        """Everything on the way to the speaker at 0 dB; anything worn on the ears stays 20 dB lower."""
        usb = self.session.path(f"/proc/asound/card{card}/usbid").exists()
        for control in controls(self.session, card):
            if PLAYS.search(control) and not NOT_PLAYS.search(control):
                level, other = ("-20dB", "40%") if usb or NEAR_EARS.search(control) else ("0dB", "85%")
                self.sset(card, control, ("playback", level, "unmute"), ("playback", other, "unmute"), ("unmute",))
        self.jack = plugged(self.session, card)

    def open_input(self, card):
        for control in controls(self.session, card):
            name = control.rpartition(",")[0]
            if re.search(r"Mic Boost$", name):
                self.sset(card, control, ("34%",))
            elif HEARS.search(name):
                self.sset(card, control, ("capture", "80%", "cap"), ("cap",))

    def play(self, mic):
        try:
            self.open_output(self.outputs[0][0])
            if mic:
                self.mic = None
                self.open_input(self.inputs[0][0])
                self.audio("mic")
            else:
                for side in ("left", "right", "both"):
                    if self.stop.is_set():
                        break
                    self.audio(side)
            self.state = "idle"
        except Exception:
            self.state = "idle" if self.stop.is_set() else "unavailable"
        finally:
            self.level = 0

    def audio(self, side):
        def command(program, device):
            card, number, _ = device
            return [program, "-q", "-D", f"plughw:{card},{number}", "-t", "raw", "-f", "S16_LE",
                    "-r", str(RATE), "-c", "2"]

        def monitor():
            try:
                self.level = peak(fd)
            except OSError:
                return True
            return self.stop.is_set()

        # collector.run gives the child no stdin. Both programs open the same
        # anonymous memory through the parent's fd, even with close_fds.
        with os.fdopen(os.memfd_create("pcm"), "wb") as stream:
            fd = stream.fileno()
            path = f"/proc/{os.getpid()}/fd/{fd}"
            if self.stop.is_set():
                return
            if side == "mic":
                self.state = "level"
                self.session.command(command("arecord", self.inputs[0]) + ["-d", "3", path],
                                     timeout=6, cancelled=monitor)
                if os.fstat(fd).st_size != RATE * 4 * 3:
                    raise OSError()
                samples = array.array("h", os.pread(fd, RATE * 4 * 3, 0))
                self.mic = judge(samples)
                # A quiet voice is raised so it can be recognised; a loud one is held under the chosen volume.
                middle = sum(samples) / len(samples)
                top = max(max(samples) - middle, middle - min(samples), 1)
                gain = min(20, 32000 * min(1, LEVELS[self.volume] * 2 / 100) / top)
                os.pwrite(fd, array.array("h", (int((n - middle) * gain) for n in samples)), 0)
                self.state = "replay"
            else:
                self.state = side
                os.write(fd, tone(side, LEVELS[self.volume]))
            if not self.stop.is_set():
                self.session.command(command("aplay", self.outputs[0]) + [path], timeout=6, cancelled=self.stop.is_set)


class SoundPage(Page):
    @property
    def refresh(self):
        return 0.12 if self.busy() else None

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.start = session, session.clock()
        self.outputs, self.inputs, self.picking = [], [], None
        self.answers = {key: "skip" for key in ITEMS}
        self.volume, self.worker = 1, Audio(session, app.post)
        self.blocked = False

    def title(self):
        return self.t("sound.title")

    def opened(self):
        self.blocked = self.worker.occupied()
        if self.blocked:
            return
        self.outputs, self.inputs = devices(self.session, "aplay"), devices(self.session, "arecord")
        if not self.outputs and not self.inputs:
            self.save(status="unsupported", reason="noSound")
        elif self.outputs:
            self.worker.jack = plugged(self.session, self.outputs[0][0])

    def closed(self):
        self.worker.close()
        self.worker.level = 0

    def busy(self):
        return self.worker.thread is not None and self.worker.thread.is_alive()

    def body(self):
        if self.blocked:
            return [Label(self.t("sound.busy"))]
        if not self.outputs and not self.inputs:
            return [Label(self.t("sound.none"))] + next_steps(sys.modules[__name__], {"reason": "noSound"}, self.t)

        def describe(device):
            card, number, digital = device
            kind = "HDMI / DP" if digital else self.t("sound.analog")
            return f"{card}.{number}   {kind}"

        if self.picking:
            devices_list = self.picking
            rows = [Label(self.t("sound.pick"))]
            for i, device in enumerate(devices_list):
                rows.append(Row(describe(device), "●" if i == 0 else "", id=str(i), action=lambda n=i: self.pick(n)))
            return rows

        rows = [Label(self.t("sound.about"))]
        for key, devices_list in (("output", self.outputs), ("input", self.inputs)):
            if not devices_list:
                rows.append(Label(self.t("sound.noInput" if key == "input" else "sound.noOutput"), 14, "dim"))
            else:
                rows.append(Row(self.t("sound." + key), describe(devices_list[0]), id=key,
                                action=lambda d=devices_list: self.select(d), enabled=len(devices_list) > 1 and not self.busy()))
        if self.worker.jack is not None:
            rows.append(Row(self.t("sound.jack"), self.t("sound.jackOn" if self.worker.jack else "sound.jackOff"), id="jack"))
        rows += [Row(self.t("sound.volume"), f"{LEVELS[self.volume]}%", action=self.step, enabled=not self.busy()),
                 Label(self.t("sound." + self.worker.state), tone="accent"), Progress(self.worker.level),
                 Label(self.t("sound.micHint"), 14, "dim")]
        if self.worker.mic:
            rows.append(Row(*heard(self.worker.mic, self.t), id="heard"))
        rows.append(Label(self.t("sound.answer"), 14, "dim"))
        for key, (label, value, tone_name) in zip(self.answers, lines({"answers": self.answers}, self.t)):
            rows.append(Row(label, value, tone_name, id=key, action=lambda k=key: self.answer(k)))
        return rows

    def select(self, choices):
        self.picking = choices
        self.app.hits, self.app.scroll, self.app.dirty = [], 0, True  # Esc alone draws nothing.

    def pick(self, index):
        self.picking.insert(0, self.picking.pop(index))
        if self.picking is self.outputs:
            self.worker.jack = plugged(self.session, self.outputs[0][0])
        self.select(None)

    def back(self):
        if self.picking:
            self.select(None)
            return False
        return may_leave(self, set(self.answers.values()) - {"skip"})

    def step(self):
        self.volume = (self.volume + 1) % len(LEVELS)

    def answer(self, key):
        choices = ("skip", "yes", "no")
        self.answers[key] = choices[(choices.index(self.answers[key]) + 1) % len(choices)]

    def buttons(self):
        buttons = super().buttons()
        if self.picking:
            return buttons
        if self.busy():
            return buttons + [Button(self.t("sound.stop"), self.worker.stop.set, "stop")]
        if self.outputs:
            buttons.append(Button(self.t("sound.play"), lambda: self.start_audio(False), "play", primary=True))
            if self.inputs:
                buttons.append(Button(self.t("sound.record"), lambda: self.start_audio(True), "record"))
        if self.outputs or self.inputs:
            buttons.append(Button(self.t("sound.finish"), self.finish, "finish"))
        return buttons

    def save(self, **fields):
        self.session.record(sys.modules[__name__], dict(fields, seconds=int(self.session.clock() - self.start)))

    def finish(self):
        status = "attention" if "no" in self.answers.values() else "passed" if "yes" in self.answers.values() else "cancelled"
        mic = {"mic": dict(self.worker.mic)} if self.worker.mic else {}
        self.save(status=status, by="person", answers=dict(self.answers), **mic)
        self.app.close(self)

    def start_audio(self, mic):
        if self.busy() or not self.outputs or mic and not self.inputs:
            return
        self.worker.launch(self.worker.work, list(self.outputs), list(self.inputs), self.volume, mic)


page = SoundPage
