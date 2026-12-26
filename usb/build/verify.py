"""Validate the inspected Debian EFI layout and dual signature listing."""
import re
import struct
import sys
from pathlib import Path


def dual_signatures(text):
    signatures = re.split(r"^signature \d+\s*$", text, flags=re.M)[1:]
    issuers = [s.split("image signature certificates:")[0] for s in signatures]
    old = [i for i, s in enumerate(issuers) if "CN=Microsoft Corporation UEFI CA 2011\n" in s]
    new = [i for i, s in enumerate(issuers) if "CN=Microsoft UEFI CA 2023\n" in s]
    if not any(a != b for a in old for b in new):
        raise ValueError("Required Microsoft UEFI CA 2011 and 2023 image signatures missing")


def grub_prefix(pe):
    # PE section table; GRUB's mods section starts with grub_module_info64, or 32 in a 32-bit file.
    pe_offset, = struct.unpack_from("<I", pe, 0x3c)
    if pe[pe_offset:pe_offset+4] != b"PE\0\0":
        raise ValueError("Not PE")
    count, = struct.unpack_from("<H", pe, pe_offset + 6)
    optional_size, = struct.unpack_from("<H", pe, pe_offset + 20)
    kind, = struct.unpack_from("<H", pe, pe_offset + 24)
    layout = {0x20b: "<I4xQQ", 0x10b: "<III"}[kind]
    table = pe_offset + 24 + optional_size
    for i in range(count):
        section = table + i * 40
        if pe[section:section+8].rstrip(b"\0") != b"mods":
            continue
        size, offset = struct.unpack_from("<II", pe, section + 16)
        mods = pe[offset:offset+size]
        magic, start, end = struct.unpack_from(layout, mods)
        if magic != 0x676d696d or not struct.calcsize(layout) <= start <= end <= len(mods):
            raise ValueError("Invalid GRUB module table")
        prefixes = []
        while start < end:
            kind, length = struct.unpack_from("<II", mods, start)
            if length < 8 or start + length > end:
                raise ValueError("Invalid GRUB module length")
            if kind == 3:  # OBJ_TYPE_PREFIX
                prefixes.append(mods[start+8:start+length].split(b"\0", 1)[0])
            start += length
        if prefixes == [b"/EFI/debian"]:
            return prefixes[0].decode("ascii")
        raise ValueError("Unexpected GRUB prefix")
    raise ValueError("No GRUB mods section")


if __name__ == "__main__":
    dual_signatures(Path(sys.argv[1]).read_text())
    for name in sys.argv[2:]:
        print(grub_prefix(Path(name).read_bytes()))
