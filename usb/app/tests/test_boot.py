import builtins
import io
import json
import os
import struct
import tempfile
import unittest
import uuid
import zlib
from pathlib import Path
from unittest.mock import patch

import modules
import pages
import session as sessions
from tests.test_app import BANNED, make

boot = modules.load(("boot",))[0]

SIZE = 4 << 20
ESP = "c12a7328-f81f-11d2-ba4b-00a0c93ec93b"
DATA = "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7"
RECOVERY = "de94bba4-06d1-4d40-a16a-bfd50179d6ac"
UNIQUE = uuid.UUID("11111111-2222-3333-4444-555555555555")


def put(image, at, data):
    image[at:at + len(data)] = data


def fat32(flags=0, clean=True):
    head = bytearray(4608 + 16384)
    put(head, 11, struct.pack("<HBH", 512, 8, 32))
    head[65] = flags
    put(head, 71, b"MYSECRETLBL")
    put(head, 82, b"FAT32   ")
    put(head, 510, b"\x55\xaa")
    put(head, 32 * 512 + 4, struct.pack("<I", 0x0FFFFFFF if clean else 0x07FFFFFF))
    return head


def ntfs(dirty=False):
    """A boot sector and record 3 of the MFT with its volume information."""
    head = bytearray(32 * 1024)
    put(head, 3, b"NTFS    ")
    put(head, 11, struct.pack("<HB", 512, 8))
    put(head, 48, struct.pack("<Q", 4))  # the MFT begins at cluster 4
    head[64] = 256 - 10  # records of 1024 bytes
    put(head, 510, b"\x55\xaa")
    record = bytearray(1024)
    put(record, 0, b"FILE")
    put(record, 4, struct.pack("<HH", 48, 3))
    put(record, 20, struct.pack("<H", 56))
    put(record, 56, struct.pack("<IIB", 0x70, 40, 0))
    put(record, 56 + 20, struct.pack("<H", 24))
    put(record, 56 + 24 + 10, struct.pack("<H", 1 if dirty else 0))
    put(record, 56 + 40, struct.pack("<I", 0xFFFFFFFF))
    put(head, 4 * 4096 + 3 * 1024, record)
    return head


def bitlocker():
    head = bytearray(4608)
    put(head, 3, b"-FVE-FS-")
    put(head, 510, b"\x55\xaa")
    return head


def ext(state=1, incompatible=0):
    head = bytearray(4608)
    put(head, 1080, struct.pack("<HH", 0xEF53, state))
    put(head, 1120, struct.pack("<I", incompatible))
    return head


def gpt(parts, size=SIZE):
    """parts: (type, first block, blocks, contents)."""
    image = bytearray(size)
    put(image, 446, bytes([0, 0, 0, 0, 0xEE, 0, 0, 0]) + struct.pack("<II", 1, size // 512 - 1))
    put(image, 510, b"\x55\xaa")
    table = bytearray(128 * 128)
    for i, (kind, first, count, contents) in enumerate(parts):
        entry = uuid.UUID(kind).bytes_le + UNIQUE.bytes_le + struct.pack("<QQQ", first, first + count - 1, 0)
        put(table, i * 128, entry + "PRIVATE LABEL".encode("utf-16-le"))
        put(image, first * 512, contents)
    for at, entries in ((1, 2), (size // 512 - 1, size // 512 - 33)):
        header = bytearray(92)
        put(header, 0, b"EFI PART" + struct.pack("<II", 0x10000, 92))
        put(header, 72, struct.pack("<QIII", entries, 128, 128, zlib.crc32(table)))
        put(header, 16, struct.pack("<I", zlib.crc32(header)))
        put(image, at * 512, header)
        put(image, entries * 512, table)
    return image


def mbr(parts, size=SIZE):
    """parts: (active, type, first block, blocks, contents), up to four."""
    image = bytearray(size)
    put(image, 440, b"\x78\x56\x34\x12")
    for i, (active, kind, first, count, contents) in enumerate(parts):
        put(image, 446 + 16 * i, bytes([0x80 if active else 0, 0, 0, 0, kind, 0, 0, 0]) + struct.pack("<II", first, count))
        put(image, first * 512, contents)
    put(image, 510, b"\x55\xaa")
    return image


def windows():
    return gpt([(ESP, 2048, 512, fat32()), (DATA, 2560, 2048, ntfs()), (RECOVERY, 4608, 512, ntfs())])


def option(name, signature=None, active=True, kind=2):
    node = b""
    if signature:
        node = struct.pack("<BBHIQQ16sBB", 4, 1, 42, 1, 2048, 512, signature.ljust(16, b"\0"), kind, kind)
    path = node + b"\x7f\xff\x04\x00"
    return struct.pack("<IIH", 7, int(active), len(path)) + name.encode("utf-16-le") + b"\0\0" + path


class Boot(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def file(self, name, data):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data.encode() if isinstance(data, str) else bytes(data))

    def disk(self, name, image=None, size=SIZE, **attributes):
        self.file(f"sys/class/block/{name}/size", str(size // 512))
        for key, value in attributes.items():
            self.file(f"sys/class/block/{name}/{key.replace('__', '/')}", value)
        if image is not None:
            self.file(f"dev/{name}", image)

    def efi(self, *entries, secure=1):
        place = "sys/firmware/efi/efivars/{}-" + boot.EFI_GLOBAL
        self.file(place.format("SecureBoot"), b"\x06\0\0\0" + bytes([secure]))
        self.file(place.format("BootOrder"), b"\x07\0\0\0" + b"".join(struct.pack("<H", i) for i in range(len(entries))))
        for i, entry in enumerate(entries):
            self.file(place.format(f"Boot{i:04X}"), entry)

    def run_boot(self, cancelled=lambda: False, boot_disk="sdz", identifiers=()):
        session = sessions.Session(root=self.root, command=None, boot_disk=boot_disk)
        session.identifiers = set(identifiers)
        return boot.run(session, lambda key, **k: key, lambda *a: None, cancelled)

    def systems(self, record):
        return [p["filesystem"] for p in record["drives"][0]["partitions"]]

    def test_a_windows_drive(self):
        self.disk("sda", windows())
        self.efi(option("Windows Boot Manager", UNIQUE.bytes_le), option("USB stick"))
        record = self.run_boot()
        self.assertEqual(record["status"], "passed")
        self.assertEqual(self.systems(record), ["fat32", "ntfs", "ntfs"])
        self.assertEqual([p["role"] for p in record["drives"][0]["partitions"]], ["efiSystem", "data", "windowsRecovery"])
        self.assertEqual([p["dirty"] for p in record["drives"][0]["partitions"]], [False, False, False])
        self.assertTrue(record["drives"][0]["windowsLikely"])
        self.assertTrue(record["uefiBoot"] and record["secureBoot"])
        self.assertEqual([(e["name"], e["drive"]) for e in record["bootEntries"]],
                         [("Windows Boot Manager", "found"), ("USB stick", "unknown")])
        self.assertEqual(record["advice"], ["watch"])

    def test_missing_boot_entry(self):
        self.disk("sda", windows())
        self.efi(option("Old system", uuid.uuid4().bytes_le))
        record = self.run_boot()
        self.assertEqual((record["status"], record["advice"]), ("attention", ["bootOrder"]))
        self.efi(option("Old system", uuid.uuid4().bytes_le, active=False))
        self.assertEqual(self.run_boot()["status"], "passed")
        # With a drive that cannot be opened, the entry may be on it.
        self.efi(option("Old system", uuid.uuid4().bytes_le))
        self.disk("sdb")
        record = self.run_boot()
        self.assertEqual(record["bootEntries"][0]["drive"], "unknown")
        self.assertTrue(record["drives"][1]["unreadable"])

    def test_dirty_marks_and_bitlocker(self):
        self.disk("sda", gpt([(ESP, 2048, 512, fat32(1)), (DATA, 2560, 2048, ntfs(True)), (DATA, 4608, 512, bitlocker()),
                              (DATA, 5120, 512, fat32(clean=False)), (DATA, 5632, 512, ext(0))]))
        self.efi()
        record = self.run_boot()
        self.assertEqual([p["dirty"] for p in record["drives"][0]["partitions"]], [True, True, None, True, True])
        self.assertEqual((record["status"], record["advice"]), ("attention", ["repair", "bitlocker"]))

    def test_mbr_with_logical_partitions_and_matching_entry(self):
        image = mbr([(True, 0x07, 2048, 1024, ntfs()), (False, 0x05, 4096, 2048, b"")])
        put(image, 4096 * 512 + 446, bytes([0, 0, 0, 0, 0x83, 0, 0, 0]) + struct.pack("<II", 64, 512))
        put(image, 4096 * 512 + 510, b"\x55\xaa")
        put(image, (4096 + 64) * 512, ext())
        self.disk("sda", image)
        record = self.run_boot()
        self.assertEqual((record["drives"][0]["table"], self.systems(record)), ("mbr", ["ntfs", "ext"]))
        self.assertEqual((record["uefiBoot"], record["bootEntries"], record["status"]), (False, None, "passed"))
        self.efi(option("Disk", b"\x78\x56\x34\x12", kind=1))
        record = self.run_boot()
        self.assertEqual((record["bootEntries"][0]["drive"], record["advice"]), ("found", ["bootMode"]))

    def test_broken_and_cut_off_data(self):
        damaged = windows()
        damaged[512 + 40] ^= 1  # the backup at the end still answers
        self.disk("sda", damaged)
        record = self.run_boot()
        self.assertEqual((record["drives"][0]["tableDamaged"], len(record["drives"][0]["partitions"]), record["status"]),
                         (True, 3, "attention"))
        for cut in (0, 100, 512, 600, 1024, 5000, 2560 * 512 + 100):
            with self.subTest(cut):
                self.disk("sda", windows()[:cut])
                self.assertIn(self.run_boot()["status"], ("passed", "attention"))
        noise = bytes((i * 37 + 11) % 256 for i in range(1 << 16))
        for head in (noise, b"EFI PART" + noise, ntfs()[:600] + noise, bytes(510) + b"\x55\xaa" + noise):
            self.disk("sda", head)
            self.run_boot()
        broken = ntfs()
        put(broken, 4 * 4096 + 3 * 1024 + 4, struct.pack("<HH", 1022, 3))
        self.disk("sda", gpt([(DATA, 2048, 2048, broken)]))
        self.assertEqual(self.run_boot()["drives"][0]["partitions"][0]["dirty"], None)
        loop = mbr([(False, 0x05, 4096, 2048, b"")])
        put(loop, 4096 * 512 + 462, bytes([0, 0, 0, 0, 0x05, 0, 0, 0]) + struct.pack("<II", 0, 1))
        put(loop, 4096 * 512 + 510, b"\x55\xaa")
        self.disk("sda", loop)
        self.run_boot()

    def test_read_error_fails_and_empty_drive_is_noted(self):
        self.disk("sda", bytes(SIZE))
        record = self.run_boot()
        self.assertEqual((record["drives"][0]["table"], record["status"], record["advice"]),
                         ("none", "attention", ["noSystem"]))
        with patch.object(os, "read", side_effect=OSError(5, "I/O error")):
            record = self.run_boot()
        self.assertEqual((record["status"], record["drives"][0]["readError"], record["advice"]), ("failed", True, ["copy"]))

    def test_no_drive_and_hidden_controllers(self):
        record = self.run_boot()
        self.assertEqual((record["status"], record["advice"]), ("attention", ["biosSees", "cable"]))
        self.file("sys/bus/pci/devices/0000-00-0e.0/class", "0x010400\n")
        self.file("sys/bus/pci/devices/0000-00-0e.0/remapped_nvme", "1\n")
        record = self.run_boot()
        self.assertEqual((record["raidControllers"], record["hiddenDevices"] >= 1), (1, True))
        self.assertEqual(record["advice"], ["biosSees", "storageMode", "cable"])

    def test_the_start_usb_and_removable_drives_are_not_listed(self):
        self.disk("sda", windows())
        self.disk("sdz", windows())
        self.disk("sdb", windows(), removable="1")
        self.disk("loop0", windows())
        self.disk("sda1", None, partition="1")
        self.assertEqual([d["name"] for d in self.run_boot()["drives"]], ["sda"])

    def test_nothing_that_identifies_anyone_is_kept(self):
        self.disk("sda", windows(), device__serial="FICTSERIAL")
        self.efi(option("UEFI: FICTSERIAL", UNIQUE.bytes_le), option("PXE MAC:02AABBCCDDEE IPv4"),
                 option("NVMe ZZ9Q1234567X"), option("Owner secretword"), option("x {11111111-2222-3333-4444-555555555555}"),
                 option("mail someone@example.invalid"))
        record = self.run_boot(identifiers={"secretword"})
        text = json.dumps(record, ensure_ascii=False)
        for word in ("FICTSERIAL", "02AABB", "ZZ9Q", "secretword", "1111", "example", "PRIVATE", "SECRETLBL"):
            self.assertNotIn(word, text)

    def test_only_reads(self):
        self.disk("sda", windows())
        self.efi(option("Windows Boot Manager", UNIQUE.bytes_le))
        before = {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()}
        opened, real_os, real_io = [], os.open, io.open

        def watch_os(path, flags, *args, **kwargs):
            self.assertFalse(flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC | os.O_APPEND), path)
            opened.append(Path(path).name)
            return real_os(path, flags, *args, **kwargs)

        def watch_io(path, mode="r", *args, **kwargs):
            self.assertFalse(set(mode) & set("wax+"), path)
            return real_io(path, mode, *args, **kwargs)

        with patch.object(os, "open", watch_os), patch.object(io, "open", watch_io), patch.object(builtins, "open", watch_io):
            self.run_boot()
        self.assertIn("sda", opened)
        self.assertEqual(before, {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()})

    def test_cancel(self):
        self.disk("sda", windows())
        self.assertEqual(self.run_boot(cancelled=lambda: True)["status"], "cancelled")
        self.assertEqual(boot.lines({"status": "cancelled", "seconds": 0}, str), [])

    def test_screen(self):
        self.disk("sda", gpt([(ESP, 2048, 512, fat32()), (DATA, 2560, 2048, ntfs(True)), (DATA, 4608, 512, bitlocker())]))
        self.disk("sdb")
        self.efi(option("Windows Boot Manager", UNIQUE.bytes_le), option("Gone", uuid.uuid4().bytes_le, active=False))
        records = [self.run_boot()]
        self.temp.cleanup()
        records.append(self.run_boot())
        for size in ((640, 480), (1366, 768)):
            for record in records:
                app, session, home = make([boot], size)
                session.records["boot"] = record
                for language in ("ja", "en"):
                    app.words.language = language
                    app.open(pages.CheckPage(app, session, boot))
                    app.draw()
                    shown = json.dumps(boot.lines(record, app.words), ensure_ascii=False)
                    self.assertFalse([w for w in BANNED if w in shown.lower()])


if __name__ == "__main__":
    unittest.main()
