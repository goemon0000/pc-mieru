"""One text file with the fine details of this PC, to hand to an AI for a closer look.

Everything is read-only with fixed arguments. Only listed fields of a report are kept,
and redact.py then takes the identifiers out of every text.
"""
import json
import re

import redact
from session import collector
from ui import Button, Label, Page
from pages import JobPage, save_failure

KEY = "analysis"
KIND = None
AUTO = False
GROUP = "output"
FORMAT = "pcm-analysis/1"
LIMIT = 400 * 1024

TEXT = {
    "analysis.title": ("AI に分析してもらうファイル", "A file for an AI to analyze"),
    "analysis.about": (
        "この PC の細かい値を 1 つの文字ファイルにまとめます。好きな AI に渡すと、状態のまとめや気になる点を聞けます。"
        "PC に困りごとがある時の相談にも使えます。",
        "Puts the fine details of this PC into one text file. Give it to the AI of your choice and ask about the "
        "condition of the PC and anything that stands out. It also helps when something is wrong with the PC."),
    "analysis.holds": (
        "入る物: 計測と検査の結果、ドライブの健康の記録、システムの警告とエラー、部品の型番、温度と電池の値。",
        "In the file: measurements and check results, drive health logs, system warnings and errors, "
        "part models, temperatures and battery values."),
    "analysis.hides": (
        "伏せる物: シリアル番号、UUID、MAC アドレスと IP アドレス、PC の名前、管理番号、Windows のキー、ディスクの名前。"
        "念のため、渡す前に中身を読んでください。",
        "Left out: serial numbers, UUIDs, MAC and IP addresses, the PC name, asset tags, Windows keys and disk labels. "
        "Still, read the file before you hand it over."),
    "analysis.local": ("自動でどこかへ送ることはありません。", "Nothing is sent anywhere by itself."),
    "analysis.read": ("中身を読む", "Read the file"),
    "analysis.previous": ("前へ", "Previous"),
    "analysis.next": ("次へ", "Next"),
    "analysis.save": ("USB に保存", "Save to USB"),
    "analysis.making": ("まとめています", "Putting it together"),
    "analysis.saved": ("USB メモリの PCMieru フォルダーの results に保存しました。",
                       "Saved to the results folder in the PCMieru folder of the USB drive."),
    "analysis.failed": ("ファイルを作れませんでした。", "Could not make the file."),
}

HEADER = """\
=== AI へのお願い ===
これは PCMieru USB (中古の PC を売る人向けの検査用 USB) が作った、1 台の PC の記録です。下の JSON を読んで、日本語で次を答えてください。
1. この PC の状態のまとめ (専門でない人にも分かる言葉で)
2. 気になる点と、その根拠になる値 (どの欄の何という値か)
3. それを確かめる方法
4. 中古で売る時に、買い手へ伝えるべきこと
きまり:
- 記録に書かれていないことを言う時は「推測」と明記してください。
- 「測れなかった」と「問題が無い」を混同しないでください。status が ok でない値、null の値、notCollected にある物は、調べられていません。
- omitted にある箇所は、大きさを抑えるために省いた物です。
- [伏せました] は、持ち主や 1 台を特定できる値を消した跡です。推測して埋めないでください。
PC の不調の相談なら、この文の後に困っている事を書き足して渡してください。

=== Request to the AI ===
This is a record of one PC, made by PCMieru USB (a test stick for people who sell used PCs). Read the JSON below and answer:
1. A summary of the condition of this PC, in plain words
2. Points of concern, each with the values that support it (which field, which value)
3. How to check each of them
4. What a buyer should be told if the PC is sold used
Rules:
- Mark anything the record does not say as a guess.
- "Not measured" is not "no fault". A value whose status is not ok, a null, and anything in notCollected was not examined.
- "omitted" lists what was left out to keep the file small.
- [伏せました] marks a removed value that could identify the owner or the unit. Do not guess it.
To ask about a fault, add what goes wrong after this text.

=== 値の単位と意味 / Units and meaning ===
- condition: pcm-condition/1. Each value is {status, value, source}; only status "ok" has a value. capacityBytes and *Bytes are bytes, *Mhz MHz, *MtPerSec MT/s, *Mwh milliwatt-hours, *Mm / Inches as named.
- checkup: the checks run on this USB. status: passed (no fault found in what was examined, not a promise), attention, failed, unsupported (cannot be checked), cancelled, error (did not run). Names carry units (maxCelsius, seconds). beside: checks that ran at the same time; drives of mode "beside" were read meanwhile, so their speeds can be a little low.
- 電池は満充電と設計の比率で比べます。80% 未満は注意。設計が 10 Wh 未満なら単位が疑わしく、比率だけを使います。
- 外観・音・カメラは人の回答です。端子は確認した接続だけで、通信機器は存在だけです。USB は起動用を含めて接続を見た経路です。
- battery.batteries[].fullPercentOfDesign: full charge as a percentage of design. Below 80% needs attention. With designWh under 10, use only the ratio because units may be wrong.
- cpu.drainedOnAc: true when the battery charge went down in several steps during the load although the PC was plugged in (batteryLossWh). Possible causes: a weak adapter, a PC that uses the battery together with the adapter by design, a setting that limits charging. null: not seen, or with a batteryLossWh, not clear.
- looks, sound, camera: a person's answers. skip means not checked. ports: observed connections only, null for untried, hardware indicates presence only. usbPaths counts observed paths including the boot drive, not sockets on the case.
- drives[].smartctl: smartctl -x -j. temperature is Celsius; ata_smart_attributes raw values are maker-specific.
- drives[].smartLog, errorLog, idController: nvme-cli JSON. temperature, wctemp, cctemp are Kelvin. data_units_* are units of 512000 bytes. percent_used is the maker's wear estimate (100 = rated life used).
- drives[].lifeTime, preEolInfo (eMMC): 0x01-0x0A = 0-100% of life used in steps of 10; preEolInfo 0x01 normal, 0x02 and 0x03 reserve running out.
- kernelMessages: dmesg, levels emerg to warn, this start of the USB system only. Numbers in [ ] are seconds since start. Many warnings are harmless firmware quirks.
- wifiJoining: the latest try to join a Wi-Fi network from the screen, from "way:" to "result:" for each way that was tried. Absent when Wi-Fi was not used.
- sensors: Linux hwmon and thermal zones. temp* are millidegrees Celsius, fan* rpm.
- powerSupplies: Linux sysfs. energy_* µWh, charge_* µAh, voltage_* µV, current_now µA, power_now µW, capacity percent.
- meminfo: kB means KiB.
- clockTrusted false: dates and times come from the PC clock and may be wrong.

=== JSON ===
"""

# Top-level fields of smartctl -j that describe the drive and its health.
SMARTCTL_FIELDS = (
    "device model_family model_name firmware_version user_capacity logical_block_size physical_block_size "
    "rotation_rate form_factor trim ata_version sata_version interface_speed smart_support smart_status "
    "ata_smart_data ata_sct_capabilities ata_smart_attributes power_on_time power_cycle_count temperature "
    "ata_smart_error_log ata_smart_self_test_log ata_smart_selective_self_test_log ata_device_statistics "
    "ata_sct_status ata_sct_erc ata_sct_temperature_history sata_phy_event_counters endurance_used spare_available "
    "nvme_version nvme_total_capacity nvme_smart_health_information_log nvme_self_test_log "
    "nvme_error_information_log").split()
SMART_LOG_FIELDS = (
    "critical_warning temperature avail_spare spare_thresh percent_used endurance_grp_critical_warning_summary "
    "data_units_read data_units_written host_read_commands host_write_commands controller_busy_time power_cycles "
    "power_on_hours unsafe_shutdowns media_errors num_err_log_entries warning_temp_time critical_comp_time "
    "thm_temp1_trans_count thm_temp2_trans_count thm_temp1_total_time thm_temp2_total_time").split() + [
    f"temperature_sensor_{i}" for i in range(1, 9)]
ERROR_FIELDS = ("error_count sqid cmdid status_field phase_tag parm_err_loc parm_error_location lba nsid vs trtype "
                "csi opcode cs trtype_spec_info log_page_version").split()
CONTROLLER_FIELDS = ("vid mn fr ver mdts oacs frmw lpa elpe npss wctemp cctemp mtfa hmpre tnvmcap unvmcap edstt dsto "
                     "nn oncs fna vwc sanicap").split()
DMI_TYPES = {
    0: ("bios", "Vendor|Version|Release Date|ROM Size|BIOS Revision|Firmware Revision"),
    1: ("system", "Manufacturer|Product Name|Version|Family|SKU Number|Wake-up Type"),
    2: ("board", "Manufacturer|Product Name|Version"),
    3: ("chassis", "Manufacturer|Type|Boot-up State|Power Supply State|Thermal State"),
    4: ("processor", "Socket Designation|Manufacturer|Version|Voltage|External Clock|Max Speed|Current Speed|Status|"
                     "Upgrade|Core Count|Core Enabled|Thread Count"),
    7: ("cache", "Socket Designation|Installed Size|Maximum Size|Operational Mode|Error Correction Type"),
    16: ("memoryArray", "Location|Use|Error Correction Type|Maximum Capacity|Number Of Devices"),
    17: ("memoryModule", "Locator|Bank Locator|Size|Form Factor|Type|Type Detail|Speed|Configured Memory Speed|"
                         "Manufacturer|Part Number|Rank|Data Width|Total Width|Configured Voltage"),
    22: ("battery", "Location|Manufacturer|Name|Design Capacity|Design Voltage|Chemistry|SBDS Chemistry"),
}
CPU_FIELDS = ("vendor_id", "cpu family", "model", "model name", "stepping", "microcode", "cpu MHz", "cache size",
              "siblings", "cpu cores", "flags", "bugs", "bogomips", "address sizes", "power management")
# Kernel arguments of the boot menu. The value of any other word is left out.
CMDLINE_WORDS = ("BOOT_IMAGE initrd boot nopersistence noresume noswap nonetworking nofstab raid module_blacklist "
                 "systemd.gpt_auto rd.systemd.gpt_auto systemd.mask panic quiet loglevel memtest nomodeset "
                 "pcmieru.mode pcmieru.autopoweroff").split()
SUPPLY_FIELDS = ("type online status present capacity capacity_level health technology manufacturer model_name "
                 "cycle_count energy_full_design energy_full energy_now charge_full_design charge_full charge_now "
                 "voltage_min_design voltage_now current_now power_now").split()
REASONS = {"gone": "noTool", "error": "commandFailed"}


def keep(data, names):
    return {name: data[name] for name in names if name in data} if isinstance(data, dict) else {}


class Gathering:
    """Reads the parts. What could not be read is listed with a word for the reason."""

    def __init__(self, session, cancelled):
        self.session, self.cancelled = session, cancelled
        self.missed, self.identifiers = [], []
        self.timed_out = False

    def miss(self, name, reason):
        self.missed.append({"name": name, "reason": reason})

    def command(self, name, args, accepted=lambda code: code == 0):
        if self.cancelled():
            return self.miss(name, "cancelled")
        try:
            return self.session.command(args, accepted, binary=True).decode("utf-8", errors="replace")
        except collector.Unavailable as exc:
            self.timed_out |= exc.status == "timeout"
            self.miss(name, REASONS.get(exc.status, exc.status))
        except Exception:  # One broken part must not lose the others.
            self.miss(name, "commandFailed")

    def report(self, name, args, accepted=lambda code: code == 0):
        text = self.command(name, args, accepted)
        if text is None:
            return None
        try:
            data = collector.json_object(text)
        except (ValueError, RecursionError):
            return self.miss(name, "badOutput")
        self.identifiers += redact.from_report(data)
        return data

    def section(self, name, build):
        try:
            return build()
        except Exception:
            self.miss(name, "error")
            return None

    def drives(self):
        def refuse(*args, **kwargs):
            raise collector.Unavailable("notCollected")
        # The same choice of drives as the measurement, without its health commands.
        found = collector.Collector(self.session.root, refuse, self.session.boot_disk).list_drives()
        return [self.section(f"drive{i}", lambda: self.drive(i, name, kind))
                for i, (name, kind, *_) in enumerate(found)]

    def drive(self, index, name, kind):
        entry = {"index": index, "kind": kind}
        if name is None:
            self.miss(f"drive{index}", "notReadable")
            return entry
        entry["device"] = name
        base = f"/sys/class/block/{name}"
        sectors = self.session.read(base + "/size")
        entry["capacityBytes"] = int(sectors) * 512 if sectors and sectors.isdigit() else None
        entry["model"] = self.session.read(f"{base}/device/{'name' if kind == 'emmc' else 'model'}")
        if kind == "emmc":
            entry["lifeTime"] = self.session.read(base + "/device/life_time")
            entry["preEolInfo"] = self.session.read(base + "/device/pre_eol_info")
            return entry
        if kind not in ("nvme", "ata"):
            self.miss(f"drive{index}", "notQueried")
            return entry
        device = f"/dev/{name}"
        parts = [("smartctl", ["smartctl", "-x", "-j"] + (["-d", "sat"] if kind == "ata" else []) + [device])]
        if kind == "nvme":
            parts += [(key, ["nvme", word, "-o", "json", device]) for key, word in
                      (("smartLog", "smart-log"), ("errorLog", "error-log"), ("idController", "id-ctrl"))]
        self.timed_out = False
        for key, args in parts:
            label = f"drive{index}.{key}"
            # A drive that hangs would hang every further command for as long.
            if self.timed_out:
                self.miss(label, "skippedAfterTimeout")
                continue
            # smartctl: bits 0 and 1 mean it read nothing; the higher bits report on the drive.
            accepted = (lambda code: code >= 0 and code & 3 == 0) if key == "smartctl" else (lambda code: code == 0)
            data = self.report(label, args, accepted)
            if data is None:
                continue
            if key == "smartctl":
                entry[key] = keep(data, SMARTCTL_FIELDS)
                about = data.get("smartctl")
                if isinstance(about, dict):
                    entry["smartctlExitStatus"] = about.get("exit_status")
                    entry["smartctlVersion"] = about.get("version")
            elif key == "smartLog":
                entry[key] = keep(data, SMART_LOG_FIELDS)
            elif key == "idController":
                entry[key] = keep(data, CONTROLLER_FIELDS)
            else:
                rows = data.get("errors")
                # Unused places of the log have an error count of zero.
                entry[key] = [keep(row, ERROR_FIELDS) for row in (rows if isinstance(rows, list) else [])
                              if isinstance(row, dict) and row.get("error_count") != 0]
        return entry

    def kernel_messages(self):
        text = self.command("kernelMessages", ["dmesg", "--level=emerg,alert,crit,err,warn"])
        return None if text is None else [line[:500] for line in text.splitlines()]

    def dmi(self):
        text = self.command("dmi", ["dmidecode"])
        if text is None:
            return None
        records = collector.parse_dmi(text)
        self.identifiers += redact.from_report([row for rows in records.values() for row in rows])
        return {name: [keep(row, fields.split("|")) for row in records[kind]]
                for kind, (name, fields) in DMI_TYPES.items() if kind in records}

    def pci(self):
        text = self.command("pci", ["lspci", "-nn"])
        return None if text is None else text.splitlines()

    def table(self, name, path, pattern):
        text = self.session.read(path)
        if text is None:
            return self.miss(name, "notPresent")
        found = {}
        for line in text.split("\n\n")[0].splitlines():  # cpuinfo: the first processor only
            key, sep, value = line.partition(":")
            if sep and pattern(key.strip(), value.strip()):
                found[key.strip()] = value.strip()
        return found

    def files(self, base, wanted):
        """{entry: {file: text}} of a folder of /sys, for the files that wanted(name) accepts."""
        found = {}
        for entry in sorted(self.session.path(base).glob("*")):
            values = {}
            for item in sorted(entry.glob("*")):
                if wanted(item.name):
                    value = self.session.read(f"{base}/{entry.name}/{item.name}")
                    if value is not None:
                        values[item.name] = int(value) if re.fullmatch(r"-?\d{1,15}", value) else value
            if values:
                found[entry.name] = values
        return found

    def sensors(self):
        return {"hwmon": self.files("/sys/class/hwmon",
                                    re.compile(r"name|(temp|fan)\d+_(input|label|max|crit|alarm)").fullmatch),
                "thermalZones": self.files("/sys/class/thermal", ("type", "temp").__contains__)}

    def supplies(self):
        found = []
        for entry in sorted(self.session.path("/sys/class/power_supply").glob("*")):
            base = f"/sys/class/power_supply/{entry.name}"
            # "Device": the battery of a mouse or a phone, not of this PC.
            if self.session.read(base + "/scope") == "Device":
                continue
            values = {name: self.session.read(f"{base}/{name}") for name in SUPPLY_FIELDS}
            found.append({name: value for name, value in values.items() if value is not None})
        return found

    def command_line(self):
        text = self.session.read("/proc/cmdline")
        if text is None:
            return self.miss("kernelCommandLine", "notPresent")
        words = []
        for word in text.split():
            name, sep, _ = word.partition("=")
            words.append(word if name in CMDLINE_WORDS else name + sep + (redact.HIDDEN if sep else ""))
        return " ".join(words)

    def versions(self):
        found = {"kernel": self.session.read("/proc/sys/kernel/osrelease"), "pcmieruUsb": self.session.version}
        for tool, args in (("nvme", ["nvme", "version"]), ("dmidecode", ["dmidecode", "--version"]),
                           ("lspci", ["lspci", "--version"])):
            text = self.command("version." + tool, args)
            found[tool] = text.strip().splitlines()[0] if text and text.strip() else None
        return found


def collect(session, cancelled=lambda: False):
    """The document, already without identifiers and small enough."""
    g = Gathering(session, cancelled)
    part = g.section
    document = {
        "format": FORMAT,
        "producer": {"app": "PCMieruUsb", "version": session.version, "environment": "usbLive"},
        "measuredAtUtc": session.condition["measuredAtUtc"] if session.condition else session.stamp(),
        "clockTrusted": False,
        "condition": part("condition", session.condition_document) if session.condition
        else g.miss("condition", "notMeasured"),
        "checkup": part("checkup", session.checkup_document),
        "drives": part("drives", g.drives),
        "kernelMessages": part("kernelMessages", g.kernel_messages),
        "dmi": part("dmi", g.dmi),
        "pci": part("pci", g.pci),
        "cpuinfo": part("cpuinfo", lambda: g.table("cpuinfo", "/proc/cpuinfo", lambda k, v: k in CPU_FIELDS)),
        "meminfo": part("meminfo", lambda: g.table("meminfo", "/proc/meminfo",
                                                   lambda k, v: re.fullmatch(r"\d+( kB)?", v))),
        "sensors": part("sensors", g.sensors),
        "powerSupplies": part("powerSupplies", g.supplies),
        "kernelCommandLine": part("kernelCommandLine", g.command_line),
        "versions": part("versions", g.versions),
        "notCollected": g.missed,
    }
    if session.wifi_notes:
        document["wifiJoining"] = list(session.wifi_notes)
    redactor = redact.Redactor(session.identifiers)
    redactor.add(g.identifiers)
    redactor.add(part("identifiers", lambda: redact.from_sysfs(session)) or [])
    return redactor.tree(document)


def pretty(node, depth=0):
    """JSON with short lists and objects on one line: a record per second would otherwise take a line per number."""
    short = json.dumps(node, ensure_ascii=False, allow_nan=False)
    if len(short) <= 100 or not isinstance(node, (dict, list)) or not node:
        return short
    pad = " " * (depth + 1)
    if isinstance(node, dict):
        items = [f"{json.dumps(k, ensure_ascii=False)}: {pretty(v, depth + 1)}" for k, v in node.items()]
    elif all(item is None or isinstance(item, (int, float)) for item in node):
        items = [", ".join(json.dumps(v) for v in node[i:i + 16]) for i in range(0, len(node), 16)]
    else:
        items = [pretty(item, depth + 1) for item in node]
    opening, closing = "{}" if isinstance(node, dict) else "[]"
    return opening + "\n" + ",\n".join(pad + item for item in items) + "\n" + " " * depth + closing


def lists(node, path=""):
    if isinstance(node, dict):
        for key, value in node.items():
            yield from lists(value, f"{path}.{key}" if path else key)
    elif isinstance(node, list):
        yield path, node
        for i, item in enumerate(node):
            yield from lists(item, f"{path}[{i}]")


def fit(document, limit=LIMIT):
    """The bytes of the file, at most limit long. What had to go is named in "omitted"."""
    def render():
        return (HEADER + pretty(document) + "\n").encode("utf-8", errors="replace")

    omitted = {}
    while len(data := render()) > limit:
        long = [(len(json.dumps(items)), path, items) for path, items in lists(document)
                if len(items) > 40 and path not in ("omitted", "notCollected")]
        if not long:
            break
        _, path, items = max(long, key=lambda found: found[0])
        # The first entries show how it started and the last how it ended, so the older middle goes.
        # The NVMe error log has the newest first, so there the end goes.
        count = min(len(items) - 40, max(1, len(items) // 4))
        start = len(items) - count if path.endswith("errorLog") else 10
        del items[start:start + count]
        omitted[path] = omitted.get(path, 0) + count
        document["omitted"] = [{"at": at, "entries": n, "rule": "oldestFirst"} for at, n in omitted.items()]
    # Still too long: whole parts go, the least telling first.
    for name in ("pci", "cpuinfo", "sensors", "meminfo", "dmi", "checkup", "drives", "kernelMessages", "condition"):
        if len(data) <= limit:
            break
        document[name] = None
        document.setdefault("omitted", []).append({"at": name, "rule": "tooLarge"})
        data = render()
    return data


def build(session, cancelled=lambda: False):
    return fit(collect(session, cancelled))


OUTPUTS = {"analysis": ("txt", build)}


def rows(text, font, width):
    """Cuts the file into lines of the screen. ui.wrap measures a whole line for every character, too slow here."""
    widths, found = {}, []
    for line in text.splitlines():
        start, used = 0, 0
        for at, char in enumerate(line):
            if char not in widths:
                widths[char] = font.getlength(char)
            used += widths[char]
            if used > width and at > start:
                space = line.rfind(" ", start + 1, at)
                cut = space + 1 if space > 0 else at
                found.append(line[start:cut])
                start, used = cut, sum(widths[c] for c in line[cut:at + 1])
        found.append(line[start:])
    return found


class AnalysisPage(Page):
    def __init__(self, app, session):
        super().__init__(app)
        self.session = session
        self.lines, self.at, self.note = None, 0, ("", "")

    def title(self):
        return self.t("analysis.title")

    def width(self):
        width = self.app.screen.width
        return width - 2 * max(self.app.px(24), (width - self.app.px(960)) // 2)

    def noted(self):
        return [Label(self.t(self.note[0]), 14, self.note[1])] if self.note[0] else []

    def per_screen(self):
        # Header, footer, the line with the position and a note take the rest.
        px = self.app.px
        taken = px(56) + px(64) + px(16) + px(13 * 1.45) + px(2) + px(6) + px(8) + px(6) + sum(
            label.height(self.app, self.width()) + px(6) for label in self.noted())
        return max(5, (self.app.screen.height - taken) // px(12 * 1.45))

    def body(self):
        note = self.noted()
        if self.lines is None:
            return [Label(self.t("analysis.about"))] + [
                Label(self.t("analysis." + name), 14, "dim") for name in ("holds", "hides", "local")] + note
        per = self.per_screen()
        pages = max(1, (len(self.lines) + per - 1) // per)
        # A note makes the pages shorter, so the start is put on a page boundary again.
        self.at -= self.at % per
        return note + [Label(f"{self.at // per + 1} / {pages}", 13, "dim", 2),
                       Label("\n".join(self.lines[self.at:self.at + per]), 12)]

    def buttons(self):
        found = super().buttons()
        if self.lines is None:
            found.append(Button(self.t("analysis.read"), self.read, "read", primary=True))
        else:
            found += [Button(self.t("analysis.previous"), lambda: self.turn(-1), "previous", enabled=self.at > 0),
                      Button(self.t("analysis.next"), lambda: self.turn(1), "next",
                             primary=True, enabled=self.at + self.per_screen() < len(self.lines))]
        return found + [Button(self.t("analysis.save"), self.save, "save", enabled=self.session.identity is not None)]

    def turn(self, by):
        per = self.per_screen()
        self.at = max(0, min((len(self.lines) - 1) // per * per, self.at + by * per))
        self.app.scroll = 0

    def raw(self, event):
        if self.lines is not None and event[0] == "key" and event[1] in ("pageup", "pagedown") and event[3]:
            self.turn(1 if event[1] == "pagedown" else -1)
            return True
        return False

    def measure(self):
        # A file without the measurement would say little, so measure first. It goes on without one.
        if not self.session.condition:
            try:
                self.session.measure()
            except Exception:
                pass

    def job(self, run, done):
        self.note = ("", "")
        self.app.open(JobPage(self.app, self.t("analysis.making"), run, done))

    def read(self):
        def run(progress, cancelled):
            progress(self.t("analysis.making"))
            self.measure()
            data = build(self.session, cancelled)
            # A little narrower than the label, so that it does not break a line again.
            return None if cancelled() else rows(data.decode("utf-8"), self.app.fonts.get(12), self.width() * 0.97)

        def done(lines, problem):
            if problem:
                self.note = ("analysis.failed", "danger")
            elif lines is not None:
                self.lines, self.at = lines, 0

        self.job(run, done)

    def save(self):
        def run(progress, cancelled):
            progress(self.t("analysis.making"))
            self.measure()
            self.session.save()

        def done(result, problem):
            self.note = save_failure(self.session) if problem else ("analysis.saved", "good")

        self.job(run, done)


def page(app, session):
    return AnalysisPage(app, session)
