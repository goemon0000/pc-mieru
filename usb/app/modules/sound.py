"""Direct ALSA, with anonymous RAM files for the two commands that need a filename."""
import array
import math
import os
import re
import sys

from modules._worker import Worker
from session import collector
from ui import Button, Label, Page, Progress, Row

KEY, KIND, AUTO, GROUP = "sound", None, False, "hand"
ITEMS = ("speakerLeft", "speakerRight", "phonesLeft", "phonesRight", "mic")
LEVELS = (15, 30, 50, 70)
RATE = 48000
TEXT = {
    "sound.busy": ("前の音声処理がまだ終わりません。少し待って開き直してください。",
                   "The previous audio check is still waiting for a device. Wait a moment and reopen it."),
    "sound.title": ("音とマイク", "Sound and microphone"),
    "sound.about": ("耳から離して小さい音から。左、右、両方の順に鳴ります。イヤホンも挿して試してください。",
                    "Start quietly, away from your ears. Listen for left, right, then both. Try headphones too."),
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


def tone(side, volume=LEVELS[0]):
    pcm = array.array("h")
    length = RATE // 2
    for i in range(length):
        fade = min(1, i / 800, (length - i) / 800)
        sample = int(6000 * (volume / LEVELS[-1]) * fade * math.sin(2 * math.pi * 440 * i / RATE))
        pcm.extend((0 if side == "right" else sample, 0 if side == "left" else sample))
    return pcm.tobytes()


def peak(fd):
    size = os.fstat(fd).st_size
    samples = os.pread(fd, min(size, RATE), max(0, size - RATE))
    return max(map(abs, memoryview(samples[:len(samples) // 2 * 2]).cast("h")), default=0) / 32768


def lines(record, t):
    if record.get("reason") == "noSound":
        return [("", t("sound.none"), "dim")]
    return [(t("sound." + key), t("sound." + answer), {"no": "warning", "skip": "dim"}.get(answer, ""))
            for key, answer in record["answers"].items()]


class Audio(Worker):
    def __init__(self, session, post):
        super().__init__(session)
        self.post = post
        self.state, self.level = "idle", 0

    def work(self, outputs, inputs, volume, mic):
        self.outputs, self.inputs, self.volume = outputs, inputs, volume
        try:
            self.play(mic)
        finally:
            if not self.stop.is_set():
                self.post(lambda: None)  # Draw the idle controls once after the last meter update.

    def mixer(self, card, controls):
        for control in controls:
            if self.stop.is_set():
                return
            try:
                self.session.command(["amixer", "-q", "-c", str(card), "sset", control,
                                      f"{LEVELS[self.volume]}%", "cap" if control == "Capture" else "unmute"],
                                     timeout=1, cancelled=self.stop.is_set)
            except collector.Unavailable:
                pass  # A USB device may have no mixer.

    def play(self, mic):
        try:
            self.mixer(self.outputs[0][0], ("Master", "PCM", "Speaker", "Headphone"))
            if mic:
                self.mixer(self.inputs[0][0], ("Capture",))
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
                # Fixed-volume USB devices may have no playback mixer.
                samples = array.array("h", os.pread(fd, RATE * 4 * 3, 0))
                top = max(map(abs, samples), default=0)
                ceiling = 32767 * LEVELS[self.volume] // 100
                if top > ceiling:
                    limited = array.array("h", (int(n * ceiling / top) for n in samples))
                    os.pwrite(fd, limited, 0)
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
        self.volume, self.worker = 0, Audio(session, app.post)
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

    def closed(self):
        self.worker.close()
        self.worker.level = 0

    def busy(self):
        return self.worker.thread is not None and self.worker.thread.is_alive()

    def body(self):
        if self.blocked:
            return [Label(self.t("sound.busy"))]
        if not self.outputs and not self.inputs:
            return [Label(self.t("sound.none"))]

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
        rows += [Row(self.t("sound.volume"), f"{LEVELS[self.volume]}%", action=self.step, enabled=not self.busy()),
                 Label(self.t("sound." + self.worker.state), tone="accent"), Progress(self.worker.level),
                 Label(self.t("sound.answer"), 14, "dim")]
        for key, (label, value, tone_name) in zip(self.answers, lines({"answers": self.answers}, self.t)):
            rows.append(Row(label, value, tone_name, id=key, action=lambda k=key: self.answer(k)))
        return rows

    def select(self, choices):
        self.picking = choices
        self.app.hits, self.app.scroll = [], 0

    def pick(self, index):
        self.picking.insert(0, self.picking.pop(index))
        self.select(None)

    def back(self):
        if self.picking:
            self.select(None)
            return False
        return True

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
        self.save(status=status, by="person", answers=dict(self.answers))
        self.app.back()

    def start_audio(self, mic):
        if self.busy() or not self.outputs or mic and not self.inputs:
            return
        self.worker.launch(self.worker.work, list(self.outputs), list(self.inputs), self.volume, mic)


page = SoundPage
