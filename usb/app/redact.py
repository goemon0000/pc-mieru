"""Removes what identifies this PC from a text that leaves it: serial numbers, addresses, names.

Two layers, and the caller does the first one: keep only known fields of structured data.
This is the second: every text is searched for the identifiers of this PC, however they are
written, and for anything that has the form of one.

    redactor = redact.Redactor(session.identifiers)
    redactor.add(redact.from_sysfs(session) + list(redact.from_report(smartctl_json)))
    redactor.text("usb 1-1: SerialNumber: ...")     # one text
    redactor.tree(document)                          # every text of a JSON tree

Collect everything first and redact afterwards, or a report read later cannot clean an earlier one.
"""
import math
import re
import unicodedata

from session import collector

HIDDEN = "[伏せました]"

# A field with such a name is dropped, whatever it holds.
IDENTITY_KEYS = re.compile(r"(?i)serial|uuid|wwn|wwid|nguid|eui64|asset.?tag|host.?name|mac.?addr|ssid|unique.?id|product.?key")

# Texts a maker leaves instead of a number, and the names this USB system gives itself.
PLACEHOLDERS = {
    "unknown", "none", "na", "notapplicable", "notavailable", "notprovided", "notspecified", "tobefilledbyoem",
    "default", "defaultstring", "oem", "systemserialnumber", "chassisserialnumber", "baseboardserialnumber",
    "boardserialnumber", "serialnumber", "noassettag", "noasset", "assettag", "emptyserial", "nomodule",
    "123456789", "0123456789", "1234567890", "pcmieru", "debian", "localhost",
}

# Between the characters of an identifier: "AB-12 34", "00:11:22".
GAP = r"[\W_]{0,3}"


def variants(raw):
    """The ways one identifier can be written, normalized."""
    raw = str(raw).strip()
    marker = collector.normalize(re.sub(r"(?i)^(0x|naa\.|eui\.)", "", raw))
    if len(marker) < 4 or len(set(marker)) < 2 or marker in PLACEHOLDERS or not marker.strip("0f"):
        return set()
    found = {marker, marker[::-1]}
    pairs = [marker[i:i + 2] for i in range(0, len(marker), 2)]
    if len(marker) >= 6:
        # ATA identify data swaps the two characters of every word.
        found.add("".join(pair[::-1] for pair in pairs))
        # As the bytes of the text in hex, the way an NVMe wwid has it.
        found.add(raw.encode("utf-8").hex())
        if len(marker) % 2 == 0 and re.fullmatch(r"[0-9a-f]+", marker):
            found.add("".join(reversed(pairs)))
    if re.fullmatch(r"[0-9a-f]{32}", marker):
        # SMBIOS stores the first three parts of a UUID with the bytes turned around.
        def turn(part):
            return "".join(reversed([part[i:i + 2] for i in range(0, len(part), 2)]))
        found.add(turn(marker[:8]) + turn(marker[8:12]) + turn(marker[12:16]) + marker[16:])
    return found


HEX = "[0-9a-f]"
# Where a group is named "hide", only that part is hidden.
PATTERNS = [re.compile(p, re.I) for p in (
    # UUID, and 32 hex digits without the dashes.
    rf"(?<!{HEX}){HEX}{{8}}(?:[-_]?{HEX}{{4}}){{3}}[-_]?{HEX}{{12}}(?!{HEX})",
    # MAC and EUI-64.
    rf"(?<!{HEX}){HEX}{{2}}([:-])(?:{HEX}{{2}}\1){{4,6}}{HEX}{{2}}(?!{HEX})",
    rf"(?<![0-9a-f.])(?:{HEX}{{4}}\.){{2}}{HEX}{{4}}(?![0-9a-f.])",
    rf"(?:enx|wlx|wwx){HEX}{{12}}",
    # IPv6.
    r"(?<![0-9a-z:])(?:(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{1,4}"
    r"|(?:[0-9a-f]{1,4}:){1,6}:(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,5})?"
    r"|::[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,5})(?![0-9a-z:])",
    # World wide names.
    rf"(?<![a-z0-9])(?:naa|eui|nguid|wwn|wwid)[._:=\- ]{{1,3}}(?:0x)?{HEX}{{12,}}",
    rf"(?<![0-9a-z])(?:0x)?5{HEX}{{15}}(?!{HEX})",
    r"(?<![a-z0-9])t10\.[^\"'\n]*",
    # An NVMe qualified name, or a wwid made from the serial number.
    r"nqn\.\d{4}-\d{2}\.[^\s\"']+",
    rf"nvme\.{HEX}{{4}}-[^\s\"']+",
    # Windows product key.
    r"(?<![a-z0-9-])(?:[a-z0-9]{5}-){4}[a-z0-9]{5}(?![a-z0-9-])",
    # What follows a word that announces a name or number.
    r"(?:serial(?:[ _]?(?:number|num|no\.?|#))?|(?<![a-z])s/n|(?<![a-z])sn(?![a-z])|asset[ _-]?tag)"
    r"\s*(?:[:=#]|\bis\b)\s*(?P<hide>[^\s,;]{4,})",
    r"(?:PARTUUID|UUID|PARTLABEL|LABEL)=(?P<hide>\"[^\"]*\"|[^\s,]+)",
    r"by-(?:uuid|partuuid|label|partlabel|id)/(?P<hide>[^\s,\"']+)",
    r"(?:device|volume) label[\s:]+(?P<hide>\"[^\"]*\"|'[^']*'|\S+)",
    r"(?<![a-z])b?ssid(?![a-z])\s*[:=]?\s*(?P<hide>\"[^\"]*\"|'[^']*'|\S+)",
    r"host ?name\s*[:=]\s*(?P<hide>\S+)",
)] + [collector.MAIL]

IPV4 = re.compile(r"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")
# Four numbers after these words, or in a field of this name, are a version and not an address.
VERSION_BEFORE = re.compile(r"(?i)(?<![a-z])(?:version|ver\.?|v|rev\.?|revision|firmware|fw|bios)[\s:=]*$")
VERSION_KEYS = re.compile(r"(?i)version|firmware|revision|^fr$")


class Redactor:
    def __init__(self, identifiers=()):
        self.markers, self.pattern = set(), None
        self.add(identifiers)

    def add(self, identifiers):
        for raw in identifiers:
            if raw is not None:
                self.markers |= variants(raw)
        self.pattern = None

    def known(self):
        if self.pattern is None:
            parts = []
            for marker in sorted(self.markers, key=lambda m: (-len(m), m)):
                spelled = GAP.join(map(re.escape, marker))
                # A short one inside a longer word is a coincidence.
                parts.append(spelled if len(marker) >= 6 else rf"(?<![^\W_]){re.escape(marker)}(?![^\W_])")
            self.pattern = re.compile("|".join(parts) or r"(?!)", re.I)
        return self.pattern

    def text(self, text, version=False):
        text = unicodedata.normalize("NFKC", text)
        # All places are found in the unchanged text, so one match cannot leave half of another behind.
        spans = []
        pattern, at = self.known(), 0
        while match := pattern.search(text, at):
            spans.append(match.span())
            at = match.start() + 1
        for pattern in PATTERNS:
            for match in pattern.finditer(text):
                spans.append(match.span("hide" if "hide" in pattern.groupindex else 0))
        if not version:
            spans += [m.span() for m in IPV4.finditer(text) if not VERSION_BEFORE.search(text[:m.start()])]
        if not spans:
            return text
        merged = []
        for start, end in sorted(spans):
            if merged and start <= merged[-1][1]:
                merged[-1][1] = max(merged[-1][1], end)
            else:
                merged.append([start, end])
        out, at = [], 0
        for start, end in merged:
            out += [text[at:start], HIDDEN]
            at = end
        return "".join(out) + text[at:]

    def tree(self, node, version=False):
        """A copy of a JSON tree with every text cleaned and every field of an identity name dropped.

        Text by text, so a replacement can never break the form of the file."""
        if isinstance(node, dict):
            out = {}
            for key, value in node.items():
                key = str(key)
                if IDENTITY_KEYS.search(key):
                    continue
                name, number = self.text(key), 2
                while name in out:
                    name, number = f"{self.text(key)} {number}", number + 1
                out[name] = self.tree(value, version or bool(VERSION_KEYS.search(key)))
            return out
        if isinstance(node, (list, tuple)):
            return [self.tree(item, version) for item in node]
        if node is None or isinstance(node, bool):
            return node
        if isinstance(node, (int, float)):
            if isinstance(node, float) and not math.isfinite(node):
                return None
            digits = str(node)
            return HIDDEN if len(digits) >= 6 and digits in self.markers else node
        return self.text(str(node), version)


def from_report(data):
    """The identifiers in a JSON report of smartctl or nvme-cli, or in the rows of dmidecode."""
    yield from collector.identity_values(data)
    if isinstance(data, list):
        for item in data:
            yield from from_report(item)
    elif isinstance(data, dict):
        for key, value in data.items():
            low = str(key).lower()
            if low in ("sn", "fguid", "subnqn") and isinstance(value, (str, int)):
                yield str(value)
            # World wide names come as numbers in parts.
            if low == "wwn" and isinstance(value, dict):
                parts = [value.get(name) for name in ("naa", "oui", "id")]
                if all(type(p) is int for p in parts):
                    yield f"{parts[0]:x}{parts[1]:06x}{parts[2]:09x}"
            if low == "eui64" and isinstance(value, dict):
                parts = [value.get(name) for name in ("oui", "ext_id")]
                if all(type(p) is int for p in parts):
                    yield f"{parts[0]:06x}{parts[1]:010x}"
            yield from from_report(value)


def from_sysfs(session):
    """The identifiers that /sys, /proc and /etc of this PC hold."""
    found = []

    def take(path):
        value = session.read(path)
        if value:
            found.append(value.strip(" \0"))
        return value

    for name in ("/proc/sys/kernel/hostname", "/etc/hostname", "/etc/machine-id", "/proc/sys/kernel/random/boot_id"):
        take(name)
    for name in ("product_serial", "product_uuid", "board_serial", "chassis_serial", "chassis_asset_tag",
                 "board_asset_tag"):
        take("/sys/class/dmi/id/" + name)
    for base, names in (
            ("/sys/class/net", ("address",)),
            ("/sys/class/bluetooth", ("address",)),
            ("/sys/class/ieee80211", ("macaddress",)),
            ("/sys/class/nvme", ("serial", "subsysnqn")),
            ("/sys/class/nvme-subsystem", ("serial", "subsysnqn")),
            ("/sys/class/power_supply", ("serial_number",)),
            ("/sys/bus/usb/devices", ("serial",)),
            ("/sys/class/block", ("device/serial", "device/wwid", "wwid", "device/nguid", "device/eui", "device/cid",
                                  "nguid", "eui", "uuid"))):
        for entry in session.path(base).glob("*"):
            for name in names:
                value = take(f"{base}/{entry.name}/{name}")
                # "t10.ATA   model   serial": the serial number alone is what other reports show.
                if value and value.startswith("t10."):
                    found.append(value.split()[-1])
    for page in session.path("/sys/class/block").glob("*/device/vpd_pg80"):
        try:
            found.append(page.read_bytes()[4:].decode("ascii", errors="ignore").strip(" \0"))
        except OSError:
            pass
    return found
