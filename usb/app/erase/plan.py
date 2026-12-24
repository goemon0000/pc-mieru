"""Which way a drive can be erased (docs/SPEC-USB-TOOLS.md 5). Calculation only: nothing here touches a device.

None means "could not be read" everywhere, and is always treated as the less favourable value."""
import re
import struct

PURGE, CLEAR = "purge", "clear"


def method(key, category, zero=False):
    """zero: the whole drive must read 0x00 afterwards. The others leave values the standards do not fix."""
    return {"id": key, "category": category, "zero": zero}


# --- Facts from the output of commands ---

def parse_istdout(text):
    """The 256 IDENTIFY words of `hdparm --Istdout`, or None."""
    words = []
    for line in text.splitlines():
        parts = line.split()
        if parts and all(re.fullmatch(r"[0-9a-fA-F]{4}", part) for part in parts):
            words += [int(part, 16) for part in parts]
    return words if len(words) == 256 else None


def ata_text(words, start, stop):
    raw = b"".join(word.to_bytes(2, "big") for word in words[start:stop])
    return raw.decode("ascii", "replace").strip(" \0")


def ata_facts(words):
    sanitize = bool(words[59] & 0x1000)
    security = words[128]
    lba48 = words[83] & 0xC400 == 0x4400
    sectors = sum(words[100 + n] << 16 * n for n in range(4)) if lba48 else words[60] | words[61] << 16
    rotation = words[217]
    erase = words[90] if security & 0x20 else words[89]
    return {
        "model": ata_text(words, 27, 47), "serial": ata_text(words, 10, 20),
        "wwn": "".join(f"{word:04x}" for word in words[108:112]) if any(words[108:112]) else None,
        "sectors": sectors,
        "media": "ssd" if rotation == 1 else "hdd" if 0x0401 <= rotation <= 0xFFFE else None,
        "sanitize": {"block": sanitize and bool(words[59] & 0x8000), "crypto": sanitize and bool(words[59] & 0x2000),
                     "overwrite": sanitize and bool(words[59] & 0x4000)},
        "security": {"supported": bool(words[82] & 0x0002 and security & 0x01), "enabled": bool(security & 0x02),
                     "locked": bool(security & 0x04), "frozen": bool(security & 0x08),
                     "expired": bool(security & 0x10), "enhanced": bool(security & 0x20)},
        "eraseMinutes": 2 * (erase & (0x7FFF if erase & 0x8000 else 0x00FF)) or None,
        "tcgSupported": words[48] & 0xC001 == 0x4001,
        "hpaSupported": bool(words[82] & 0x0400), "dcoSupported": bool(words[83] & 0x0800),
        "amaSupported": bool(words[119] & 0x0100),
    }


def parse_hpa(text, ama_supported):
    """(HPA present, AMA present) from `hdparm -N`. None: unknown."""
    found = re.search(r"max sectors\s*=\s*(\d+)/(\d+),\s*([^\n]*)", text)
    if not found or "invalid" in found[3]:
        return None, None if ama_supported else False
    hidden = int(found[1]) < int(found[2])
    ama = re.match(r"ACCESSIBLE MAX ADDRESS (enabled|disabled)", found[3].strip())
    if ama_supported:
        return hidden, hidden or ama[1] == "enabled" if ama else None
    return hidden, False


def parse_dco(text, sectors):
    """True when `hdparm --dco-identify` reports more sectors than the drive shows. None: unknown."""
    found = re.search(r"Real max sectors:\s*(\d+)", text)
    return int(found[1]) > sectors if found else None


def parse_sanitize_status(text):
    """`hdparm --sanitize-status` as {"state": idle|frozen|inProgress|None, "ok": bool, "percent"}."""
    # A failed sanitize has no "State:" line: hdparm says it as an error.
    if "Drive in SD3" in text or "Last Sanitize Command completed unsuccessfully" in text:
        return {"state": "failed", "ok": False, "percent": None}
    state = re.search(r"State:\s*SD([012])", text)
    percent = re.search(r"Progress:.*\((\d+)%\)", text)
    return {"state": ("idle", "frozen", "inProgress")[int(state[1])] if state else None,
            "ok": "Completed Without Error" in text, "percent": int(percent[1]) if percent else None}


def nvme_controller(data):
    """Fields of the 4096 bytes of `nvme id-ctrl -b`, or None."""
    if len(data) < 4096:
        return None
    oacs = struct.unpack_from("<H", data, 256)[0]
    sanicap = struct.unpack_from("<I", data, 328)[0]
    return {"serial": data[4:24].decode("ascii", "replace").strip(" \0"),
            "model": data[24:64].decode("ascii", "replace").strip(" \0"),
            "security": bool(oacs & 1), "format": bool(oacs & 2), "namespaceManagement": bool(oacs & 8),
            "sanitize": {"crypto": bool(sanicap & 1), "block": bool(sanicap & 2), "overwrite": bool(sanicap & 4)},
            "namespaces": struct.unpack_from("<I", data, 516)[0], "fna": data[524]}


def nvme_lbaf(data):
    """The LBA format in use, from `nvme id-ns -b`. Format must repeat it, or the block size changes."""
    return (data[26] & 0x0F) | (data[26] >> 1 & 0x30) if len(data) >= 4096 else None


def parse_sanitize_log(data):
    if len(data) < 8:
        return None
    progress, status, command = struct.unpack_from("<HHI", data, 0)
    return {"sstat": status & 7, "action": command & 7, "percent": progress * 100 // 65536,
            "state": "inProgress" if status & 7 == 2 else "failed" if status & 7 == 3 else "idle"}


def parse_security_recv(data):
    """The bytes of `nvme security-recv --raw-binary`, which prints a line of text before them."""
    head, _, rest = data.partition(b"\n")
    return rest if head == b"NVME Security Receive Command Success" else data


def security_protocols(data):
    """The protocols that security protocol 00h lists. None when the answer is not that list."""
    if len(data) < 8 or any(data[:6]):
        return None
    length = int.from_bytes(data[6:8], "big")
    found = data[8:8 + length]
    # The list always names protocol 00h itself.
    return set(found) if length <= len(data) - 8 and 0 in found else None


def discovery_locking(data):
    """Locking Enabled of a TCG Level 0 Discovery answer. None when the answer is not one."""
    if len(data) < 48:
        return None
    end = 4 + int.from_bytes(data[:4], "big")
    if not 48 <= end <= len(data):
        return None
    at = 48
    while at + 4 <= end:
        if int.from_bytes(data[at:at + 2], "big") == 0x0002:
            return bool(data[at + 4] & 0x02) if at + 4 < end else None
        at += 4 + data[at + 3]
    return False


def emmc_secure(text):
    """True when `mmc extcsd read` says both secure erase and sanitize are supported."""
    found = re.search(r"SEC_FEATURE_SUPPORT\D*?0x([0-9a-fA-F]+)", text)
    return int(found[1], 16) & 0x41 == 0x41 if found else None


# --- Decisions ---

def power_confirm(power):
    """What only the person at the PC can tell: a chassis that says nothing, no battery and no AC adapter to read."""
    asks = power["portable"] is None and power["battery"] is False and power["acOnline"] is None
    return ["mainsPower"] if asks else []


def power_refused(power):
    """Losing power in the middle can leave a drive locked or unusable."""
    return not (power["acOnline"] is True or (power["portable"] is False and power["battery"] is False)
                or power_confirm(power))


def refusals(facts, power):
    found = []
    connection = facts.get("connection")
    if facts.get("boot"):
        found.append("boot")
    if connection == "usb":
        found.append("usb")
    elif connection == "raid":
        found.append("raid")
    elif connection not in ("pcie", "sata", "mmc"):
        found.append("unreachable")
    if facts.get("removable") is not False:
        found.append("removable")
    if facts.get("inUse") is None:
        found.append("useUnknown")
    elif facts["inUse"]:
        found.append("inUse")
    # A drive that cannot be reached this way is not asked anything, so its missing facts say nothing more.
    if connection not in ("pcie", "sata", "mmc"):
        pass
    elif facts.get("missingTool"):
        found.append("noTool")
    elif facts.get("unreadable") or not all(facts.get(key) for key in ("model", "serial", "bytes", "dev", "nodes")):
        found.append("unreadable")
    else:
        if facts.get("tcgLocking") is None:
            found.append("tcgUnknown")
        elif facts["tcgLocking"]:
            found.append("tcg")
        if (facts.get("security") or {}).get("locked"):
            found.append("locked")
        if facts.get("sanitizeState") == "inProgress":
            found.append("sanitizing")
    if power_refused(power):
        found.append("power")
    return found


def candidates(facts, notes):
    kind = facts["kind"]
    sanitize = facts.get("sanitize") or {}
    state = facts.get("sanitizeState")
    usable = state in ("idle", "failed")
    if any(sanitize.values()):
        if state == "frozen":
            notes.append("sanitizeFrozen")
        elif not usable:
            notes.append("sanitizeUnknown")
    found = []
    if kind == "nvme":
        if usable and sanitize.get("block"):
            found.append(method("nvme-sanitize-block", PURGE))
        if usable and sanitize.get("crypto"):
            found.append(method("nvme-sanitize-crypto", PURGE))
        several = len(facts["nodes"]) > 1
        # FNA bit 3: the all-namespaces ID is not accepted, so several namespaces cannot be formatted at once.
        if (facts.get("format") and facts.get("lbaf") is not None and facts.get("fna") is not None
                and not (several and facts["fna"] & 0x08)):
            found.append(method("nvme-format", CLEAR))
        found.append(method("overwrite", CLEAR, zero=True))
    elif kind == "ata":
        media = facts.get("media")
        if media is None:
            notes.append("mediaUnknown")
        if media != "hdd":
            if usable and sanitize.get("block"):
                found.append(method("ata-sanitize-block", PURGE))
            if usable and sanitize.get("crypto"):
                found.append(method("ata-sanitize-crypto", PURGE))
        if media != "ssd" and usable and sanitize.get("overwrite"):
            found.append(method("ata-sanitize-overwrite", PURGE, zero=True))
        security = facts.get("security") or {}
        if media == "ssd" and security.get("supported") and security.get("enhanced"):
            if security.get("frozen"):
                notes.append("frozen")
            elif security.get("enabled"):
                notes.append("passwordSet")
            elif not security.get("expired"):
                found.append(method("ata-secure-erase", CLEAR))
        found.append(method("overwrite", CLEAR, zero=True))
    else:
        if facts.get("emmcSecure"):
            found.append(method("emmc-secure-erase", None))
        found.append(method("overwrite", CLEAR, zero=True))
    if state == "failed":
        # The drive refuses reads and writes until a sanitize succeeds.
        notes.append("sanitizeFailed")
        found = [one for one in found if "sanitize" in one["id"]]
    return found


def hidden_areas(facts):
    """False only when every hidden area is known to be absent."""
    values = [(facts.get("hidden") or {}).get(key) for key in ("hpa", "dco", "ama")]
    return True if True in values else None if None in values else False


def releasable(facts, refused):
    """An ATA password this program may try to remove. It knows only its own, so the try can fail."""
    security = facts.get("security") or {}
    return (facts["kind"] == "ata" and not set(refused) - {"locked"}
            and bool(security.get("enabled") or security.get("locked"))
            and not security.get("frozen") and not security.get("expired"))


def make_plan(facts, power):
    notes = []
    refused = refusals(facts, power)
    methods = [] if refused else candidates(facts, notes)
    if not refused and not methods:
        refused = ["noMethod"]
    if not refused:
        hidden = hidden_areas(facts)
        if hidden is not False:
            notes.append("hidden" if hidden else "hiddenUnknown")
            # An overwrite that may not reach all user areas is not a Clear.
            methods = [{**one, "category": None} if one["id"] == "overwrite" else one for one in methods]
        if facts["kind"] == "nvme":
            notes.append("allNamespaces")
            if facts.get("unseenNamespaces") is not False:
                notes.append("unseenNamespaces")
        if facts["kind"] == "emmc":
            notes.append("emmcBoot")
        if any(one["id"] == "overwrite" for one in methods):
            notes.append("overwriteReach")
    return {"refusals": refused, "methods": methods, "notes": notes,
            "confirm": [] if refused else power_confirm(power), "release": releasable(facts, refused)}
