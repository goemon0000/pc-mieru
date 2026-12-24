"""The wired network, on only between "start" and "end" of the connection (SPEC-USB-TOOLS.md, section 6)."""
import ipaddress
import json

SERVICE = "systemd-networkd.service"
PRIVATE = [ipaddress.ip_network(n) for n in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16")]
WAIT = 30  # seconds for a cable and an address
DHCP = 20  # seconds DHCP has before an address that needs none (169.254) is taken


class Problem(Exception):
    """word names the text for the screen."""

    def __init__(self, word):
        super().__init__(word)
        self.word = word


class Network:
    def __init__(self, session):
        self.session = session
        self.interface = self.address = self.prefix = None

    def wired(self):
        """Network cards with a cable socket: no wireless and nothing virtual."""
        found = []
        for entry in sorted(self.session.path("/sys/class/net").glob("*")):
            if (self.session.read(f"/sys/class/net/{entry.name}/type") == "1" and (entry / "device").exists()
                    and not (entry / "wireless").exists() and not (entry / "phy80211").exists()):
                found.append(entry.name)
        return found

    def cable(self, name):
        return self.session.read(f"/sys/class/net/{name}/carrier") == "1"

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

    def start(self, cancelled):
        """Brings the network up and returns (card, address, length of the subnet). None when cancelled."""
        if not self.wired():
            raise Problem("noNic")
        self.session.command(["systemctl", "start", SERVICE])
        begin = self.session.clock()
        while not cancelled():
            waited = self.session.clock() - begin
            cards = [n for n in self.wired() if self.cable(n)]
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
                if not link_local or waited >= DHCP:
                    if self.routed():
                        raise Problem("route")
                    self.interface, self.address, self.prefix = name, address, prefix
                    return name, address, prefix
            if waited >= WAIT:
                raise Problem("noCable" if not cards else "notPrivate" if public else "noAddress")
            self.session.sleep(0.5)

    def check(self):
        """None while the connection can go on, else the word for why not."""
        if not self.cable(self.interface) or (ipaddress.ip_address(self.address), self.prefix) not in \
                self.addresses().get(self.interface, []):
            return "lost"
        return "route" if self.routed() else None

    def stop(self):
        """Best effort, step by step: one that fails must not leave the others undone."""
        steps = [["systemctl", "stop", SERVICE]]
        for name in self.wired():
            steps += [["ip", "addr", "flush", "dev", name], ["ip", "link", "set", "dev", name, "down"]]
        for step in steps:
            try:
                self.session.command(step)
            except Exception:
                pass
        self.interface = self.address = self.prefix = None
