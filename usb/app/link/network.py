"""The wired or wireless network, on only between "start" and "end" of the connection (SPEC-USB-TOOLS.md, section 6)."""
import ipaddress
import json
import os
import threading

from . import wifi as wireless

SERVICE = "systemd-networkd.service"
JOINER = "pcmieru-wifi@{}.service"  # wpa_supplicant for one card
RECORD = "/run/pcmieru-wifi.log"  # what wpa_supplicant says, in memory only and only while a network is joined
SETTINGS = "/run/pcmieru-wifi.conf"  # holds the password, in memory only and only while a network is joined
PRIVATE = [ipaddress.ip_network(n) for n in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16")]
WAIT = 30  # seconds for a cable and an address
WIRELESS_WAIT = 25  # seconds for one way of joining a wireless network
SCAN = 20
DHCP = 20  # seconds DHCP has before an address that needs none (169.254) is taken; on Wi-Fi, before another way is tried


class Problem(Exception):
    """word names the text for the screen."""

    def __init__(self, word):
        super().__init__(word)
        self.word = word


class Network:
    def __init__(self, session):
        self.session = session
        self.interface = self.address = self.prefix = self.wifi = None
        self.lock = threading.Lock()  # a scan and a start use the same card
        self.typed = {}  # {name of a wireless network: its password}, until the power is off

    def cards(self, wireless):
        """Real network cards of one kind, nothing virtual."""
        found = []
        for entry in sorted(self.session.path("/sys/class/net").glob("*")):
            if (self.session.read(f"/sys/class/net/{entry.name}/type") == "1" and (entry / "device").exists()
                    and ((entry / "wireless").exists() or (entry / "phy80211").exists()) == wireless):
                found.append(entry.name)
        return found

    def wired(self):
        return self.cards(False)

    def wireless(self):
        return self.cards(True)

    def cable(self, name):
        return self.session.read(f"/sys/class/net/{name}/carrier") == "1"

    def joined(self, name):
        """A wireless card has a carrier before the password was accepted, and is "up" only after."""
        return self.session.read(f"/sys/class/net/{name}/operstate") == "up"

    def take(self, cancelled):
        while not self.lock.acquire(timeout=0.2):
            if cancelled():
                return False
        return True

    def radio(self):
        """Lets the wireless cards send. True when a switch of this PC holds one off: another card may still work."""
        held = False
        for entry in self.session.path("/sys/class/rfkill").glob("*"):
            if self.session.read(f"/sys/class/rfkill/{entry.name}/type") == "wlan":
                held = held or self.session.read(f"/sys/class/rfkill/{entry.name}/hard") == "1"
                try:
                    (entry / "soft").write_text("0")
                except OSError:
                    pass
        return held

    def scan(self, cancelled):
        """The wireless networks around here. Nothing is joined, and the cards are off again after."""
        if not self.take(cancelled):
            return []
        try:
            cards, found, failed = self.wireless(), [], None
            if not cards:
                raise Problem("noWifiCard")
            held = self.radio()
            for card in cards:
                if cancelled():
                    break
                try:
                    found += wireless.networks(self.listen(card, cancelled), card)
                except Problem as exc:
                    failed = exc
                finally:
                    self.quietly(["ip", "link", "set", "dev", card, "down"])
            if failed and not found:
                raise Problem("wifiOff") if held else failed
            return wireless.merged(found)
        finally:
            self.lock.release()

    def listen(self, card, cancelled):
        for left in (2, 1, 0):  # a card that was just turned on can be busy
            if cancelled():
                raise Problem("scanFailed")
            try:
                self.session.command(["ip", "link", "set", "dev", card, "up"])
                return self.session.command(["iw", "dev", card, "scan"], binary=True, timeout=SCAN, cancelled=cancelled)
            except Exception:
                if cancelled() or not left:
                    raise Problem("scanFailed") from None
            self.session.sleep(2)

    def quietly(self, command):
        try:
            self.session.command(command)
        except Exception:
            pass

    def addresses(self):
        """{card: [(IPv4Address, length of the subnet)]}"""
        found = {}
        for card in json.loads(self.session.command(["ip", "-j", "-4", "addr", "show"])):
            found[card.get("ifname")] = [(ipaddress.ip_address(a["local"]), a["prefixlen"])
                                         for a in card.get("addr_info", []) if a.get("family") == "inet"]
        return found

    def routed(self):
        """A default route would let this PC reach beyond the local network."""
        return any(json.loads(self.session.command(["ip", "-j", family, "route", "show", "default"]) or "[]")
                   for family in ("-4", "-6"))

    def forget(self):
        for path in (SETTINGS, RECORD):
            self.session.path(path).unlink(missing_ok=True)

    def write(self, path, text):
        """A new file that only root can read."""
        handle = os.open(self.session.path(path), os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        with os.fdopen(handle, "w", encoding="ascii", newline="\n") as file:
            file.write(text)

    def join(self, wifi, way):
        self.quietly(["systemctl", "stop", JOINER.format(wifi.card)])
        self.radio()
        self.forget()
        self.write(SETTINGS, wireless.settings(wifi, way))
        self.write(RECORD, "")
        self.session.command(["systemctl", "start", JOINER.format(wifi.card)])
        # Saving power makes some cards miss the answers of the router.
        self.quietly(["iw", "dev", wifi.card, "set", "power_save", "off"])

    def said(self):
        try:
            return wireless.events(self.session.path(RECORD).read_text("utf-8", "replace"))
        except OSError:
            return []

    def kernel_said(self, card):
        try:
            return wireless.kernel_events(self.session.command(["dmesg"]), card)
        except Exception:
            return []

    def note(self, way, result, before, card):
        """What one try did, for the file for analysis: without names, addresses of radios or the password."""
        self.session.wifi_notes += [f"way: {way}", *self.short(self.said()),
                                    *("kernel: " + line for line in self.short(self.kernel_said(card)[before:])),
                                    f"result: {result}"]

    @staticmethod
    def short(lines):
        return lines if len(lines) <= 14 else lines[:6] + ["..."] + lines[-8:]

    def start(self, cancelled, wifi=None):
        """Brings the network up and returns (card, address, length of the subnet). None when cancelled.

        wifi: the wireless network to join instead of the wired one."""
        if not self.take(cancelled):
            return None
        try:
            self.wifi = wifi
            return self.bring(cancelled, wifi)
        finally:
            try:
                self.forget()
            finally:
                self.lock.release()

    def bring(self, cancelled, wifi):
        if wifi and wifi.card not in self.wireless():
            raise Problem("noWifiCard")
        if not wifi and not self.wired():
            raise Problem("noNic")
        # systemd-networkd turns no card on by itself, so the kind that was not chosen stays off.
        self.session.command(["systemctl", "start", SERVICE])
        if wifi:
            return self.bring_wireless(cancelled, wifi)
        return self.wait(cancelled, None)

    def bring_wireless(self, cancelled, wifi):
        """Tries one way after the other."""
        self.session.wifi_notes = []  # of the latest network only
        words = []
        for way in wireless.ways(wifi):
            before = len(self.kernel_said(wifi.card))
            self.join(wifi, way)
            try:
                found = self.wait(cancelled, wifi)
                self.note(way, "joined" if found else "cancelled", before, wifi.card)
                return found
            except Problem as exc:
                word = "wifiPassword" if exc.word == "noWifi" and self.refusals() else exc.word
                self.note(way, word, before, wifi.card)
                if word not in ("noWifi", "wifiPassword", "wifiNoAddress"):
                    raise
                words.append(word)
        # A weak signal can look like a wrong password once, so that is said only when every try ended so.
        raise Problem("wifiNoAddress" if "wifiNoAddress" in words else words[0] if len(set(words)) == 1 else "noWifi")

    def refusals(self):
        return sum(line.startswith(wireless.REFUSED) for line in self.said())

    def wait(self, cancelled, wifi):
        begin, joined, turned_on = self.session.clock(), None, set()
        while not cancelled():
            waited = self.session.clock() - begin
            here = [wifi.card] if wifi else self.wired()
            for name in here:
                if name not in turned_on:  # also a USB adapter plugged in while waiting
                    turned_on.add(name)
                    self.quietly(["ip", "link", "set", "dev", name, "up"])
            cards = [n for n in here if (self.joined(n) if wifi else self.cable(n))]
            if cards and joined is None:
                joined = waited
            found, public = self.addresses(), False
            choices = []
            for name in cards:
                listed = found.get(name, [])
                # A card that also has an address of the internet is left alone.
                if any(not any(address in net for net in PRIVATE) for address, _ in listed):
                    public = True
                    continue
                choices += [(address.is_link_local, name, str(address), prefix) for address, prefix in listed]
            if choices:
                link_local, name, address, prefix = min(choices, key=lambda c: c[:2])
                if not link_local or waited >= DHCP and not wifi:
                    if self.routed():
                        raise Problem("route")
                    self.interface, self.address, self.prefix = name, address, prefix
                    return name, address, prefix
            limit = WAIT if not wifi else WIRELESS_WAIT if joined is None else max(WIRELESS_WAIT, joined + DHCP)
            if waited >= limit or wifi and not cards and self.refusals() > 1:
                raise Problem("notPrivate" if public else ("wifiNoAddress" if cards else "noWifi") if wifi
                              else "noAddress" if cards else "noCable")
            self.session.sleep(0.5)

    def check(self):
        """None while the connection can go on, else the word for why not.

        "moved": the router gave another address, which is in self.address now. It can answer late, after
        an address that needs none was taken; the card then loses that one."""
        up = self.joined if self.wifi else self.cable
        if not up(self.interface):
            return "lost"
        listed = self.addresses().get(self.interface, [])
        if (ipaddress.ip_address(self.address), self.prefix) in listed:
            return "route" if self.routed() else None
        if not listed or any(address.is_link_local or not any(address in net for net in PRIVATE) for address, _ in listed):
            return "lost"
        if self.routed():
            return "route"
        address, self.prefix = min(listed)
        self.address = str(address)
        return "moved"

    def stop(self):
        """Best effort, step by step: one that fails must not leave the others undone."""
        self.quietly(["systemctl", "stop", SERVICE])
        if self.wifi:
            self.quietly(["systemctl", "stop", JOINER.format(self.wifi.card)])
        for name in self.wired() + self.wireless():
            self.quietly(["ip", "addr", "flush", "dev", name])
            self.quietly(["ip", "link", "set", "dev", name, "down"])
        self.interface = self.address = self.prefix = self.wifi = None
