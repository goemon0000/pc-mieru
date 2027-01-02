"""Which of the minimum requirements of Windows 11 this PC meets. Reads only."""
# Requirements checked 2026-12-24: learn.microsoft.com/en-us/windows/whats-new/windows-11-requirements
# (SSE4.2 and POPCNT: .../windows-server/virtualization/hyper-v/supported-windows-guest-operating-systems-for-hyper-v-on-windows)

# No KIND: not meeting the requirements is not a fault, and PCMieru for Windows would call it a system warning.
KEY, KIND, AUTO, GROUP = "windows", None, True, "check"

GIB = 1024**3
# Sizes of drives are decimal, and a drive sold as 64 GB (eMMC) can report a little less.
DRIVE_BYTES, DRIVE_EDGE_BYTES = 64 * 10**9, 61 * 10**9
ITEMS = ("cpu", "cpuList", "memory", "storage", "uefi", "secureBoot", "tpm", "instructions")
TONE = {"met": "", "unmet": "warning", "unknown": "dim"}

TEXT = {
    "windows.title": ("Windows 11 の要件", "Windows 11 requirements"),
    "windows.passed": ("読めた項目は満たす（対応 CPU は未確認）", "Met where read (CPU list not checked)"),
    "windows.about": ("Windows 11 の最小要件のうち、この道具で読める項目を調べます。Windows 11 が動くと約束するものではありません。",
                      "Checks the minimum requirements of Windows 11 that this tool can read. "
                      "It does not promise that Windows 11 will run."),
    "windows.reading": ("この PC の情報を読んでいます", "Reading this PC"),
    "windows.cpu": ("CPU（64 ビット・2 コア・1 GHz 以上）", "CPU (64-bit, 2 cores, 1 GHz or more)"),
    "windows.cpuList": ("対応 CPU の一覧は Microsoft で確認", "Check Microsoft's list of supported CPUs"),
    "windows.memory": ("メモリ 4 GB 以上", "Memory 4 GB or more"),
    "windows.storage": ("ドライブ 64 GB 以上", "Drive 64 GB or more"),
    "windows.uefi": ("UEFI で起動している", "Started with UEFI"),
    "windows.secureBoot": ("セキュアブートに対応", "Secure Boot capable"),
    "windows.tpm": ("TPM 2.0", "TPM 2.0"),
    "windows.instructions": ("SSE4.2 と POPCNT", "SSE4.2 and POPCNT"),
    "windows.met": ("満たす", "Met"),
    "windows.unmet": ("満たさない", "Not met"),
    "windows.unknown": ("分からない", "Unknown"),
    "windows.byTool": ("この道具では分からない", "This tool cannot tell"),
    "windows.noTpm": ("分からない（BIOS の設定で切れている場合があります）", "Unknown (it may be turned off in the BIOS)"),
    "windows.legacy": ("分からない（今回は UEFI で起動していません）", "Unknown (not started with UEFI this time)"),
    "windows.enabled": ("満たす（今は有効）", "Met (on now)"),
    "windows.disabled": ("満たす（今は無効）", "Met (off now)"),
    "windows.overall": ("まとめ", "Summary"),
    "windows.someUnmet": ("満たさない項目があります", "Some requirements are not met"),
    "windows.someUnknown": ("分からない項目があります", "Some requirements are unknown"),
    "windows.noneUnmet": ("読めた項目は要件を満たしています（全部の要件ではありません）",
                          "What could be read meets the requirements (not all requirements)"),
    "windows.notChecked": ("グラフィックと画面の要件", "Graphics and display requirements"),
    "windows.notCheckedValue": ("調べていません", "Not checked"),
    "windows.key": ("BIOS 内の Windows のプロダクトキー", "Windows product key in the BIOS"),
    "windows.keyYes": ("あります（中身は読みません）", "Present (not read)"),
    "windows.keyNo": ("ありません", "Not present"),
    "windows.nextUefi": ("結果を保存し、設定は変えずに一時起動メニューで USB の UEFI 項目があれば選んでください。",
                         "Save results and choose UEFI USB if listed in the one-time boot menu, without changing "
                         "settings."),
    "windows.nextTpm": ("設定を変えずに、BIOS で TPM、PTT、fTPM の表示を探してください。",
                        "Look for TPM, PTT or fTPM in the BIOS without changing any settings."),
}


def known(field):
    return field["value"] if field["status"] == "ok" else None


def verdict(*conditions):
    """Each condition is True, False or None for not known."""
    if False in conditions:
        return "unmet"
    return "unknown" if None in conditions else "met"


def at_least(number, limit):
    return None if number is None else number >= limit


def cpu_flags(session):
    for line in session.read("/proc/cpuinfo", "").splitlines():
        name, _, value = line.partition(":")
        if name.strip() == "flags":
            return set(value.split())
    return None


def drive(condition):
    """The largest internal drive, and the verdict for all of them."""
    drives = known(condition["storage"]) or []
    sizes = [known(d["capacityBytes"]) for d in drives]
    largest = max((s for s in sizes if s is not None), default=None)
    if largest is not None and largest >= DRIVE_BYTES:
        return largest, "met"
    if not sizes or None in sizes or largest >= DRIVE_EDGE_BYTES:
        return largest, "unknown"
    return largest, "unmet"


def secure_boot(session, condition, uefi):
    """Whether the firmware can do it, and whether it is on. Windows 11 asks only for the first."""
    if not uefi:
        return "unknown", None
    enabled = known(condition["system"]["secureBoot"])
    if enabled is not None:
        return "met", enabled
    # Other variables but no SecureBoot: the firmware has none. No variables at all: they were not readable.
    variables = session.path("/sys/firmware/efi/efivars")
    others = list(variables.glob("*")) if variables.is_dir() else []
    missing = others and not any(v.name.startswith("SecureBoot-") for v in others)
    return "unmet" if missing else "unknown", None


def run(session, t, progress, cancelled):
    start = session.clock()
    stopped = lambda: {"status": "cancelled", "seconds": int(session.clock() - start)}
    if cancelled():
        return stopped()
    progress(t("windows.reading"))
    condition = session.condition or session.measure()
    if cancelled():
        return stopped()
    cpu, flags = condition["cpu"], cpu_flags(session)
    cores, mhz = known(cpu["cores"]), known(cpu["maxClockMhz"])
    bits64 = None if flags is None else "lm" in flags
    sse42 = None if flags is None else "sse4_2" in flags
    popcnt = None if flags is None else "popcnt" in flags
    memory = known(condition["memory"]["totalBytes"])
    largest, storage = drive(condition)
    firmware = session.path("/sys/firmware")
    uefi = (firmware / "efi").is_dir() if firmware.is_dir() else None
    secure, enabled = secure_boot(session, condition, uefi)
    tpm = known(condition["system"]["tpmVersion"])
    items = {"cpu": verdict(bits64, at_least(cores, 2), at_least(mhz, 1000)),
             "cpuList": "unknown",
             "memory": verdict(at_least(memory, 4 * GIB)),
             "storage": storage,
             "uefi": "met" if uefi else "unknown",
             "secureBoot": secure,
             "tpm": {"2.0": "met", "1.2": "unmet"}.get(tpm, "unknown"),
             "instructions": verdict(sse42, popcnt)}
    # Only whether the table exists. It holds the product key, so it is never opened.
    tables = session.path("/sys/firmware/acpi/tables")
    key = (tables / "MSDM").exists() if tables.is_dir() else None
    record = {"status": "passed", "seconds": int(session.clock() - start), "items": items,
              "cpu64Bit": bits64, "cpuCores": cores, "cpuMaxMhz": mhz, "memoryBytes": memory,
              "largestDriveBytes": largest, "uefiBoot": uefi, "secureBootEnabled": enabled, "tpmVersion": tpm,
              "sse42": sse42, "popcnt": popcnt, "windowsKeyInFirmware": key}
    if "unmet" in items.values():
        record["status"] = "attention"
    elif any(v == "unknown" for k, v in items.items() if k != "cpuList"):
        # "No fault found" would claim more than was read.
        record.update(status="unsupported", reason="notAllRead")
    return record


WORDS = {"passed": "windows.passed"}  # whether Microsoft lists the CPU is never known here


def after(record):
    keys = ["windows.nextUefi"] if record.get("uefiBoot") is False else []
    if record.get("items", {}).get("tpm") == "unknown":
        keys.append("windows.nextTpm")
    return keys


def lines(record, t):
    if "items" not in record:
        return []
    items = record["items"]
    summary = ("someUnmet", "warning") if record["status"] == "attention" else (
        ("someUnknown", "dim") if record["status"] == "unsupported" else ("noneUnmet", ""))
    rows = [(t("windows.overall"), t("windows." + summary[0]), summary[1])]
    for item in ITEMS:
        state = items[item]
        word = state
        if item == "cpuList":
            word = "byTool"
        elif item == "tpm" and record["tpmVersion"] is None:
            word = "noTpm"
        elif item in ("uefi", "secureBoot") and record["uefiBoot"] is False:
            word = "legacy"
        elif item == "secureBoot" and record["secureBootEnabled"] is not None:
            word = "enabled" if record["secureBootEnabled"] else "disabled"
        rows.append((t("windows." + item), t("windows." + word), TONE[state]))
    rows.append((t("windows.notChecked"), t("windows.notCheckedValue"), "dim"))
    key = record["windowsKeyInFirmware"]
    rows.append((t("windows.key"), t("windows.unknown" if key is None else "windows.keyYes" if key else "windows.keyNo"), ""))
    return rows
