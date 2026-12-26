"""Read switch states and sysfs. Never open a block device or bring up a link."""
import os
import re
import sys

import inputs
from modules._worker import Worker
from ui import Button, Label, Page, Row

KEY, KIND, AUTO, GROUP = "ports", None, False, "hand"
WORDS = {"passed": "ports.observed"}
TEXT = {
    "ports.busy": ("前の端子の読み取りがまだ終わりません。少し待って開き直してください。",
                   "The previous port check is still waiting for a device. Wait a moment and reopen it."),
    "ports.count": ("USB {n}か所", "USB seen at {n} places"),
    "ports.phonesShort": ("イヤホン", "headphones"),
    "ports.lidShort": ("ふたの開閉", "lid switch"),
    "ports.chargerOnShort": ("充電器の接続", "charger connection"),
    "ports.chargerOffShort": ("充電器の取り外し", "charger removal"),
    "ports.displayShort": ("外部画面", "external display"),
    "ports.cardShort": ("カード", "memory card"),
    "ports.title": ("端子と接続", "Ports and connections"),
    "ports.about": ("1 か所ずつ挿し、表示が変わってから抜いてください。ふたは一度閉じて開きます。起動 USB は抜かないでください。",
                    "Plug in one at a time. Wait for the display to change before unplugging. Close and reopen the lid. Leave the boot USB in."),
    "ports.scope": ("USB は接続を見た経路だけを数えます。内蔵機器やハブもあります。",
                    "USB counts observed paths only. These may include internal devices and hubs."),
    "ports.observed": ("接続の記録", "Connections observed"),
    "ports.usb": ("USB 接続を確認した経路", "Places where USB was seen"),
    "ports.speed": ("接続速度", "Negotiated speed"),
    "ports.boot": ("起動 USB 使用中", "Boot USB in use"),
    "ports.phones": ("イヤホンを挿す", "Insert headphones"),
    "ports.lid": ("ふたを動かす", "Move lid"),
    "ports.chargerOn": ("充電器をつなぐ", "Connect charger"),
    "ports.chargerOff": ("充電器を外す", "Disconnect charger"),
    "ports.display": ("外部画面をつなぐ", "Connect external display"),
    "ports.card": ("カードを挿す", "Insert memory card"),
    "ports.wifi": ("無線 LAN", "Wi-Fi"),
    "ports.ethernet": ("有線 LAN", "Wired LAN"),
    "ports.bluetooth": ("Bluetooth", "Bluetooth"),
    "ports.present": ("機器あり", "Hardware present"),
    "ports.unknown": ("未確認", "Not checked"),
    "ports.seen": ("確認した", "Observed"),
    "ports.network": ("通信機器（存在のみ）", "Hardware present only"),
    "ports.done": ("記録する", "Record"),
    "ports.interrupted": ("読み取りが止まりました。いったん戻って開き直してください。",
                          "Reading stopped. Go back and reopen this check."),
    "ports.none": ("この起動では対象が見つかりません。", "No relevant hardware found on this start."),
}
SWITCHES = {0: "lid", 2: "phones"}
RADIOS = ("wifi", "bluetooth", "ethernet")
TESTS = ("phones", "lid", "chargerOn", "chargerOff", "display", "card")


def present(session):
    return any(any(session.path("/sys/" + path).glob(pattern)) for path, pattern in (
        ("bus/usb/devices", "usb*"), ("bus/usb/devices", "*-*"), ("class/input", "event*"),
        ("class/drm", "card*-*"), ("class/power_supply", "*"), ("class/mmc_host", "*"),
        ("class/net", "*/device"), ("class/net", "*/wireless"), ("class/bluetooth", "hci*"), ("class/ieee80211", "*"),
        ("class/rfkill", "*"), ("class/block", "sd*/removable")))


def hardware(session):
    found = set()
    if any(session.path("/sys/class/ieee80211").glob("*")):
        found.add("wifi")
    if any(session.path("/sys/class/bluetooth").glob("hci*")):
        found.add("bluetooth")
    for entry in session.path("/sys/class/rfkill").glob("*"):
        kind = session.read("/sys/class/rfkill/" + entry.name + "/type")
        if kind in ("wlan", "bluetooth"):
            found.add("wifi" if kind == "wlan" else kind)
    for entry in session.path("/sys/class/net").glob("*"):
        if (entry / "wireless").exists() or (entry / "phy80211").exists():
            found.add("wifi")
        elif (entry / "device").exists() and session.read("/sys/class/net/" + entry.name + "/type") == "1":
            found.add("ethernet")
    return found


def usb(session):
    paths = {}
    disk = session.path("/sys/class/block/" + session.boot_disk).resolve() if session.boot_disk else None
    pattern = r"\d+-\d+(?:\.\d+)*"
    boot_port = next((p.name for p in (disk, *disk.parents) if re.fullmatch(pattern, p.name)), None) if disk else None
    for node in session.path("/sys/bus/usb/devices").glob("*-*"):
        if not re.fullmatch(pattern, node.name):
            continue  # Interfaces of one composite device share a socket.
        speed = session.read("/sys/bus/usb/devices/" + node.name + "/speed")
        # USB 2 and 3 can have peer ports on different buses behind the same socket.
        bus, route = node.name.split("-")
        hub, _, port = route.rpartition(".")
        parent = f"{bus}-{hub}" if hub else f"usb{bus}"
        interface = f"{bus}-{hub or '0'}:1.0"
        peer = node / ".." / interface / f"{parent}-port{port}" / "peer"
        key = node.name
        if peer.is_symlink():
            try:
                key = min(str(peer.parent.resolve()), str(peer.resolve()))
            except (OSError, RuntimeError):
                continue
        rate = float(speed) if speed and re.fullmatch(r"\d{1,6}(?:\.\d+)?", speed) else None
        paths[key] = rate, node.name == boot_port
    return paths


def connections(session):
    states = {}
    for entry in session.path("/sys/class/power_supply").glob("*"):
        path = "/sys/class/power_supply/" + entry.name
        if session.read(path + "/scope") != "Device" and session.read(path + "/type") in ("Mains", "USB", "USB_C", "USB_PD"):
            online = session.read(path + "/online")
            if online in ("0", "1"):
                states["charger"] = states.get("charger", False) or online == "1"
    for node in session.path("/sys/class/drm").glob("card*-*"):
        if re.match(r"card\d+-(HDMI|DP|VGA|DVI|USB|SVIDEO|Composite)", node.name):
            value = session.read("/sys/class/drm/" + node.name + "/status")
            if value in ("connected", "disconnected", "unknown"):
                states["display"] = states.get("display", False) or value == "connected"
    hosts = list(session.path("/sys/class/mmc_host").glob("mmc*"))
    if hosts:
        types = [session.read("/sys/bus/mmc/devices/" + p.name + "/type")
                 for p in session.path("/sys/bus/mmc/devices").glob("*")]
        # A soldered eMMC has its own host, even on machines with no card slot.
        if len(types) < len(hosts) or "SD" in types:
            states["card"] = "SD" in types
    for entry in session.path("/sys/class/block").glob("sd*"):
        base = "/sys/class/block/" + entry.name
        if session.read(base + "/removable") == "1" and re.search(
                r"\b(SD|MMC|card reader|multi.reader)\b", session.read(base + "/device/model", ""), re.I):
            size = session.read(base + "/size")
            states["card"] = states.get("card", False) or bool(size and size.isdecimal() and int(size))
    return states


def switches(session, handles):
    # Keep only switch devices open so a short close/open between polls is seen.
    live = set()
    for node in session.path("/sys/class/input").glob("event*"):
        path = "/sys/class/input/" + node.name + "/device/capabilities/sw"
        if not session.read(path, "0").strip("0 "):
            continue
        try:
            if node.name not in handles:
                fd = os.open(session.path("/dev/input/" + node.name), os.O_RDONLY | os.O_NONBLOCK)
                try:
                    available = inputs._bits(fd, 0x20 + 5, 4)  # EVIOCGBIT(EV_SW)
                    if available.isdisjoint(SWITCHES):
                        continue
                    handles[node.name] = fd, available
                finally:
                    if node.name not in handles:
                        os.close(fd)
            fd, available = handles[node.name]
            for _ in range(4):
                try:
                    data = os.read(fd, inputs.EVENT.size * 32)
                except BlockingIOError:
                    break
                if not data:
                    raise OSError()
                for _, _, kind, code, value in inputs.EVENT.iter_unpack(data):
                    if kind == 5 and code in SWITCHES:
                        yield SWITCHES[code], bool(value)
            active = inputs._bits(fd, 0x1b, 4)  # EVIOCGSW
            for code, key in SWITCHES.items():
                if code in available:
                    yield key, code in active
            live.add(node.name)
        except OSError:
            continue
    for name in handles.keys() - live:
        os.close(handles.pop(name)[0])


def lines(record, t, hardware=True):
    rows = []
    if record.get("usbPaths") is not None:
        speeds = record["usbPaths"]
        rows.append((t("ports.usb"), str(len(speeds)) if speeds else t("ports.unknown"), "good" if speeds else "dim"))
        for i, item in enumerate(speeds, 1):
            value = item["speedMbps"]
            label = t("ports.boot" if item["boot"] else "ports.speed")
            rows.append((f"USB {i}  {label}", t("ports.unknown") if value is None else f"{value:g} Mb/s", ""))
    for key in TESTS:
        if key in record["observed"]:
            seen = record["observed"][key]
            rows.append((t("ports." + key), t("ports.seen" if seen else "ports.unknown"), "good" if seen else "dim"))
    for key in RADIOS:
        if hardware and key in record["hardware"]:
            rows.append((t("ports." + key), t("ports.present"), ""))
    return rows


class Scanner(Worker):
    def __init__(self, session):
        super().__init__(session)
        self.handles, self.incomplete = {}, False
        self.previous, self.paths, self.observed, self.hardware = None, {}, {}, set()
        self.has_usb, self.lid = False, None
        self.snapshot = {"observed": {}, "hardware": [], "usbPaths": None}

    def close_switches(self):
        while self.handles:
            fd, _ = self.handles.popitem()[1]
            os.close(fd)

    def watch(self):
        try:
            while not self.stop.is_set():
                self.scan()
                self.stop.wait(0.4)
        except Exception:
            self.incomplete = True
        finally:
            self.close_switches()

    def scan(self):
        self.hardware.update(hardware(self.session))
        current = usb(self.session)
        self.has_usb |= bool(current) or any(self.session.path("/sys/bus/usb/devices").glob("usb*"))
        for path, (speed, boot) in current.items():
            changed = self.previous is not None and self.previous.get(path) != (speed, boot)
            if boot or changed:
                self.paths[path] = {"speedMbps": speed, "boot": boot}
        self.previous = current
        states = connections(self.session)
        for key, on in switches(self.session, self.handles):
            if key == "lid":
                states[key] = states.get(key, False) or self.lid is not None and self.lid != on
                self.lid = on
            else:
                states[key] = states.get(key, False) or on
        if "charger" in states:
            online = states.pop("charger")
            states.update(chargerOn=online, chargerOff=not online)
        for key, seen in states.items():
            self.observed[key] = True if seen else self.observed.get(key)
        # Only the counts, speeds and boot flag cross into a record.
        self.snapshot = {"observed": dict(self.observed), "hardware": sorted(self.hardware),
                         "usbPaths": list(self.paths.values()) if self.has_usb else None}


def confirmed(record):
    count = sum(not path["boot"] for path in record["usbPaths"] or [])
    seen = [key for key in TESTS if record["observed"].get(key)]
    return count, seen


def sale_summary(record, t, language):
    count, seen = confirmed(record)
    parts = [t("ports.count", n=count)] if count else []
    parts += [t("ports." + key + "Short") for key in seen]
    return ("・" if language == "ja" else ", ").join(parts)


class PortsPage(Page):
    refresh = 0.4

    def __init__(self, app, session):
        super().__init__(app)
        self.session, self.start = session, session.clock()
        self.worker, self.blocked = Scanner(session), False

    def title(self):
        return self.t("ports.title")

    def opened(self):
        self.blocked = not self.worker.launch(self.worker.watch)

    def closed(self):
        self.worker.close()

    def body(self):
        if self.blocked:
            return [Label(self.t("ports.busy"))]
        rows = [Label(self.t("ports.about")), Label(self.t("ports.scope"), 14, "dim")]
        record = self.worker.snapshot
        found = lines(record, self.t, hardware=False)
        if self.worker.incomplete:
            rows.append(Label(self.t("ports.interrupted"), tone="warning"))
        if not found and not record["hardware"]:
            return rows + [Label(self.t("ports.none"))]
        for i, (name, value, tone) in enumerate(found):
            rows.append(Row(name, value, tone, id=str(i), action=lambda: None))
        radios = [self.t("ports." + key) for key in RADIOS if key in record["hardware"]]
        if radios:
            rows.append(Row(self.t("ports.network"), ", ".join(radios), id="hardware", action=lambda: None))
        return rows

    def buttons(self):
        if self.blocked:
            return super().buttons()
        return super().buttons() + [Button(self.t("ports.done"), self.finish, "finish", primary=True)]

    def finish(self):
        self.closed()
        record = dict(self.worker.snapshot, seconds=int(self.session.clock() - self.start), status="passed")
        if not any(confirmed(record)):
            record["status"] = "cancelled"
        if self.worker.incomplete:
            record.update(status="error", reason="readFailed")
        self.session.record(sys.modules[__name__], record)
        self.app.back()


page = PortsPage
