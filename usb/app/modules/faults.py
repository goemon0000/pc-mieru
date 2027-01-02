"""Counts the hardware errors the kernel has logged since this start, and looks for traces of earlier crashes.

Only counts are kept: a kernel line can carry a serial number or an address. The message forms are those of Linux 6.12."""
import re

from session import collector

KEY, KIND, AUTO = "faults", "system", True

# name of the count -> (tone and verdict, Japanese, English, Japanese note, English note)
# "danger" makes the check fail, "warning" asks for attention, "dim" is only shown.
CATEGORIES = {
    "machineUncorrected": ("danger", "直せなかった CPU・基板の誤り", "Uncorrected CPU or board errors",
                           "CPU や基板の回路が、直せない誤りを知らせたときに出ます。電源や熱が原因の場合もあります。",
                           "The CPU or board reported an error it could not correct. Power or heat can also cause this."),
    "memoryUncorrected": ("danger", "直せなかったメモリの誤り", "Uncorrected memory errors",
                          "メモリの内容が壊れていて、直せなかったときに出ます。",
                          "Memory contents were damaged and could not be corrected."),
    "pcieUncorrected": ("danger", "直せなかった PCIe の通信の誤り", "Uncorrected PCIe errors",
                        "基板と部品（ドライブ、画面の部品、無線など）の間の通信が失敗したときに出ます。",
                        "A transfer between the board and a part (drive, graphics, wireless and so on) failed."),
    "mediumErrors": ("danger", "ドライブが読めなかった場所", "Places a drive could not read",
                     "ドライブが、保存された内容を読み出せなかったときに出ます。",
                     "A drive could not read back stored data."),
    "machineCorrected": ("warning", "自動で直った CPU・基板の誤り", "Corrected CPU or board errors",
                         "誤りは直されました。何度も出る場合は注意が必要です。",
                         "The error was corrected. Many of them are worth attention."),
    "machineOther": ("warning", "そのほかのハードウェアの知らせ", "Other hardware error reports",
                     "機械が誤りを記録した印です。種類はこの画面では分かりません。前の起動の分が含まれることもあります。",
                     "The machine logged an error of a kind not shown here. It can date from an earlier start."),
    "memoryCorrected": ("warning", "自動で直ったメモリの誤り", "Corrected memory errors",
                        "ECC などで直せたメモリの誤りです。", "Memory errors that ECC or the like corrected."),
    "pcieCorrected": ("warning", "自動で直った PCIe の通信の誤り", "Corrected PCIe errors",
                      "やり直しで直った通信の誤りです。省電力の設定で出る機種もあります。",
                      "Transfers that worked after a retry. Power saving causes this on some PCs."),
    "nvmeTimeouts": ("warning", "NVMe の応答の時間切れ", "NVMe time-outs",
                     "NVMe ドライブが時間内に返事をしなかったときに出ます。",
                     "An NVMe drive did not answer in time."),
    "nvmeResets": ("warning", "NVMe のやり直し（リセット）", "NVMe resets",
                   "NVMe ドライブが止まったように見えて、初期化し直したときに出ます。",
                   "An NVMe drive seemed to stop and was started again."),
    "nvmeErrors": ("warning", "NVMe の命令の失敗", "Failed NVMe commands",
                   "読み書きなどの命令をドライブが失敗と返したときに出ます。",
                   "The drive answered a read, write or other command with an error."),
    "ataErrors": ("warning", "SATA ドライブの通信の誤り", "SATA drive errors",
                  "SATA のドライブ、ケーブル、接続口のどこかでやり取りが失敗したときに出ます。",
                  "An exchange failed somewhere between the SATA drive, its cable and the port."),
    "ataSlowdowns": ("warning", "SATA の通信速度を下げた", "SATA link slowed down",
                     "誤りが続いたため、通信を遅くしたときに出ます。接続やケーブルを確かめる手がかりです。",
                     "The link was slowed after errors. A hint to check the connection or cable."),
    "ioErrors": ("warning", "内蔵などのドライブの読み書きの失敗", "Read or write errors on drives",
                 "起動 USB 以外のドライブで、読み書きが失敗したときに出ます。",
                 "A read or write failed on a drive other than the start USB."),
    "overheat": ("warning", "熱による速度の制限・停止の知らせ", "Heat warnings",
                 "温度が限界に近づいたときに出ます。冷却口やファンを確かめてください。",
                 "The temperature came near its limit. Check the vents and fans."),
    "usbErrors": ("warning", "USB 機器の認識の失敗", "USB devices that failed to start",
                  "USB の機器、接続口、内蔵の USB 部品がうまく認識できないときに出ます。",
                  "A USB device, port or built-in USB part did not start."),
    "bootUsbErrors": ("dim", "起動 USB の読み書きの失敗", "Errors on the start USB",
                      "この道具を入れた USB メモリか、差した接続口の問題で出ます。",
                      "Caused by the USB stick of this tool, or the port it is in."),
    "firmwareMissing": ("dim", "読み込めなかったファームウェア", "Firmware that did not load",
                        "この USB に入っていないファームウェアがあると出ます。機械の故障とは限りません。",
                        "Appears when this USB does not carry a firmware file. Not necessarily a fault."),
    "acpiErrors": ("dim", "ACPI の記述の誤り", "ACPI errors",
                   "多くの PC で普通に出るため、判定には使いません。",
                   "Common on many PCs, so it does not count."),
}

TEXT = {
    "faults.title": ("機械の誤りの記録", "Hardware error log"),
    "faults.about": ("この USB で起動してからカーネルが記録した機械の誤りを数え、前の起動の異常の跡を探します。読むだけです。",
                     "Counts the hardware errors logged since this start and looks for traces of earlier crashes. Only reads."),
    "faults.nextAgain": ("今回の起動の記録を確認できないため、再起動せずにこの検査をもう一度試してください。",
                         "The current boot log was unavailable, so retry this check without restarting."),
    "faults.reading": ("記録を読んでいます", "Reading the log"),
    "faults.count": ("{n} 件", "{n}"),
    "faults.scope": ("調べた範囲", "What was looked at"),
    "faults.scopeFull": ("今回の起動の記録（起動の最初から）", "The log of this start, from the beginning"),
    "faults.scopePart": ("今回の起動の記録の一部（古い部分は残っていません）", "Part of the log of this start; the oldest lines are gone"),
    "faults.none": ("今回の起動の記録に、下の種類の誤りは見つかりませんでした。起きたり起きなかったりする不調は分かりません。",
                    "No errors of the counted kinds in the log of this start. Faults that come and go may not show."),
    "faults.crash": ("前に異常終了した記録が残っています", "A record of an earlier crash"),
    "faults.crashNote": ("Linux が以前に異常停止したときの記録です。いつの物かは分かりません。",
                         "Left by an earlier Linux crash. It does not say when."),
    "faults.bert": ("前の起動の機械の誤りの記録", "Hardware errors of an earlier start"),
    "faults.bertNote": ("ファームウェアが、前回の起動中の機械の誤りを引き継いだ物です。",
                        "The firmware handed over errors from before this start."),
    "faults.unreadable": ("カーネルの記録を読めませんでした。", "The kernel log could not be read."),
    **{f"faults.{name}": (ja, en) for name, (_, ja, en, _, _) in CATEGORIES.items()},
    **{f"faults.{name}Note": (ja, en) for name, (_, _, _, ja, en) in CATEGORIES.items()},
}

NOTIFY = re.compile(r"nvme nvme\d+: ")
BLOCK = re.compile(r"(critical medium|critical target|recoverable transport|device offline|protection|timeout|I/O) error, "
                   r"dev ([\w-]+), sector ")
BUFFER = re.compile(r"Buffer I/O error on dev ([\w-]+),")
PATTERNS = (
    ("pcieUncorrected", re.compile(r"PCIe Bus Error: severity=Uncorr")),
    ("pcieCorrected", re.compile(r"PCIe Bus Error: severity=Correct")),
    ("memoryUncorrected", re.compile(r"Uncorrected hardware memory error|Memory failure: (0x)?[0-9a-f]+: recovery action")),
    ("nvmeErrors", re.compile(r"\bnvme\d+(c\d+)?n\d+: .*\(sct 0x")),
    ("ataSlowdowns", re.compile(r"\bata[\d.]+: limiting SATA link speed")),
    ("ataErrors", re.compile(r"\bata[\d.]+: (exception Emask|softreset failed|SRST failed|reset failed|"
                             r"failed to resume link)")),
    ("overheat", re.compile(r"temperature is above threshold|critical temperature reached")),
    ("usbErrors", re.compile(r"device descriptor read/\w+, error|device not accepting address|"
                             r"unable to enumerate USB device|Cannot enable\. Maybe the USB cable|over-current condition")),
    ("firmwareMissing", re.compile(r"Direct firmware load for .* failed|firmware: failed to load|"
                                   r"loading \S+ failed with error")),
    ("acpiErrors", re.compile(r"ACPI (BIOS )?Error")),
)


def count(text, boot_disk):
    """The counts of one dmesg output, and the number of error records of an earlier start in it."""
    counts, previous, other, in_bert = dict.fromkeys(CATEGORIES, 0), 0, 0, False
    boot = re.compile(re.escape(boot_disk) + r"(p?\d+)?") if boot_disk else None
    for line in text.splitlines():
        line = re.sub(r"^\s*\[\s*\d+\.\d+\]\s?", "", line)
        if "BERT: Error records from previous boot" in line:
            in_bert = True
        elif "BERT: Total records found" in line:
            in_bert = False
        elif "Hardware Error]" in line:
            # One event takes many lines. Count only the line that says how bad it is.
            severity = re.search(r"event severity: (\w+)", line)
            status = re.search(r"Machine Check.*Bank \d+: ([0-9a-fA-F]{1,16})", line)
            amd = re.search(r"MC\d+_STATUS\[[^|]*\|([^|]*)\|", line)
            if in_bert:
                previous += bool(severity)
            elif severity:
                if severity[1] in ("fatal", "recoverable"):
                    counts["machineUncorrected"] += 1
                elif severity[1] == "corrected":
                    counts["machineCorrected"] += 1
                else:
                    other += 1
            elif status or amd:
                # Bit 61 of MCi_STATUS says "uncorrected".
                bad = int(status[1], 16) >> 61 & 1 if status else amd[1] == "UE"
                counts["machineUncorrected" if bad else "machineCorrected"] += 1
            elif "Machine check events logged" in line:
                other += 1
        elif match := re.search(r"EDAC MC\d+: (\d+) (CE|UE) ", line):
            counts["memoryUncorrected" if match[2] == "UE" else "memoryCorrected"] += int(match[1])
        elif match := BLOCK.search(line) or BUFFER.search(line):
            device = match[match.lastindex]
            if re.match(r"(sr|fd|loop|ram|zram|nbd)\d", device):
                continue
            if boot and boot.fullmatch(device):
                counts["bootUsbErrors"] += 1
            elif match.re is BLOCK and match[1] == "critical medium":
                counts["mediumErrors"] += 1
            else:
                counts["ioErrors"] += 1
        elif NOTIFY.search(line):
            if re.search(r"QID \d+ timeout", line):
                counts["nvmeTimeouts"] += 1
            if re.search(r"timeout, reset controller|controller is down; will reset|Device not ready; aborting reset|"
                         r"resetting controller due to|Disabling device after reset failure", line):
                counts["nvmeResets"] += 1
        else:
            for name, pattern in PATTERNS:
                if pattern.search(line):
                    counts[name] += 1
                    break
    # "events logged" goes with a decoded line when there is one. Alone, it still says that something happened.
    if other and not (counts["machineCorrected"] or counts["machineUncorrected"]):
        counts["machineOther"] = other
    return counts, previous


def crash_records(session):
    """Kernel logs saved by a crash. systemd moves them from the first place to the second while starting."""
    found = 0
    for place in ("/sys/fs/pstore", "/var/lib/systemd/pstore"):
        try:
            found += sum(1 for p in session.path(place).rglob("dmesg*") if p.is_file())
        except OSError:
            pass
    return found


def run(session, t, progress, cancelled):
    start = session.clock()

    def done(status, **values):
        return {"status": status, "seconds": int(session.clock() - start), **values}

    if cancelled():
        return done("cancelled")
    progress(t("faults.reading"), None)
    try:
        text = session.command(["dmesg"], binary=True).decode("utf-8", errors="replace")
    except collector.Unavailable as exc:
        if exc.status == "unsupported":
            return done("unsupported", reason="noCommand")
        return done("error", reason="commandFailed")
    if not text.strip():
        return done("error", reason="emptyLog")
    counts, previous = count(text, session.boot_disk)
    crashes = crash_records(session)
    bad = any(counts[name] for name, category in CATEGORIES.items() if category[0] == "danger")
    worth = previous or crashes or any(counts[name] for name, category in CATEGORIES.items() if category[0] == "warning")
    return done("failed" if bad else "attention" if worth else "passed", counts=counts,
                fromStart="Linux version" in text.split("\n", 1)[0],
                previousBootErrorRecords=previous, crashRecords=crashes,
                bertTable=session.path("/sys/firmware/acpi/tables/BERT").exists())


def after(record):
    return ["faults.nextAgain"] if record.get("reason") in ("commandFailed", "emptyLog") else []


def lines(record, t):
    if "counts" not in record:
        return [(t("faults.unreadable"), "", "")] if record["status"] != "cancelled" else []
    rows = [(t("faults.scope"), t("faults.scopeFull" if record["fromStart"] else "faults.scopePart"), "")]
    if record["status"] == "passed":
        rows.append((t("faults.none"), "", ""))
    for name, category in CATEGORIES.items():
        if record["counts"][name]:
            tone = category[0]
            rows.append((t("faults." + name), t("faults.count", n=record["counts"][name]), tone))
            rows.append((t(f"faults.{name}Note"), "", "dim"))
    for name, key in (("crash", "crashRecords"), ("bert", "previousBootErrorRecords")):
        if record[key]:
            rows.append((t("faults." + name), t("faults.count", n=record[key]), "warning"))
            rows.append((t(f"faults.{name}Note"), "", "dim"))
    return rows
