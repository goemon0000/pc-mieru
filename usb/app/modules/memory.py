"""Checks the free memory with stressapptest, and reads what the kernel's memtest= and EDAC saw.

The output was checked against stressapptest 1.0.11 (Debian 1.0.11-2): the exit code is 1 both for
a mismatch and for a run that did not work, so the lines it prints decide."""
import re

from session import collector

KEY, KIND, AUTO = "memory", "memory", True

SECONDS = 300
# session.command ends a command after 12 s, so the test is a series of short runs. Each run also
# fills the memory before and compares it after these seconds.
RUN_SECONDS = 5
MIN_MB = 64

TEXT = {
    "memory.title": ("メモリ", "Memory"),
    "memory.about": ("空いているメモリに決まった模様を書いて写し、食い違いがないかを約 5 分調べます。"
                     "OS が使っている部分は調べられません。",
                     "Writes patterns to the free memory, copies them and compares, for about 5 minutes. "
                     "The part the system itself uses cannot be checked."),
    "memory.running": ("メモリを調べています", "Checking the memory"),
    "memory.scope": ("調べた範囲", "What was checked"),
    "memory.scopeValue": ("メモリ {total} のうち {tested} を {time}調べました",
                          "{tested} of {total} of memory, for {time}"),
    "memory.minutes": ("{n} 分", "{n} min"),
    "memory.seconds": ("{n} 秒", "{n} s"),
    "memory.rest": ("残りの部分", "The rest"),
    "memory.restValue": ("OS などが使っている部分は調べていません", "Not checked: in use by the system"),
    "memory.mismatches": ("食い違い", "Mismatches"),
    "memory.count": ("{n} 件", "{n}"),
    "memory.boot": ("起動時の検査", "Test at startup"),
    "memory.bootNotRun": ("していません。起動メニューの「Memory test before start」で起動すると行います",
                          "Not done. Start with \"Memory test before start\" in the boot menu to do it"),
    "memory.bootNone": ("異常を検出せず", "No fault found"),
    "memory.bootBad": ("異常を検出（{ranges}合計 {size}）", "Fault found ({ranges}{size} in all)"),
    "memory.ranges": ("{n} か所・", "{n} places, "),
    "memory.ecc": ("検査中の ECC の記録", "ECC reports during the check"),
    "memory.eccValue": ("訂正できた {ce} 件・訂正できない {ue} 件", "{ce} corrected, {ue} not corrected"),
    "memory.reason": ("理由", "Reason"),
    "memory.noTool": ("検査の道具がありません", "The test program is missing"),
    "memory.lowMemory": ("空いているメモリが少なすぎます", "Too little memory is free"),
    "memory.noMemoryInfo": ("メモリの量が読めません", "The amount of memory cannot be read"),
    "memory.commandFailed": ("検査の道具が最後まで動きませんでした", "The test program did not finish"),
    "memory.timeout": ("時間内に終わりませんでした", "The test did not finish in time"),
}


def meminfo(session):
    text = session.read("/proc/meminfo", "")
    return {name: int(number) for name, number in re.findall(r"^(\w+):\s+(\d+)", text, re.M)}


def boot_test(session, info):
    """What memtest=N found before the system started. The kernel adds the line only if it ran."""
    passes, ranges, size = None, None, None
    for word in session.read("/proc/cmdline", "").split():
        match = re.fullmatch(r"memtest(?:=(\d+))?", word)
        if match:
            passes = int(match[1]) if match[1] else 17  # a bare memtest runs every pattern
    try:
        log = session.command(["dmesg"])
    except (collector.Unavailable, OSError, ValueError):
        log = ""
    match = re.search(r"early_memtest: # of tests: (\d+)", log)
    if match:
        passes = int(match[1])
    # Only the number and the size of the ranges are kept, not the addresses.
    found = re.findall(r"bad mem addr (0x[0-9a-f]+) - (0x[0-9a-f]+)", log)
    if found:
        ranges = len(found)
        size = max(1, sum(int(end, 16) - int(start, 16) for start, end in found) // 1024)
    bad = info.get("EarlyMemtestBad")
    if size and not bad:
        bad = size
    if bad == 0:
        ranges = 0
    return {"bootTestPasses": passes, "bootTestBadKb": bad, "bootTestBadRanges": ranges}


def ecc_counts(session):
    """(corrected, uncorrected) since the start, or None on a PC that does not count them."""
    totals = [0, 0]
    controllers = list(session.path("/sys/devices/system/edac/mc").glob("mc[0-9]*"))
    for controller in controllers:
        for at, name in enumerate(("ce_count", "ue_count")):
            try:
                totals[at] += int((controller / name).read_text())
            except (OSError, ValueError):
                return None
    return tuple(totals) if controllers else None


def amount_to_test(info):
    """MB (MiB) for one run, from MemAvailable.

    Left free: 128 MB for this program (a 4K screen is 32 MB a picture), saving to USB and the pages
    of the live system, plus 5 % of the memory for the kernel, which grows with the size of the PC."""
    return info["MemAvailable"] // 1024 - 128 - info["MemTotal"] // 1024 // 20


def outcome(output):
    """(mismatches, MB copied) of one run, or None if it did not test to the end."""
    found = re.search(r"Stats: Found (\d+) hardware incidents", output)
    if not found:
        return None
    mismatches = int(found[1])
    # A run stopped by a signal still says PASS.
    if not mismatches and ("Status: PASS" not in output or "User exiting early" in output):
        return None
    copied = re.search(r"Stats: Completed: ([\d.]+)M in", output)
    return mismatches, float(copied[1]) if copied else 0


def run(session, t, progress, cancelled):
    start = session.clock()
    info = meminfo(session)
    boot = boot_test(session, info)
    before = ecc_counts(session)
    size = amount_to_test(info) if "MemTotal" in info and "MemAvailable" in info else None
    cpus = len(list(session.path("/sys/devices/system/cpu").glob("cpu[0-9]*"))) or 1
    runs, timeouts, mismatches, copied, tested, threads = 0, 0, 0, 0, None, None
    stopped, problem = False, None
    if size is None:
        problem = ("error", "noMemoryInfo")
    elif size < MIN_MB:
        problem = ("unsupported", "lowMemory")
    while not problem and not mismatches and session.clock() - start < SECONDS:
        if cancelled():
            stopped = True
            break
        progress(t("memory.running"), min((session.clock() - start) / SECONDS, 1))
        count = max(1, min(cpus, size // 16))
        try:
            output = session.command(["stressapptest", "-W", "-s", str(RUN_SECONDS), "-M", str(size), "-m", str(count)],
                                     lambda code: code in (0, 1))
            result = outcome(output)
        except collector.Unavailable as exc:
            if exc.status == "timeout":
                # Too much memory to fill and compare in the time of one command: take less.
                timeouts += 1
                size //= 2
                if size < MIN_MB:
                    problem = ("error", "timeout")
                continue
            problem = ("unsupported", "noTool") if exc.status == "gone" else ("error", "commandFailed")
            break
        except (OSError, ValueError):
            result = None
        if not result:
            problem = ("error", "commandFailed")
            break
        runs += 1
        mismatches += result[0]
        copied += result[1]
        tested, threads = size if tested is None else min(tested, size), count

    after = ecc_counts(session)
    corrected = uncorrected = None
    if before and after:
        corrected, uncorrected = (max(0, b - a) for a, b in zip(before, after))
    reason = None
    # A fault that was found stays found, however the rest of the check ended.
    if mismatches or boot["bootTestBadKb"] or boot["bootTestBadRanges"] or uncorrected:
        status = "failed"
    elif stopped:
        status = "cancelled"
    elif problem:
        status, reason = problem
    else:
        status = "attention" if corrected else "passed"
    total = info["MemTotal"] // 1024 if "MemTotal" in info else None
    record = {
        "status": status, "seconds": round(session.clock() - start), "tool": "stressapptest",
        "totalMb": total, "availableMb": info["MemAvailable"] // 1024 if "MemAvailable" in info else None,
        "testedMb": tested, "testedPercent": round(tested * 100 / total, 1) if tested and total else None,
        "requestedSeconds": SECONDS, "testSeconds": runs * RUN_SECONDS, "runs": runs, "timedOutRuns": timeouts,
        "threads": threads, "copiedMb": round(copied) if runs else None, "mismatches": mismatches if runs else None,
        "eccCorrected": corrected, "eccUncorrected": uncorrected, **boot}
    if reason:
        record["reason"] = reason
    return record


def size_text(mb):
    return f"{mb / 1024:.1f} GB" if mb >= 1024 else f"{mb} MB"


def lines(record, t):
    rows = []
    if record["testedMb"]:
        seconds = record["seconds"]
        time = t("memory.minutes", n=round(seconds / 60)) if seconds >= 60 else t("memory.seconds", n=seconds)
        rows.append((t("memory.scope"), t("memory.scopeValue", total=size_text(record["totalMb"]),
                                          tested=size_text(record["testedMb"]), time=time), ""))
        rows.append((t("memory.rest"), t("memory.restValue"), "dim"))
        rows.append((t("memory.mismatches"), t("memory.count", n=record["mismatches"]),
                     "danger" if record["mismatches"] else ""))
    bad, ranges = record["bootTestBadKb"], record["bootTestBadRanges"]
    if bad or ranges:
        size = f"{bad} kB" if bad < 1024 else size_text(bad // 1024)
        rows.append((t("memory.boot"), t("memory.bootBad", size=size,
                                         ranges=t("memory.ranges", n=ranges) if ranges else ""), "danger"))
    elif bad == 0:
        rows.append((t("memory.boot"), t("memory.bootNone"), ""))
    else:
        rows.append((t("memory.boot"), t("memory.bootNotRun"), "dim"))
    if record["eccCorrected"] is not None:
        tone = "danger" if record["eccUncorrected"] else "warning" if record["eccCorrected"] else ""
        rows.append((t("memory.ecc"), t("memory.eccValue", ce=record["eccCorrected"], ue=record["eccUncorrected"]), tone))
    if record.get("reason"):
        rows.append((t("memory.reason"), t("memory." + record["reason"]), "dim"))
    return rows
