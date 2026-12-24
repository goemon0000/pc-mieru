"""How this PC would start: partitions of the drives, UEFI boot entries, and a few things to check.

Nothing is mounted (replaying a journal writes to the drive). The disks are opened read-only and only the
partition tables and the first blocks of each file system are read. Labels, UUIDs and file names are never kept."""
import errno
import os
import re
import struct
import uuid
import zlib

from session import collector

KEY, KIND, AUTO, GROUP = "boot", None, False, "more"

EFI_GLOBAL = "8be4df61-93ca-11d2-aa0d-00e098032b8c"
GPT_ROLES = {uuid.UUID(k).bytes_le: v for k, v in (
    ("c12a7328-f81f-11d2-ba4b-00a0c93ec93b", "efiSystem"),
    ("e3c9e316-0b5c-4db8-817d-f92df00215ae", "microsoftReserved"),
    ("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7", "data"),
    ("de94bba4-06d1-4d40-a16a-bfd50179d6ac", "windowsRecovery"),
    ("0fc63daf-8483-4772-8e79-3d69d8477de4", "linux"),
    ("4f68bce3-e8cd-4db1-96e7-fbcaf984b709", "linux"),
    ("e6d6d379-f507-44c2-a23c-238f2a3df928", "linux"),
    ("ca7d7ccb-63ed-4c53-861c-1742536059cc", "linux"),
    ("0657fd6d-a4ab-43c4-84e5-0933c84b4f4f", "swap"),
    ("7c3457ef-0000-11aa-aa11-00306543ecac", "apple"),
    ("48465300-0000-11aa-aa11-00306543ecac", "apple"),
    ("21686148-6449-6e6f-744e-656564454649", "biosBoot"),
    ("af9b60a0-1431-4f62-bc68-3311714a69ad", "dynamic"),
    ("e75caf8f-f680-4cee-afa3-b001e56efc2d", "storageSpaces"))}
MBR_ROLES = {0x07: "data", 0x0B: "data", 0x0C: "data", 0x0E: "data", 0x27: "windowsRecovery", 0x42: "dynamic",
             0x82: "swap", 0x83: "linux", 0x8E: "linux", 0xEF: "efiSystem", 0xAF: "apple"}
EXTENDED = (0x05, 0x0F, 0x85)
ROLES = {"efiSystem": ("EFI システム（起動用）", "EFI system (for starting)"),
         "microsoftReserved": ("Microsoft の予約", "Microsoft reserved"),
         "data": ("データ・システム", "Data or system"),
         "windowsRecovery": ("回復用", "Recovery"),
         "linux": ("Linux", "Linux"), "swap": ("Linux の退避", "Linux swap"), "apple": ("Apple", "Apple"),
         "biosBoot": ("起動用（BIOS）", "BIOS boot"), "dynamic": ("ダイナミック ディスク", "Dynamic disk"),
         "storageSpaces": ("記憶域スペース", "Storage Spaces"), "other": ("そのほか", "Other")}
FILESYSTEMS = {"ntfs": "NTFS", "bitlocker": "BitLocker", "fat32": "FAT32", "fat": "FAT", "exfat": "exFAT",
               "refs": "ReFS", "ext": "ext", "xfs": "XFS", "btrfs": "Btrfs", "luks": "LUKS", "swap": "swap",
               "lvm": "LVM", "apfs": "APFS", "hfsplus": "HFS+", "raidMember": "RAID"}
SYSTEMS = {"ntfs", "bitlocker", "ext", "xfs", "btrfs", "luks", "lvm", "apfs", "hfsplus", "raidMember"}
ADVICE = {
    "copy": ("大事なデータがある場合は、修復の道具を使う前に、別の場所へ写すことを先に考えてください。",
             "If there is data you need, think about copying it elsewhere before using any repair tool."),
    "biosSees": ("BIOS の画面で、内蔵ドライブが見えているか確かめる。",
                 "Check in the BIOS screen that the built-in drive is listed."),
    "storageMode": ("BIOS のストレージの設定（RAID・Intel VMD・RST）を確かめる。Windows が入ったまま変えると起動しなくなることがあります。",
                    "Check the storage setting in the BIOS (RAID, Intel VMD, RST). Changing it can stop an installed Windows from starting."),
    "cable": ("内蔵ドライブの接続を確かめる。", "Check the connection of the built-in drive."),
    "bootOrder": ("BIOS の起動の順で、使いたいドライブが先にあるか確かめる。",
                  "Check in the BIOS that the drive to start from comes first."),
    "bootMode": ("BIOS の起動の方式（UEFI か互換か）が、ドライブの作りに合っているか確かめる。",
                 "Check that the start mode in the BIOS (UEFI or legacy) suits how the drive is set up."),
    "noSystem": ("起動できそうな区画が見当たりません。消去済みか、システムの入れ直しが要る状態かもしれません。",
                 "No partition that looks startable. The drive may be erased, or the system may need to be installed again."),
    "repair": ("書き込みが途中で終わった印があります。Windows の修復やディスクの検査を試す。",
               "A drive was not closed properly. Try the repair and disk check of the system."),
    "bitlocker": ("BitLocker の区画があります。回復キーが要る場合があります。Microsoft アカウントで確認できます。",
                  "There is a BitLocker partition. A recovery key may be needed; look in the Microsoft account."),
    "watch": ("この USB を抜いて電源を入れ直し、どの画面で止まるか、何と表示されるかを控える。",
              "Remove this USB, start again, and note the screen where it stops and what it says."),
}
TEXT = {
    "boot.title": ("起動の様子", "How this PC starts"),
    "boot.about": ("ドライブの区画と起動の順を読み、起動しないときに確かめる事を並べます。読むだけで、何も直しません。",
                   "Reads the partitions and the boot order and lists things to check. Only reads; repairs nothing."),
    "boot.reading": ("ドライブの先頭を読んでいます", "Reading the start of the drives"),
    "boot.mode": ("この USB の起動の方式", "How this USB was started"),
    "boot.uefi": ("UEFI", "UEFI"),
    "boot.legacy": ("互換（レガシー／CSM）", "Legacy (CSM)"),
    "boot.secure": ("セキュアブート", "Secure Boot"),
    "boot.on": ("有効", "On"), "boot.off": ("無効", "Off"), "boot.unknown": ("分からない", "Unknown"),
    "boot.drive": ("内蔵ドライブ {n}（{size}・{name}）", "Built-in drive {n} ({size}, {name})"),
    "boot.noDrive": ("内蔵ドライブが見つかりません。", "No built-in drive was found."),
    "boot.gpt": ("GPT", "GPT"), "boot.mbr": ("MBR", "MBR"),
    "boot.none": ("区画の表なし", "No partition table"),
    "boot.filesystem": ("区画に分けずに使用", "Used without partitions"),
    "boot.damaged": ("区画の表が壊れている可能性", "The partition table may be damaged"),
    "boot.readError": ("読み取りエラー", "Read error"),
    "boot.unreadable": ("読めませんでした", "Could not be read"),
    "boot.partition": ("　区画 {n}  {fs}  {size}", "  Partition {n}  {fs}  {size}"),
    "boot.unformatted": ("中身の形式は不明", "unknown format"),
    "boot.dirty": ("書き込み途中の印", "not closed properly"),
    "boot.windows": ("　Windows が入っていた可能性があります", "  Windows may be installed here"),
    "boot.entry": ("起動の順 {n}: {name}", "Boot order {n}: {name}"),
    "boot.found": ("ドライブあり", "Drive present"),
    "boot.missing": ("ドライブが見当たらない", "Drive not found"),
    "boot.inactive": ("無効の項目", "Disabled entry"),
    "boot.noOrder": ("起動の順は読めませんでした。", "The boot order could not be read."),
    "boot.raid": ("RAID・Intel VMD の種類の装置", "RAID or Intel VMD controller"),
    "boot.hidden": ("中が見えないドライブ・装置", "Drives or controllers that cannot be seen into"),
    "boot.count": ("{n} 個", "{n}"),
    "boot.advice": ("確かめるとよい事", "Things to check"),
    **{f"boot.role_{k}": v for k, v in ROLES.items()},
    **{f"boot.advice_{k}": v for k, v in ADVICE.items()},
}


def u(data, at, size):
    """A little-endian number, or None when the data ends before it."""
    part = data[at:at + size]
    return int.from_bytes(part, "little") if len(part) == size else None


def ntfs_dirty(read, start, head):
    """The dirty flag of $Volume, MFT record 3. None when it cannot be found."""
    sector, per_cluster, cluster, raw = u(head, 11, 2), u(head, 13, 1), u(head, 48, 8), u(head, 64, 1)
    if sector not in (512, 1024, 2048, 4096) or not per_cluster or cluster is None or raw is None:
        return None
    if per_cluster > 128:
        per_cluster = 1 << min(256 - per_cluster, 16)
    size = 1 << min(256 - raw, 16) if raw > 127 else raw * per_cluster * sector
    if size not in (1024, 2048, 4096) or cluster * per_cluster * sector > 1 << 60:
        return None
    record = bytearray(read(start + cluster * per_cluster * sector + 3 * size, size))
    if len(record) != size or record[:4] != b"FILE":
        return None
    # The last two bytes of each 512-byte block are swapped out on disk.
    array, number = u(record, 4, 2), u(record, 6, 2)
    if array + number * 2 > size:
        return None
    for i in range(1, min(number, size // 512 + 1)):
        record[i * 512 - 2:i * 512] = record[array + i * 2:array + i * 2 + 2]
    at = u(record, 20, 2)
    while at + 24 <= size:
        kind, length = u(record, at, 4), u(record, at + 4, 4)
        if kind == 0xFFFFFFFF or length < 24:
            break
        if kind == 0x70 and record[at + 8] == 0:
            flags = u(record, at + u(record, at + 20, 2) + 10, 2)
            return None if flags is None else bool(flags & 1)
        at += length
    return None


def filesystem(read, start):
    """(name, dirty) of what begins at this byte. dirty is None where it cannot be told."""
    head = read(start, 4608)
    if head[3:11] == b"-FVE-FS-":
        return "bitlocker", None
    if head[3:11] == b"NTFS    ":
        return "ntfs", ntfs_dirty(read, start, head)
    if head[3:11] == b"EXFAT   ":
        flags = u(head, 106, 2)
        return "exfat", None if flags is None else bool(flags & 2)
    if head[3:7] == b"ReFS":
        return "refs", None
    if head[82:90] == b"FAT32   ":
        sector, reserved = u(head, 11, 2), u(head, 14, 2)
        table = read(start + sector * reserved + 4, 4) if sector and reserved else b""
        entry = u(table, 0, 4)
        # Linux marks the boot sector, Windows clears a bit of the second FAT entry.
        return "fat32", bool(u(head, 65, 1) & 1) or (entry is not None and not entry & 0x08000000)
    if head[54:57] == b"FAT":
        return "fat", bool(u(head, 37, 1) & 1)
    if u(head, 1080, 2) == 0xEF53:
        state, incompatible = u(head, 1082, 2), u(head, 1120, 4)
        return "ext", None if incompatible is None else not state & 1 or bool(state & 2) or bool(incompatible & 4)
    for name, at, magic in (("xfs", 0, b"XFSB"), ("luks", 0, b"LUKS\xba\xbe"), ("swap", 4086, b"SWAPSPACE2"),
                            ("lvm", 512, b"LABELONE"), ("apfs", 32, b"NXSB"), ("hfsplus", 1024, b"H+\0\4"),
                            ("raidMember", 4096, b"\xfc\x4e\x2b\xa9")):
        if head[at:at + len(magic)] == magic:
            return name, None
    if read(start + 0x10040, 8) == b"_BHRfS_M":
        return "btrfs", None
    return None, None


def gpt(read, sector, lba):
    """The entries of the GPT whose header is at this block, or None when the header or the list is damaged."""
    header = read(lba * sector, sector)
    size = u(header, 12, 4)
    if header[:8] != b"EFI PART" or size is None or not 92 <= size <= len(header):
        return None
    if zlib.crc32(header[:16] + bytes(4) + header[20:size]) != u(header, 16, 4):
        return None
    first, number, each = u(header, 72, 8), u(header, 80, 4), u(header, 84, 4)
    if not 128 <= each <= 4096 or number * each > 1 << 20 or first > 1 << 50:
        return None
    table = read(first * sector, number * each)
    if len(table) != number * each or zlib.crc32(table) != u(header, 88, 4):
        return None
    found = []
    for i in range(number):
        entry = table[i * each:i * each + each]
        if any(entry[:16]):
            begin, last = u(entry, 32, 8), u(entry, 40, 8)
            found.append({"number": i + 1, "start": begin * sector, "size": max(0, last - begin + 1) * sector,
                          "role": GPT_ROLES.get(entry[:16], "other"), "signature": entry[16:32], "active": False})
    return found


def layout(read, sector, capacity):
    """{"table", "damaged", "partitions", "signature"} of one disk."""
    result = {"table": "none", "damaged": False, "partitions": [], "signature": None}
    first = read(0, 512)
    if filesystem(read, 0)[0]:
        result["table"] = "filesystem"
        return result
    entries = [first[446 + 16 * i:462 + 16 * i] for i in range(4)]
    valid = first[510:512] == b"\x55\xaa" and all(len(e) == 16 and e[0] in (0, 0x80) for e in entries)
    if (valid and any(e[4] == 0xEE for e in entries)) or read(sector, 8) == b"EFI PART":
        result["table"] = "gpt"
        found = gpt(read, sector, 1)
        if found is None:
            result["damaged"] = True
            found = gpt(read, sector, capacity // sector - 1) if capacity >= sector * 2 else None
        result["partitions"] = found or []
    elif valid:
        result["signature"] = first[440:444]

        def add(number, entry, base):
            begin, length = base + u(entry, 8, 4), u(entry, 12, 4)
            result["partitions"].append({"number": number, "start": begin * sector, "size": length * sector,
                                         "role": MBR_ROLES.get(entry[4], "other"), "signature": None,
                                         "active": entry[0] == 0x80})

        for i, entry in enumerate(entries):
            if not entry[4] or not u(entry, 12, 4):
                continue
            result["table"] = "mbr"
            if entry[4] not in EXTENDED:
                add(i + 1, entry, 0)
                continue
            outer, at, seen, number = u(entry, 8, 4), u(entry, 8, 4), set(), 5
            while at not in seen and len(seen) < 64:
                seen.add(at)
                record = read(at * sector, 512)
                if record[510:512] != b"\x55\xaa":
                    result["damaged"] = True
                    break
                logical, following = record[446:462], record[462:478]
                if logical[4] and u(logical, 12, 4):
                    add(number, logical, at)
                    number += 1
                if following[4] not in EXTENDED:
                    break
                at = outer + u(following, 8, 4)
    if any(p["start"] + p["size"] > capacity for p in result["partitions"]):
        result["damaged"] = True
    return result


def scan_disk(session, name, capacity):
    """Opens the whole disk read-only. No partition device is opened."""
    sector = int(session.read(f"/sys/class/block/{name}/queue/logical_block_size", "512"))
    if sector not in (512, 1024, 2048, 4096):
        sector = 512
    fd = os.open(session.path(f"/dev/{name}"), os.O_RDONLY | getattr(os, "O_BINARY", 0))
    try:
        def read(at, size):
            if not 0 <= at < capacity:
                return b""
            os.lseek(fd, at, os.SEEK_SET)
            return os.read(fd, min(size, capacity - at))

        result = layout(read, sector, capacity)
        if result["table"] == "filesystem":
            result["partitions"] = [{"number": 0, "start": 0, "size": capacity, "role": "other",
                                     "signature": None, "active": False}]
        for part in result["partitions"]:
            part["filesystem"], part["dirty"] = filesystem(read, part["start"])
        return result
    finally:
        os.close(fd)


def disks(session):
    """[(name, capacity in bytes, built into this PC)] of everything that can hold partitions."""
    found = []
    for entry in sorted(session.path("/sys/class/block").glob("*")):
        name, base = entry.name, f"/sys/class/block/{entry.name}"
        if (entry / "partition").exists() or re.fullmatch(
                r"(?:dm-|loop|zram|ram|md|sr|fd|nbd|rbd)\d+|mmcblk\d+(?:boot\d+|rpmb)", name):
            continue
        size = session.read(base + "/size", "0")
        capacity = int(size) * 512 if size.isdigit() else 0
        parts = entry.resolve().parts
        if not capacity or "virtual" in parts:
            continue
        internal = not (name == session.boot_disk or session.read(base + "/removable") == "1"
                        or any(re.fullmatch(r"usb\d+", p) for p in parts)
                        or name.startswith("mmcblk") and session.read(base + "/device/type") in ("SD", "SDcombo"))
        found.append((name, capacity, internal))
    return found


def secrets(session):
    """Serial numbers and addresses that a firmware may have put into the name of a boot entry."""
    found = set(session.identifiers)
    for pattern in ("sys/class/block/*/device/serial", "sys/class/block/*/device/wwid", "sys/class/nvme/*/serial",
                    "sys/class/net/*/address", "sys/bus/usb/devices/*/serial", "sys/class/dmi/id/*_serial",
                    "sys/class/block/*/device/vpd_pg80"):
        for path in session.root.glob(pattern):
            try:
                raw = path.read_bytes()
            except OSError:
                continue
            if path.name == "vpd_pg80":
                raw = raw[4:]
            found.add(collector.normalize(raw.decode("ascii", errors="ignore")))
    return {s for s in found if len(s) >= 5}


def safe_name(name, hidden):
    name = "".join(c for c in name if c.isprintable())[:200]
    name = re.sub(r"(?i)\{?[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}\}?|(?:[\da-f]{2}[:-]){5}[\da-f]{2}|"
                  r"\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:MAC|SN|S/N|serial)\s*[:=]\s*\S+", "…", name)
    # Anything that looks like a serial number goes, even when it was not read from this PC.
    name = " ".join("…" if sum(c.isdigit() for c in word) >= 4 and sum(c.isalnum() for c in word) >= 8
                    or re.search(r"(?i)[\da-f]{12}", word) else word for word in name.split())
    if any(s in collector.normalize(name) for s in hidden) or collector.PATHS.search(name) or collector.MAIL.search(name):
        return "…"
    return name[:60]


def variable(session, name):
    """An EFI variable without its four bytes of attributes, or None."""
    try:
        raw = session.path(f"/sys/firmware/efi/efivars/{name}-{EFI_GLOBAL}").read_bytes()
    except OSError:
        return None
    return raw[4:] if len(raw) >= 4 else None


def load_option(raw):
    """(name, active, [(signature type, signature)]) of one Boot#### variable, or None."""
    attributes, length = u(raw, 0, 4), u(raw, 4, 2)
    if length is None:
        return None
    end = 6
    while end + 1 < len(raw) and raw[end:end + 2] != b"\0\0":
        end += 2
    name = raw[6:end].decode("utf-16-le", errors="replace")
    path, at, drives = raw[end + 2:end + 2 + length], 0, []
    while at + 4 <= len(path):
        size = u(path, at + 2, 2)
        if size < 4 or path[at] == 0x7F and path[at + 1] == 0xFF:
            break
        if path[at] == 4 and path[at + 1] == 1 and size >= 42 and at + 42 <= len(path):
            drives.append((path[at + 41], path[at + 24:at + 40]))
        at += size
    return name, bool(attributes & 1), drives


def boot_entries(session, partitions, disk_signatures, complete):
    """The entries in the order the firmware tries them, or None when the order cannot be read."""
    order = variable(session, "BootOrder")
    if order is None:
        return None
    hidden, entries = secrets(session), []
    for at in range(0, min(len(order) // 2, 32) * 2, 2):
        raw = variable(session, f"Boot{u(order, at, 2):04X}")
        option = load_option(raw) if raw is not None else None
        if not option:
            continue
        name, active, drives = option
        drive = "unknown"
        for kind, signature in drives:
            present = (kind == 2 and signature in partitions) or (kind == 1 and signature[:4] in disk_signatures)
            if present:
                drive = "found"
            elif kind in (1, 2) and complete:
                drive = "missing"
        entries.append({"order": len(entries) + 1, "name": safe_name(name, hidden), "active": active, "drive": drive})
    return entries


def advise(record):
    drives, keys = record["drives"], []
    partitions = [p for d in drives for p in d["partitions"]]
    missing = any(e["active"] and e["drive"] == "missing" for e in record["bootEntries"] or [])
    if any(d["readError"] or d["tableDamaged"] for d in drives):
        keys.append("copy")
    if not drives:
        keys += ["biosSees"] + (["storageMode"] if record["raidControllers"] or record["hiddenDevices"] else []) + ["cable"]
    else:
        if missing:
            keys.append("bootOrder")
        if record["raidControllers"] and record["hiddenDevices"]:
            keys.append("storageMode")
        windows = [d for d in drives if d["windowsLikely"]]
        if windows and (record["uefiBoot"] and all(d["table"] == "mbr" for d in windows)
                        or not record["uefiBoot"] and all(d["table"] == "gpt" for d in windows)):
            keys.append("bootMode")
        if (not any(p["filesystem"] in SYSTEMS or p["role"] == "efiSystem" for p in partitions)
                and not any(d["readError"] or d["unreadable"] for d in drives)):
            keys.append("noSystem")
        if any(p["dirty"] for p in partitions):
            keys.append("repair")
        if any(p["filesystem"] == "bitlocker" for p in partitions):
            keys.append("bitlocker")
    return keys[:3] or ["watch"]


def run(session, t, progress, cancelled):
    start = session.clock()

    def done(status, **values):
        return {"status": status, "seconds": int(session.clock() - start), **values}

    progress(t("boot.reading"), None)
    hidden = len(list(collector.Collector(session.root, session.command).unread_storage()))
    for device in session.path("/sys/bus/pci/devices").glob("*"):
        value = session.read(f"/sys/bus/pci/devices/{device.name}/remapped_nvme", "0")
        hidden += int(value) if value.isdigit() else 0
    drives, partitions, signatures = [], set(), set()
    complete = not hidden  # A boot entry is "not found" only when every drive could be read.
    for name, capacity, internal in disks(session):
        if cancelled():
            return done("cancelled")
        drive = {"name": name, "capacityBytes": capacity, "table": None, "tableDamaged": False, "readError": False,
                 "unreadable": False, "windowsLikely": False, "partitions": []}
        try:
            found = scan_disk(session, name, capacity)
        except (OSError, ValueError) as exc:
            complete = False
            drive["readError" if getattr(exc, "errno", None) in (errno.EIO, errno.ENODATA, errno.EILSEQ)
                  else "unreadable"] = True
        else:
            partitions.update(p["signature"] for p in found["partitions"] if p["signature"])
            if found["signature"] and any(found["signature"]):
                signatures.add(found["signature"])
            parts = found["partitions"]
            drive.update(table=found["table"], tableDamaged=found["damaged"], partitions=[
                {"number": p["number"], "role": p["role"], "filesystem": p["filesystem"], "sizeBytes": p["size"],
                 "dirty": p["dirty"]} for p in parts],
                windowsLikely=any(p["filesystem"] in ("ntfs", "bitlocker") for p in parts) and any(
                    p["active"] or p["role"] in ("efiSystem", "microsoftReserved", "windowsRecovery") for p in parts))
        if internal:
            drives.append(drive)

    uefi = session.path("/sys/firmware/efi").is_dir()
    secure = variable(session, "SecureBoot")
    raid = 0
    for device in session.path("/sys/bus/pci/devices").glob("*"):
        raid += (session.read(f"/sys/bus/pci/devices/{device.name}/class") or "").startswith("0x0104")
    record = {"uefiBoot": uefi,
              "secureBoot": bool(secure[0]) if secure and len(secure) == 1 and secure[0] in (0, 1) else None,
              "drives": drives,
              "bootEntries": boot_entries(session, partitions, signatures, complete) if uefi else None,
              "raidControllers": raid,
              "hiddenDevices": hidden}
    record["advice"] = advise(record)
    worth = (not drives or record["hiddenDevices"] or "noSystem" in record["advice"]
             or any(e["active"] and e["drive"] == "missing" for e in record["bootEntries"] or [])
             or any(d["tableDamaged"] or d["unreadable"] or any(p["dirty"] for p in d["partitions"]) for d in drives))
    status = "failed" if any(d["readError"] for d in drives) else "attention" if worth else "passed"
    return done(status, **record)


def size_text(size):
    return f"{size / 1e9:.0f} GB" if size >= 1e10 else f"{size / 1e9:.1f} GB" if size >= 1e9 else f"{size / 1e6:.0f} MB"


def lines(record, t):
    if "drives" not in record:
        return []
    rows = [(t("boot.advice"), "", "")]
    rows += [(f"{i + 1}. " + t("boot.advice_" + key), "", "") for i, key in enumerate(record["advice"])]
    rows.append((t("boot.mode"), t("boot.uefi" if record["uefiBoot"] else "boot.legacy"), ""))
    if record["uefiBoot"]:
        state = {True: "boot.on", False: "boot.off", None: "boot.unknown"}[record["secureBoot"]]
        rows.append((t("boot.secure"), t(state), ""))
    if not record["drives"]:
        rows.append((t("boot.noDrive"), "", ""))
    for n, drive in enumerate(record["drives"]):
        name = t("boot.drive", n=n + 1, size=size_text(drive["capacityBytes"]), name=drive["name"])
        if drive["readError"]:
            rows.append((name, t("boot.readError"), "danger"))
        elif drive["unreadable"]:
            rows.append((name, t("boot.unreadable"), "warning"))
        elif drive["tableDamaged"]:
            rows.append((name, t("boot.damaged"), "warning"))
        else:
            rows.append((name, t("boot." + drive["table"]), ""))
        for part in drive["partitions"]:
            fs = FILESYSTEMS.get(part["filesystem"]) or t("boot.unformatted")
            value = t("boot.role_" + part["role"]) + (" / " + t("boot.dirty") if part["dirty"] else "")
            rows.append((t("boot.partition", n=part["number"] or 1, fs=fs, size=size_text(part["sizeBytes"])), value,
                         "warning" if part["dirty"] else ""))
        if drive["windowsLikely"]:
            rows.append((t("boot.windows"), "", ""))
    if record["uefiBoot"]:
        if record["bootEntries"] is None:
            rows.append((t("boot.noOrder"), "", ""))
        for entry in record["bootEntries"] or []:
            if not entry["active"]:
                value, tone = t("boot.inactive"), "dim"
            elif entry["drive"] == "unknown":
                value, tone = "", ""
            else:
                value, tone = t("boot." + entry["drive"]), "warning" if entry["drive"] == "missing" else ""
            rows.append((t("boot.entry", n=entry["order"], name=entry["name"]), value, tone))
    for key, name in (("raidControllers", "boot.raid"), ("hiddenDevices", "boot.hidden")):
        if record[key]:
            rows.append((t(name), t("boot.count", n=record[key]), "warning" if key == "hiddenDevices" else ""))
    return rows
