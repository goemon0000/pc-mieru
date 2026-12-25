"""Wireless networks: what a scan says about them, and the settings that join one. Pure logic, no device access."""
import dataclasses
import re
import string

SHORTEST, LONGEST = 8, 63  # characters of a WPA2 password; 64 hexadecimal digits are the key itself


@dataclasses.dataclass(frozen=True)
class Wifi:
    """One wireless network. why: the word for why it cannot be used, or None."""
    ssid: bytes
    card: str
    signal: float
    psk: bool = False
    sae: bool = False
    why: str | None = None
    low: bool = False  # heard at 2.4 GHz
    password: str = dataclasses.field(default="", repr=False)

    @property
    def name(self):
        """For the screen. The name comes from outside, so what cannot be printed is replaced."""
        return "".join(c if c.isprintable() else "\ufffd" for c in self.ssid.decode("utf-8", "replace"))

    @property
    def strength(self):
        return "strong" if self.signal >= -60 else "fair" if self.signal >= -72 else "weak"


def networks(output, card):
    """The networks in the output of "iw dev CARD scan", one for each radio. A line that makes no sense is left out."""
    found, one, part = [], None, ""
    for line in output.decode("latin-1").split("\n"):
        if line.startswith("BSS "):
            one, part = {"ssid": b"", "signal": -100.0, "privacy": False, "rsn": None, "wpa": False, "low": False}, ""
            found.append(one)
            continue
        if one is None:
            continue
        if re.match(r"\t[^\t]", line):  # one tab: a part of its own; two: more about the part above
            part, _, rest = line[1:].partition(":")
            if part == "SSID":
                name = re.sub(r"\\x([0-9a-f]{2})", lambda m: chr(int(m[1], 16)), rest.removeprefix(" "))
                one["ssid"] = name.encode("latin-1") or one["ssid"]
            elif part == "signal":
                number = re.match(r" *(-?\d{1,3}(?:\.\d+)?) dBm", rest)
                one["signal"] = float(number[1]) if number else one["signal"]
            elif part == "freq":
                one["low"] = rest.strip().startswith("24")
            elif part == "capability":
                one["privacy"] = "Privacy" in rest.split()
            elif part == "RSN":
                one["rsn"] = one["rsn"] or set()
            elif part == "WPA":
                one["wpa"] = True
        elif part == "RSN" and "Authentication suites:" in line:
            one["rsn"] |= set(line.partition("suites:")[2].split())
    return [judge(one, card) for one in found if one["ssid"].strip(b"\0") and len(one["ssid"]) <= 32]


def judge(one, card):
    suites, why = one["rsn"], None
    psk = bool(suites) and not suites.isdisjoint({"PSK", "PSK/SHA-256"})
    sae = bool(suites) and "SAE" in suites
    if not psk and not sae:
        if suites is None:
            why = "old" if one["wpa"] or one["privacy"] else "open"
        else:
            why = "company" if any("802.1X" in s for s in suites) else "other"
    return Wifi(one["ssid"], card, one["signal"], psk, sae, why, one["low"])


def merged(found):
    """One entry for each name, the strongest first. A radio that can be used wins over one that cannot."""
    best = {}
    for one in sorted(found, key=lambda w: (w.why is not None, -w.signal)):
        known = best.setdefault(one.ssid, one)
        if one.why is None and one.card == known.card:
            best[one.ssid] = dataclasses.replace(known, psk=known.psk or one.psk, sae=known.sae or one.sae,
                                                 low=known.low or one.low)
    return sorted(best.values(), key=lambda w: (w.why is not None, -w.signal))


def is_key(password):
    return len(password) == 64 and all(c in string.hexdigits for c in password)


def fits(wifi, password):
    """Whether this can be the password at all. WPA3 alone sets no shortest length."""
    if any(not " " <= c <= "~" for c in password):
        return False
    if not wifi.psk:
        return 1 <= len(password) <= LONGEST
    return SHORTEST <= len(password) <= LONGEST or is_key(password)


def ways(wifi):
    """How to try to join, one after the other. Some cards fail with protected management frames. An RTL8812AE was let in
    at 5 GHz and then never got the first message about the keys, unless 802.11n and 802.11ac were off: "basic"."""
    return ["usual", "basic"] + ["low"] * (wifi.psk and wifi.low)


def settings(wifi, way="usual"):
    """The file for wpa_supplicant. The name is written as digits, so nothing in it can become another setting."""
    if wifi.why or not fits(wifi, wifi.password):
        raise ValueError()
    if wifi.psk:  # also when WPA3 is offered: some older cards fail with WPA3
        key = wifi.password if is_key(wifi.password) else f'"{wifi.password}"'
        lines = ["key_mgmt=WPA-PSK WPA-PSK-SHA256", "ieee80211w=1"] if way == "usual" else ["key_mgmt=WPA-PSK", "ieee80211w=0"]
        if way == "low":
            lines.append("freq_list=" + " ".join(str(f) for f in (*range(2412, 2473, 5), 2484)))
        lines.append("psk=" + key)
    else:
        lines = ["key_mgmt=SAE", "ieee80211w=2", f'sae_password="{wifi.password}"']
    if way == "basic":  # at most 54 Mbit/s, which is plenty here
        lines += ["disable_ht=1", "disable_vht=1"]
    return "\n".join(["p2p_disabled=1", "sae_pwe=2", "network={", "ssid=" + wifi.ssid.hex(), "proto=RSN", *lines, "}", ""])


# What the record of a try may say. Names of networks and addresses of radios are never copied.
EVENTS = [(re.compile(pattern), text) for pattern, text in (
    (r"(?:SME: )?Trying to (authenticate|associate) with .*freq=(\d{4,5}) MHz", "trying to {} at {} MHz"),
    (r"Associated with ", "associated"),
    (r"CTRL-EVENT-AUTH-REJECT .*auth_type=3 auth_transaction=2 status_code=(\d+)", "password not accepted, status {}"),
    (r"CTRL-EVENT-(AUTH|ASSOC)-REJECT .*status_code=(\d+)", "{} rejected, status {}"),
    (r"WPA: 4-Way Handshake failed", "handshake failed"),
    (r"WPA: Key negotiation completed ", "keys agreed"),
    (r"CTRL-EVENT-CONNECTED ", "connected"),
    (r"CTRL-EVENT-DISCONNECTED .*reason=(\d+)", "disconnected, reason {}"),
    (r"CTRL-EVENT-SSID-TEMP-DISABLED .*reason=([A-Z_]+)$", "paused, {}"),
    (r"CTRL-EVENT-SCAN-FAILED ret=(-?\d+)", "search failed, {}"),
    (r"unknown network field '([a-z0-9_]{1,30})'", "setting not known, {}"))]
KERNEL = re.compile(r"(?:\[ *[\d.]+\] )?(\S+): ((?:authenticat|send auth|associat|RX (?:Re)?[Aa]ssoc|deauthenticat|disassociat|"
                    r"aborting|direct probe|Connection to|Limiting TX).*)")
RADIO = re.compile(r"(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}")
REFUSED = ("handshake failed", "password not accepted")  # what a wrong password looks like, with WPA2 and WPA3


def events(output):
    """What wpa_supplicant said, in words of this program."""
    found = []
    for line in output.splitlines():
        said = line.partition(": ")[2]
        for pattern, text in EVENTS:
            match = pattern.match(said)
            if match:
                found.append(text.format(*match.groups()))
                break
    return found


def kernel_events(output, card):
    """What the kernel said about joining with this card."""
    found = [KERNEL.match(line) for line in output.splitlines()]
    return [RADIO.sub("-", m[2])[:120] for m in found if m and m[1] == card]
