"""pcap.py <net.pcap> [frames to skip]   One line for every frame on the cable of the lab: number, time, from, to, length, what it is."""
import struct
import sys


def text(address):
    return ".".join(map(str, address))


def describe(frame):
    kind = frame[12:14].hex()
    if kind == "0806":
        return f"ARP {text(frame[28:32])} asks for {text(frame[38:42])}"
    if kind == "86dd":
        return f"IPv6 next header {frame[20]}"
    if kind != "0800":
        return kind
    header = 14 + (frame[14] & 15) * 4
    ends = f"{text(frame[26:30])} > {text(frame[30:34])}"
    protocol = {6: "tcp", 17: "udp"}.get(frame[23])
    if protocol is None:
        return f"{ends} protocol {frame[23]}"
    source, target = struct.unpack(">HH", frame[header:header + 4])
    return f"{ends} {protocol} {source}>{target}" + (" DHCP" if protocol == "udp" and 67 in (source, target) else "")


def main():
    skip = int(sys.argv[2]) if len(sys.argv) > 2 else 0
    with open(sys.argv[1], "rb") as file:
        file.read(24)
        number = 0
        while len(head := file.read(16)) == 16:
            seconds, micro, length, _ = struct.unpack("<IIII", head)
            frame = file.read(length)
            number += 1
            if number > skip:
                print(number, f"{seconds % 100000}.{micro // 1000:03}", frame[6:12].hex(":"), ">", frame[:6].hex(":"), length, describe(frame))


if __name__ == "__main__":
    main()
