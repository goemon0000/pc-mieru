"""One snapshot per system battery. Compare capacities in the same unit."""
KEY, KIND, AUTO, GROUP = "battery", None, True, "check"

TEXT = {
    "battery.title": ("電池の容量", "Battery capacity"),
    "battery.about": ("満充電の容量を設計値と比べます。80% 未満は注意。放電試験は行いません。",
                      "Compares full charge with design capacity. Below 80% needs attention. No discharge test."),
    "battery.missing": ("設計値と比較できません。", "Could not compare with design capacity."),
    "battery.none": ("この起動では電池が見つかりません。", "No battery found on this start."),
    "battery.number": ("電池 {n}", "Battery {n}"),
    "battery.ratio": ("設計の {n}%", "{n}% of design"),
    "battery.capacity": ("満充電 / 設計", "Full / design"),
    "battery.units": ("PC の報告した容量は不自然です。", "The capacity reported by the PC is implausible."),
    "battery.cycles": ("充電回数", "Charge cycles"),
    "battery.power": ("現在の電力", "Present power"),
    "battery.state": ("状態", "State"),
    "battery.charging": ("充電中", "Charging"),
    "battery.discharging": ("放電中", "Discharging"),
    "battery.full": ("満充電", "Full"),
    "battery.idle": ("充電していない", "Not charging"),
    "battery.unknown": ("未確認", "Unknown"),
    "battery.nextFitted": ("ノート PC なら、電池の搭載有無と BIOS の電池表示を確認してください。",
                           "On a laptop, check whether a battery is fitted and whether the BIOS lists it."),
    "battery.nextReport": ("Windows では powercfg /batteryreport で設計容量と満充電容量を確認してください。",
                           "If Windows is available, run powercfg /batteryreport to check design and full charge "
                           "capacities."),
    "battery.nextAgain": ("電池情報の取得に時間がかかったため、電池の検査だけをもう一度試してください。",
                          "Reading battery details timed out, so try the battery check on its own."),
}
STATES = {"Charging": "charging", "Discharging": "discharging", "Full": "full", "Not charging": "idle"}


def read_cell(session, base):
    def read(name):
        return session.read(f"{base}/{name}")

    def number(name):
        try:
            raw = read(name)
            return int(raw) if raw and len(raw) <= 20 else None
        except (TypeError, ValueError):
            return None

    def energy(suffix):
        value = number("energy_" + suffix)
        if value is not None:
            return value
        charge, voltage = number("charge_" + suffix), number("voltage_min_design")
        if charge is not None and voltage and voltage > 0:
            return charge * voltage // 1_000_000
        return None

    design, full = energy("full_design"), energy("full")
    # With no design voltage, two charge readings still give a ratio.
    a, b = full, design
    if a is None or not b:
        a, b = number("charge_full"), number("charge_full_design")
    ratio = 100 * a / b if b and b > 0 and a is not None and a >= 0 else None
    power = number("power_now")
    if power is None:
        current, voltage = number("current_now"), number("voltage_now")
        if current is not None and voltage is not None:
            power = current * voltage / 1_000_000
    cycles = number("cycle_count")
    return {"fullPercentOfDesign": ratio, "cycles": cycles if cycles is not None and cycles >= 0 else None,
            "state": STATES.get(read("status")), "powerWatts": abs(power) / 1_000_000 if power is not None else None,
            "designWh": design / 1_000_000 if design and design > 0 else None,
            "fullWh": full / 1_000_000 if full is not None and full >= 0 else None}


def run(session, t, progress, cancelled):
    start = session.clock()
    cells = []
    progress(t("battery.title"), None)
    for path in sorted(session.path("/sys/class/power_supply").glob("*")):
        if cancelled():
            break
        if session.clock() - start >= 9:
            return {"status": "error", "reason": "timeout", "seconds": int(session.clock() - start)}
        base = "/sys/class/power_supply/" + path.name
        if session.read(base + "/type") != "Battery" or session.read(base + "/scope") == "Device":
            continue
        cell = read_cell(session, base)
        if session.read(base + "/present") != "0" and path.exists():
            cells.append(cell)
    record = {"seconds": int(session.clock() - start), "batteries": cells}
    if cancelled():
        return dict(record, status="cancelled")
    if not cells:
        return dict(record, status="unsupported", reason="noBattery")
    if not any(c["fullPercentOfDesign"] is not None for c in cells):
        return dict(record, status="unsupported", reason="noCapacity")
    low = any(c["fullPercentOfDesign"] is not None and c["fullPercentOfDesign"] < 80 for c in cells)
    return dict(record, status="attention" if low else "passed")


def after(record):
    if record.get("status") == "cancelled":
        return []
    key = {"noBattery": "battery.nextFitted", "timeout": "battery.nextAgain"}.get(record.get("reason"))
    if key:
        return [key]
    unknown = record.get("reason") == "noCapacity" or any(cell.get("fullPercentOfDesign") is None for cell in record.get("batteries", []))
    return ["battery.nextReport"] if unknown else []


def lines(record, t):
    rows = [("", t("battery.missing"), "dim")] if record.get("reason") == "noCapacity" else []
    unknown = t("battery.unknown")
    for i, cell in enumerate(record.get("batteries", []), 1):
        ratio, design, full = (cell[k] for k in ("fullPercentOfDesign", "designWh", "fullWh"))
        text = t("battery.ratio", n=f"{ratio:.2f}".rstrip("0").rstrip(".")) if ratio is not None else unknown
        rows.append((t("battery.number", n=i), text, "warning" if ratio is not None and ratio < 80 else ""))
        if design is not None and design < 10:
            rows.append(("", t("battery.units"), "warning"))
        elif design and full is not None:
            rows.append((t("battery.capacity"), f"{full:.1f} / {design:.1f} Wh", ""))
        power, cycles = cell["powerWatts"], cell["cycles"]
        rows += [(t("battery.cycles"), str(cycles) if cycles is not None else unknown, ""),
                 (t("battery.state"), t("battery." + (cell["state"] or "unknown")), ""),
                 (t("battery.power"), f"{power:.1f} W" if power is not None else unknown, "")]
    return rows or ([("", t("battery.none"), "dim")] if record.get("reason") == "noBattery" else [])
