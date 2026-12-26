"""image.py <folder with boot.img and core.img of GRUB for i386-pc> <image> - make the stick image start on PCs without UEFI too.

The image is a disk with one FAT32 partition that starts at 1 MiB. GRUB for legacy BIOS lies in front of it, where
nothing else is stored: its first sector in sector 0, the rest from sector 1. UEFI ignores both and reads the partition.
"""
import os
import struct
import sys
from pathlib import Path

START = 2048  # sectors in front of the partition
SECTOR = 512


def head(boot, core, sectors):
    """The first bytes of a disk of `sectors` sectors."""
    if len(boot) != SECTOR or boot[510:] != b"\x55\xaa" or struct.unpack_from("<Q", boot, 0x5c) != (1,):
        raise ValueError("boot.img is not the first sector of GRUB, or it does not read the rest from sector 1")
    # The end of the first sector of core.img says where the others are: from sector 2, that many.
    first, count = struct.unpack_from("<QH", core, SECTOR - 12)
    if first != 2 or count != (len(core) + SECTOR - 1) // SECTOR - 1:
        raise ValueError("core.img does not follow the first sector")
    if SECTOR + len(core) > START * SECTOR:
        raise ValueError("core.img does not fit in front of the partition")
    if boot[0x66] != 0xeb or not START < sectors < 1 << 32:
        raise ValueError("Unexpected boot.img or size")
    first = bytearray(boot)
    # What grub-install does for a hard disk: do not trust a BIOS that reports the stick as a floppy.
    first[0x66:0x68] = b"\x90\x90"
    first[440:446] = os.urandom(4) + b"\0\0"
    # Active, FAT32 with LBA. No cylinder numbers: beyond their range they are written like this.
    first[446:510] = struct.pack("<B3sB3sII", 0x80, b"\xfe\xff\xff", 0x0c, b"\xfe\xff\xff", START, sectors - START) + bytes(48)
    return bytes(first) + core


if __name__ == "__main__":
    source, image = Path(sys.argv[1]), Path(sys.argv[2])
    data = head((source / "boot.img").read_bytes(), (source / "core.img").read_bytes(), image.stat().st_size // SECTOR)
    with image.open("r+b") as disk:
        disk.write(data)
