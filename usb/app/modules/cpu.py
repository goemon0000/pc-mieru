"""CPU check: idle temperature, checked calculations on every logical CPU, then cooling.

The same file is the worker process. It imports only the standard library, so a worker stays small.
"""
import hashlib
import math
import os
import subprocess
import sys
import threading
import time
import zlib

KEY, KIND, AUTO = "cpu", "cpu", True

IDLE_SECONDS, LOAD_SECONDS, COOL_SECONDS = 20, 150, 30
QUIET_SECONDS = IDLE_SECONDS + 1  # a check beside this one starts after the temperature at rest was measured
STOP_SECONDS = 5  # a worker that does not end by then is killed
# Stop this far below the critical temperature. Laptops often run close to it, so the margin is small.
MARGIN_CELSIUS, DEFAULT_CRITICAL = 3, 100
# Average clock at the start of the load against the end. Turbo ending is normal, so only a large drop counts.
SKIP_SAMPLES, EARLY_SAMPLES, LATE_SAMPLES, SLOWDOWN_PERCENT = 2, 10, 30, 30
# The charge left is read rarely, because some PCs answer slowly. A smaller loss is the grain of the reading.
CHARGE_EVERY, CHARGE_SECONDS, DRAIN_MICROWATT_HOURS = 10, 60, 150_000
CHARGE_WAIT = 0.2  # the temperature is not watched for this long at most while the battery answers
WORKER_KB = 32 * 1024  # generous memory for one worker; a PC with little memory gets fewer of them
# SIGILL, SIGABRT, SIGBUS, SIGFPE, SIGSEGV on Linux. SIGKILL is not here: that is how memory running out looks.
FAULT_SIGNALS = (4, 6, 7, 8, 11)
CPU_HWMON = ("coretemp", "k10temp", "zenpower")
CPU_ZONES = ("x86_pkg_temp", "cpu-thermal", "cpu_thermal", "TCPU")

TEXT = {
    "cpu.title": ("CPU の検査", "CPU check"),
    "cpu.about": ("約 3 分。CPU に計算をさせて答えを確かめながら、温度と速さを測ります。",
                  "About 3 minutes. Keeps the CPU busy, checks every answer, and watches temperature and speed."),
    "cpu.idle": ("何もしていない時の温度を測っています", "Measuring the temperature at rest"),
    "cpu.load": ("計算をさせて、答えを確かめています", "Calculating and checking the answers"),
    "cpu.cool": ("冷める様子を測っています", "Watching it cool down"),
    "cpu.degrees": ("{celsius} ℃", "{celsius} °C"),
    "cpu.math": ("計算の答え合わせ", "Answers checked"),
    "cpu.same": ("{rounds} 回、違いなし", "{rounds} rounds, no difference"),
    "cpu.wrong": ("違いが {count} 回", "{count} wrong answers"),
    "cpu.none": ("計算していません", "Nothing was calculated"),
    "cpu.where": ("違いが出た CPU", "CPUs with wrong answers"),
    "cpu.one": ("CPU {cpu}: {count} 回", "CPU {cpu}: {count}"),
    "cpu.crash": ("途中で異常終了", "Ended abnormally"),
    "cpu.temperature": ("温度（待機 / 最高 / 冷却後）", "Temperature (rest / highest / after)"),
    "cpu.noSensor": ("温度は測れません", "Temperature cannot be read"),
    "cpu.hot": ("温度", "Heat"),
    "cpu.tooHot": ("温度が上限に近づいたので、途中で止めました",
                   "Stopped early because the temperature came close to the limit"),
    "cpu.speed": ("速さ（はじめ → おわり）", "Speed (start → end)"),
    "cpu.slow": ("速度の低下", "Slowing down"),
    "cpu.slowdown": ("計算の途中で約 {percent}% 下がりました。ノートパソコンではよくある事です",
                     "About {percent}% slower later on. This is common in laptops"),
    "cpu.throttled": ("熱を抑えるために速度を下げた記録があります。ノートパソコンではよくある事です",
                      "The CPU slowed itself to limit heat. This is common in laptops"),
    "cpu.fan": ("ファン（最高）", "Fan (highest)"),
    "cpu.rpm": ("毎分 {rpm} 回転", "{rpm} RPM"),
    "cpu.conditions": ("調べた条件", "Conditions"),
    "cpu.ran": ("{workers} / {threads} スレッドで {seconds} 秒", "{workers} of {threads} threads for {seconds} s"),
    "cpu.ac": ("電源アダプター", "Power adapter"),
    "cpu.acYes": ("接続", "Connected"),
    "cpu.acNo": ("接続していません", "Not connected"),
    "cpu.supply": ("電源の余力", "Power supply"),
    "cpu.drain": ("電源につないだままで、計算中に電池が {wh} Wh 減りました。アダプターの出力が足りない時のほか、"
                  "電池も一緒に使う機種や、充電を控える設定でも起こります。アダプターの W 数を、この機種の指定と比べてください",
                  "The battery lost {wh} Wh during the load although the PC was plugged in. The adapter may be too weak, "
                  "but some PCs also use the battery by design or are set to limit charging. Compare the watts of the adapter with what this model needs"),
    "cpu.unclear": ("計算中に電池の残量が {wh} Wh 下がりましたが、続けて減ったのかは判定できません",
                    "The battery reading fell by {wh} Wh during the load, but it is not clear if it kept falling"),
    "cpu.kept": ("計算中も、電池の目立つ減りはありません", "No clear battery loss during the load"),
    "cpu.nextStopped": ("計算を完了できなかったため、通風口をふさいでいないか確認してから一度だけ再試行してください。",
                        "The CPU test stopped early, so check that the vents are clear before trying once more."),
    "cpu.nextCooling": ("ほかの異常も出ているため、再試行せずに通風口と充電器のつながりを確認してください。",
                        "Other problems showed up too, so do not repeat the test; check the vents and the charger."),
    "cpu.nextSensor": ("温度を測れないため、通風口の周りを確認し、使える OS があれば温度表示を試してください。",
                       "Temperature is unavailable, so check the vents and try a temperature monitor if an OS is "
                       "available."),
    "cpu.nextCharger": ("電池の減り方を確かめるには、充電器をつないだまま CPU 検査をもう一度行ってください。",
                        "To recheck battery drain, repeat the CPU test with the charger connected throughout."),
}

# Made once: pseudo-random, so zlib has to work, and the same on every PC.
_DATA = hashlib.shake_256(b"pcmieru").digest(32 * 1024)


def work():
    """One round of different kinds of calculation. The same machine must always give the same answer."""
    result = hashlib.sha256()
    block = _DATA * 4
    result.update(hashlib.sha512(block).digest() + hashlib.blake2b(block).digest())
    packed = zlib.compress(block, 6)
    result.update(packed + zlib.decompress(packed) + zlib.crc32(block).to_bytes(4, "little"))
    a, b = int.from_bytes(_DATA[:2048], "little"), int.from_bytes(_DATA[2048:3072], "little") | 1
    quotient, rest = divmod(a * a * a, b)
    result.update(quotient.to_bytes(8192, "little") + rest.to_bytes(1024, "little")
                  + pow(a, 65537, b).to_bytes(1024, "little"))
    x, total = 1.0, 0.0
    for i in range(1, 20001):
        x = math.sqrt(x * x + i) / 1.0000001
        total += x / i
    result.update(f"{x.hex()} {total.hex()}".encode())
    return result.hexdigest()


def worker(cpu, expected, seconds, out=sys.stdout):
    """Repeats work() until stdin closes, so a worker also ends when the program that started it is gone."""
    try:
        os.nice(10)  # The screen runs on the same PC.
    except (AttributeError, OSError):
        pass
    try:
        os.sched_setaffinity(0, {cpu})
    except (AttributeError, OSError):
        print("unpinned", file=out, flush=True)
    stop = threading.Event()

    def watch():
        try:
            os.read(0, 1)
        finally:
            stop.set()

    threading.Thread(target=watch, daemon=True).start()
    rounds = wrong = 0
    end = time.monotonic() + seconds
    while True:
        try:
            same = work() == expected
        except MemoryError:
            raise
        except Exception:  # For example data that no longer unpacks.
            same = False
        rounds += 1
        if not same:
            wrong += 1
            if wrong <= 100:  # Kept even if this process dies later; few enough to never fill the pipe.
                print("wrong", file=out, flush=True)
        if stop.is_set() or time.monotonic() >= end:
            break
    print("done", rounds, wrong, file=out, flush=True)


def spawn(cpu, expected, seconds):
    return subprocess.Popen(
        [sys.executable, "-I", "-S", "-B", os.path.abspath(__file__), str(cpu), expected, str(seconds)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)


def stop(workers):
    """Ends every worker and returns what each one reported."""
    for _, process in workers:
        try:
            process.stdin.close()
        except OSError:
            pass
        process.stdin = None  # communicate() must not touch the closed pipe
    deadline, results = time.monotonic() + STOP_SECONDS, []
    for cpu, process in workers:
        killed = False
        try:
            output = process.communicate(timeout=max(0, deadline - time.monotonic()))[0]
        except subprocess.TimeoutExpired:
            killed = True
            process.kill()
            output = process.communicate()[0]
        lines = output.decode("ascii", errors="replace").split("\n")
        done = next((line.split() for line in lines if line.startswith("done ")), None)
        result = {"cpu": cpu, "rounds": 0, "wrong": sum(line.strip() == "wrong" for line in lines),
                  "pinned": not any(line.strip() == "unpinned" for line in lines), "signal": None, "broken": False}
        if done:
            result["rounds"], result["wrong"] = int(done[1]), int(done[2])
        if not killed and process.returncode < 0 and -process.returncode in FAULT_SIGNALS:
            result["signal"] = -process.returncode
        elif killed or process.returncode or not done:
            result["broken"] = True
        results.append(result)
    return results


def logical_cpus():
    try:
        return sorted(os.sched_getaffinity(0))
    except AttributeError:
        return list(range(os.cpu_count() or 1))


def number(session, path, low, high):
    """A value of a sysfs file, or None when it is missing or makes no sense."""
    try:
        value = int(session.read(path, ""))
    except ValueError:
        return None
    return value if low <= value <= high else None


def names(session, folder, pattern):
    return sorted(p.name for p in session.path(folder).glob(pattern))


def critical_of(session, path):
    """Some drivers report a limit that is not one (0, or far too low)."""
    value = number(session, path, 70000, 125000)
    return value / 1000 if value else DEFAULT_CRITICAL


def sensors(session):
    """[(file, critical degrees)] of the CPU only, and where they come from."""
    found = []
    for hwmon in names(session, "/sys/class/hwmon", "hwmon*"):
        base = f"/sys/class/hwmon/{hwmon}"
        if session.read(base + "/name") not in CPU_HWMON:
            continue
        inputs = names(session, base, "temp*_input")
        labels = {name: session.read(f"{base}/{name[:-6]}_label") for name in inputs}
        # Some AMD parts add an offset to Tctl; Tdie is the real temperature.
        if "Tdie" in labels.values():
            inputs = [name for name in inputs if labels[name] != "Tctl"]
        found += [(f"{base}/{name}", critical_of(session, f"{base}/{name[:-6]}_crit")) for name in inputs]
    if found:
        return found, "hwmon"
    for zone in names(session, "/sys/class/thermal", "thermal_zone*"):
        base = f"/sys/class/thermal/{zone}"
        if session.read(base + "/type") not in CPU_ZONES:
            continue
        critical = DEFAULT_CRITICAL
        for trip in names(session, base, "trip_point_*_type"):
            if session.read(f"{base}/{trip}") == "critical":
                critical = critical_of(session, f"{base}/{trip[:-5]}_temp")
        found.append((base + "/temp", critical))
    return found, "thermalZone" if found else None


class Probe:
    """Where this PC tells its temperature, clock and fan."""

    def __init__(self, session):
        self.session = session
        self.temperatures, self.source = sensors(session)
        cpu = "/sys/devices/system/cpu"
        self.clocks = [f"{cpu}/{n}/cpufreq/scaling_cur_freq" for n in names(session, cpu, "cpu[0-9]*")]
        self.fans = []
        for hwmon in names(session, "/sys/class/hwmon", "hwmon*"):
            base = f"/sys/class/hwmon/{hwmon}"
            if session.read(base + "/name") not in ("amdgpu", "nouveau", "nvidia"):
                self.fans += [f"{base}/{n}" for n in names(session, base, "fan*_input")]
        self.throttle = {kind: [p for p in (f"{cpu}/{n}/thermal_throttle/{kind}_throttle_count"
                                            for n in names(session, cpu, "cpu[0-9]*"))
                                if session.path(p).is_file()] for kind in ("core", "package")}

    def sample(self):
        """The values now, and whether a sensor is at its limit."""
        temperatures, hot = [], False
        for path, critical in self.temperatures:
            value = number(self.session, path, 1, 200000)
            if value is not None:
                temperatures.append(value / 1000)
                hot = hot or value / 1000 >= critical - MARGIN_CELSIUS
        clocks = [v / 1000 for p in self.clocks if (v := number(self.session, p, 1, 20_000_000))]
        fans = [v for p in self.fans if (v := number(self.session, p, 0, 100_000)) is not None]
        return {"celsius": round(max(temperatures), 1) if temperatures else None,
                "averageMhz": round(sum(clocks) / len(clocks)) if clocks else None,
                "minMhz": round(min(clocks)) if clocks else None,
                "maxMhz": round(max(clocks)) if clocks else None,
                "fanRpm": max(fans) if fans else None}, hot

    def throttle_counts(self):
        return {kind: {p: number(self.session, p, 0, 2**63) for p in paths} for kind, paths in self.throttle.items()}


def charge_left(session):
    """{battery: (how it was read, µWh)} of this PC, or None when there is none or one of them does not say."""
    found = {}
    for name in names(session, "/sys/class/power_supply", "*"):
        base = f"/sys/class/power_supply/{name}"
        if (session.read(base + "/type") != "Battery" or session.read(base + "/scope") == "Device"
                or session.read(base + "/present") == "0"):
            continue
        value, volts = number(session, base + "/energy_now", 0, 10**9), None
        if value is None:
            # The design voltage, because the present one sags under load and would look like a loss.
            charge = number(session, base + "/charge_now", 0, 10**9)
            volts = number(session, base + "/voltage_min_design", 1, 10**8)
            if charge is None or volts is None:
                return None
            value = charge * volts // 1_000_000
        found[name] = volts, value
    return found or None


def battery_loss(readings):
    """µWh lost while plugged in all the time, and whether the battery kept falling (None: not clear).

    (None, None) when it was not seen: too short, unplugged, or a battery came, went or was read in another way.
    readings: [(second, plugged in, charge_left())]. The status of the battery is not used: some PCs say "Full"
    while it helps out.
    """
    if (not readings or readings[-1][0] - readings[0][0] < CHARGE_SECONDS
            or any(external is not True or not left for _, external, left in readings)
            or len({tuple((name, how) for name, (how, _) in left.items()) for _, _, left in readings}) > 1):
        return None, None
    values = [sum(value for _, value in left.values()) for _, _, left in readings]
    loss = max(0, values[0] - values[-1])
    if loss < DRAIN_MICROWATT_HOURS:
        return loss, False
    # One step alone can be the PC correcting its own estimate.
    return loss, all(b <= a for a, b in zip(values, values[1:])) and len(set(values)) > 2 or None


class Supply:
    """Watches power and battery from a thread of its own, so a slow PC never holds up the watch on the heat."""

    def __init__(self, session):
        self.session, self.readings, self.due, self.thread, self.late = session, [], 0, None, False

    def read(self, elapsed):
        start = self.session.clock()
        self.readings.append((elapsed, self.session.power_supply()[1], charge_left(self.session)))
        if self.session.clock() - start > CHARGE_EVERY:
            self.late = True

    def watch(self, elapsed):
        if elapsed >= self.due and not (self.thread and self.thread.is_alive()):
            self.due = elapsed + CHARGE_EVERY
            self.thread = threading.Thread(target=self.read, args=(elapsed,), daemon=True)
            self.thread.start()
            self.thread.join(CHARGE_WAIT)

    def result(self):
        """(plugged in all the time, µWh lost, clear or not). An answer that came late or never leaves a gap
        in which the adapter could have been pulled, so then only "not plugged in" can be said."""
        gap = self.late or self.thread is not None and self.thread.is_alive()
        readings = list(self.readings)
        seen = [external for _, external, _ in readings]
        ac = False if False in seen else True if seen and None not in seen and not gap else None
        return ac, *((None, None) if gap else battery_loss(readings))


def increase(before, after):
    """The largest growth of one counter. Package counters repeat on every CPU, so they are not added."""
    grown = [after[p] - n for p, n in before.items() if n is not None and after.get(p) is not None]
    return max(0, max(grown)) if grown else None


def mean(values):
    return sum(values) / len(values)


def available_workers(session, cpus):
    for line in (session.read("/proc/meminfo") or "").splitlines():
        parts = line.split()
        if len(parts) > 1 and parts[0] == "MemAvailable:" and parts[1].isdigit():
            return cpus[:max(1, int(parts[1]) // WORKER_KB)]
    return cpus


def run(session, t, progress, cancelled):
    probe, cpus = Probe(session), logical_cpus()
    chosen = available_workers(session, cpus)
    begin, supply = session.clock(), Supply(session)
    total = IDLE_SECONDS + LOAD_SECONDS + COOL_SECONDS
    samples, hot, spent, before = [], False, {"idle": 0, "load": 0, "cool": 0}, probe.throttle_counts()

    def phase(name, seconds, done, running=()):
        """Samples once a second. False when cancelled, or (not while cooling) at the temperature limit."""
        nonlocal hot
        start = session.clock()
        while True:
            elapsed = session.clock() - start
            spent[name] = int(min(elapsed, seconds))
            if cancelled():
                return False
            values, at_limit = probe.sample()
            samples.append({"second": int(session.clock() - begin), "phase": name, **values})
            text = t("cpu." + name)
            if values["celsius"] is not None:
                text += "  " + t("cpu.degrees", celsius=round(values["celsius"]))
            progress(text, min(1, (done + elapsed) / total) if total else None)
            if at_limit and name != "cool":
                hot = True
                return False
            if name == "load":  # After the limit: stopping for heat comes first.
                supply.watch(elapsed)
            if elapsed >= seconds or running and all(p.poll() is not None for _, p in running):
                return True
            session.sleep(min(1, seconds - elapsed))

    workers, results, stopped = [], [], not phase("idle", IDLE_SECONDS, 0)
    after, power = before, (None, None, None)
    if not stopped:
        expected = work()
        try:
            for cpu in chosen:
                if cancelled():
                    break
                workers.append((cpu, spawn(cpu, expected, LOAD_SECONDS + 60)))
            stopped = not phase("load", LOAD_SECONDS, IDLE_SECONDS, workers)
            # Here and not later: what the battery loses after the load says nothing about the adapter.
            power = supply.result()
            after = probe.throttle_counts()
        finally:  # No worker may outlive the check, whatever happens here.
            results = stop(workers)
    if not cancelled():
        phase("cool", COOL_SECONDS, IDLE_SECONDS + LOAD_SECONDS)

    def column(phase_name, key):
        return [s[key] for s in samples if s["phase"] == phase_name and s[key] is not None]

    idle, cool = column("idle", "celsius"), column("cool", "celsius")
    everything = [s["celsius"] for s in samples if s["celsius"] is not None]
    clocks = column("load", "averageMhz")[SKIP_SAMPLES:]
    early = late = slowdown = None
    if len(clocks) >= EARLY_SAMPLES + LATE_SAMPLES:
        early, late = mean(clocks[:EARLY_SAMPLES]), mean(clocks[-LATE_SAMPLES:])
        slowdown = max(0, round((1 - late / early) * 100))
        early, late = round(early), round(late)
    ac, loss, drained = power
    core, package = (increase(before[k], after[k]) for k in ("core", "package"))
    wrong = [{"cpu": r["cpu"], "count": r["wrong"]} for r in results if r["wrong"]]
    crashed = [{"cpu": r["cpu"], "signal": r["signal"]} for r in results if r["signal"]]
    record = {
        "seconds": int(session.clock() - begin),
        "idleSeconds": spent["idle"], "loadSeconds": spent["load"], "coolSeconds": spent["cool"],
        "threads": len(cpus), "workers": len(results), "pinned": all(r["pinned"] for r in results),
        "rounds": sum(r["rounds"] for r in results), "computeErrors": sum(w["count"] for w in wrong),
        "errorsByCpu": wrong, "crashes": crashed, "stoppedForHeat": hot, "onAc": ac,
        "batteryLossWh": None if loss is None else round(loss / 1_000_000, 3), "drainedOnAc": drained,
        "temperatureSource": probe.source if everything else None,
        "temperatureReason": None if everything else "noSensor",
        "idleCelsius": round(mean(idle), 1) if idle else None,
        "maxCelsius": max(everything) if everything else None,
        "endCelsius": cool[-1] if cool else None,
        "criticalCelsius": min(c for _, c in probe.temperatures) if everything else None,
        "earlyMhz": early, "lateMhz": late, "slowdownPercent": slowdown,
        "coreThrottleEvents": core, "packageThrottleEvents": package,
        "maxFanRpm": max((s["fanRpm"] for s in samples if s["fanRpm"] is not None), default=None),
        "samples": samples,
    }
    if cancelled():
        record["status"] = "cancelled"
    elif wrong or crashed:
        record["status"] = "failed"
    elif hot:
        record["status"] = "attention"
    elif any(r["broken"] for r in results) or not record["rounds"]:
        record["status"], record["reason"] = "error", "workerStopped"
    elif slowed(record) or core or package or drained:
        record["status"] = "attention"
    else:
        record["status"] = "passed"
    return record


def slowed(record):
    return record["slowdownPercent"] is not None and record["slowdownPercent"] >= SLOWDOWN_PERCENT


def after(record):
    # Never another load on a PC where this one found something.
    found = (any(record.get(key) for key in ("computeErrors", "crashes", "stoppedForHeat", "coreThrottleEvents",
                                             "packageThrottleEvents", "drainedOnAc"))
             or (record.get("slowdownPercent") or 0) >= SLOWDOWN_PERCENT)
    if record.get("reason") == "workerStopped":
        return ["cpu.nextCooling" if found else "cpu.nextStopped"]
    if record.get("status") == "cancelled":
        return []
    keys = ["cpu.nextSensor"] if record.get("temperatureReason") == "noSensor" else []
    if record.get("status") == "passed" and not found and record.get("batteryLossWh") is not None and record.get("drainedOnAc") is None:
        keys.append("cpu.nextCharger")
    return keys


def lines(record, t):
    def degrees(value):
        return "-" if value is None else t("cpu.degrees", celsius=round(value))

    if record["computeErrors"]:
        rows = [(t("cpu.math"), t("cpu.wrong", count=record["computeErrors"]), "danger")]
        rows.append((t("cpu.where"), ", ".join(t("cpu.one", **w) for w in record["errorsByCpu"]), "danger"))
    elif record["rounds"]:
        rows = [(t("cpu.math"), t("cpu.same", rounds=record["rounds"]), "")]
    else:
        rows = [(t("cpu.math"), t("cpu.none"), "dim")]
    if record["crashes"]:
        rows.append((t("cpu.crash"), ", ".join(f"CPU {c['cpu']}" for c in record["crashes"]), "danger"))
    if record["stoppedForHeat"]:
        rows.append((t("cpu.hot"), t("cpu.tooHot"), "warning"))
    if record["maxCelsius"] is None:
        rows.append((t("cpu.temperature"), t("cpu.noSensor"), "dim"))
    else:
        rows.append((t("cpu.temperature"), " / ".join(
            degrees(record[k]) for k in ("idleCelsius", "maxCelsius", "endCelsius")), ""))
    if record["earlyMhz"] is not None:
        rows.append((t("cpu.speed"), f"{record['earlyMhz']} → {record['lateMhz']} MHz", ""))
    if slowed(record):
        rows.append((t("cpu.slow"), t("cpu.slowdown", percent=record["slowdownPercent"]), "warning"))
    if record["coreThrottleEvents"] or record["packageThrottleEvents"]:
        rows.append((t("cpu.slow"), t("cpu.throttled"), "warning"))
    if record.get("batteryLossWh") is not None:  # Absent in results of earlier versions.
        drained = record["drainedOnAc"]
        word = {True: "cpu.drain", False: "cpu.kept", None: "cpu.unclear"}[drained]
        rows.append((t("cpu.supply"), t(word, wh=f"{record['batteryLossWh']:.2f}"), "warning" if drained else "dim"))
    if record["maxFanRpm"] is not None:
        rows.append((t("cpu.fan"), t("cpu.rpm", rpm=record["maxFanRpm"]), ""))
    rows.append((t("cpu.conditions"), t("cpu.ran", workers=record["workers"], threads=record["threads"],
                                        seconds=record["loadSeconds"]), "dim"))
    if record["onAc"] is not None:
        rows.append((t("cpu.ac"), t("cpu.acYes" if record["onAc"] else "cpu.acNo"), "dim"))
    return rows


if __name__ == "__main__":
    worker(int(sys.argv[1]), sys.argv[2], float(sys.argv[3]))
