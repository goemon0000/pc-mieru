"""The main PC side of a development stick (README.md in this folder).

    python client.py <address> <port> <code> <op...>

The address "find" looks for the PC in the networks of this PC (the port and the code must stay, see README.md).

run:<command>  runs it as root and prints its output; the exit code is the one of this program
put:<file>     copies a file to /run/pcmieru-dev/files
load           replaces the program with the one of this work tree and connects again
stick:<zip>    puts the files of a development ZIP on the stick itself, for the next start (only what differs)
reboot         restarts the PC and connects again, by cable, with the same port and code
choose         shows the page to choose a wireless network
wifi           joins the network chosen last once more, and prints the record
Everything else is passed on to linkclient.py."""
import base64
import hashlib
import io
import json
import shlex
import socket
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
import tarfile
import time
import zipfile

USB = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(USB / "app/tests"))

import linkclient  # noqa: E402

CHUNK = 45000  # as base64 it must fit into a message of 64 KiB
PART = 32 * 1024 * 1024  # of a file for the stick; it waits in the memory of the PC under test


def good(answer):
    if not answer.get("ok"):
        raise SystemExit(f"refused: {answer.get('error')}")
    return answer


def follow(client, number, out):
    at = 0
    while True:
        answer, data = client.call("job", job=number, at=at)
        good(answer)
        out.write(data)
        out.flush()
        at += len(data)
        if answer["ended"] is not None:
            return answer["ended"]


def put(client, name, data):
    for at in range(0, len(data) or 1, CHUNK):
        good(client.call("put", name=name, at=at, data=base64.b64encode(data[at:at + CHUNK]).decode())[0])


def hashes(archive):
    """File name -> SHA-256. hashlib.file_digest needs Python 3.11, and the main PC has 3.10."""
    found = {}
    for entry in archive.infolist():
        if not entry.is_dir():
            digest = hashlib.sha256()
            with archive.open(entry) as file:
                while data := file.read(PART):
                    digest.update(data)
            found[entry.filename] = digest.hexdigest()
    return found


def stick(client, path):
    """Replaces what differs on the stick while the PC runs from it (stick.py). No check may run meanwhile."""
    put(client, "stick.py", (USB / "dev/stick.py").read_bytes())

    def on_stick(*words):
        out, command = io.BytesIO(), shlex.join(["python3", "-B", "files/stick.py", *words])
        ended = follow(client, good(client.call("run", command=command)[0])["job"], out)
        if ended:
            raise SystemExit(f"stick {words[0]}: {out.getvalue().decode(errors='replace')}")
        return out.getvalue()

    with zipfile.ZipFile(path) as archive:
        if not any(i.filename == "live/filesystem.squashfs" for i in archive.infolist()):
            raise SystemExit("not a ZIP of the USB edition")
        wanted = hashes(archive)
        here = json.loads(on_stick("list"))
        new = {name: value for name, value in wanted.items() if here.get(name) != value}
        print(f"{len(new)} of {len(wanted)} files differ; on the stick only: {sorted(set(here) - set(wanted)) or 'none'}")
        if not new:
            return
        try:
            on_stick("open", str(sum(archive.getinfo(name).file_size for name in new)))
            for name in new:
                with archive.open(name) as file:
                    data = file.read(PART)
                    while True:  # also an empty file arrives
                        put(client, "part", data)
                        on_stick("add", name, "files/part")
                        data = file.read(PART)
                        if not data:
                            break
                print("sent", name, flush=True)
            put(client, "wanted", json.dumps(new).encode())
            on_stick("swap", "files/wanted")
        finally:
            on_stick("close")
    print("the stick has the new files and was read back; they are used from the next start on")


def program(usb=USB):
    """app and collector as build.sh puts them into the image, with the mark of a development version."""
    packed = io.BytesIO()
    with tarfile.open(fileobj=packed, mode="w:gz") as archive:
        for part in ("app", "collector"):
            for path in sorted((usb / part).rglob("*")):
                name = path.relative_to(usb)
                if not path.is_file() or {"__pycache__", "tests"} & set(name.parts) or name.name.startswith("test_"):
                    continue
                data = path.read_bytes()
                if name.name == "VERSION":
                    data = data.strip() + b"+dev\n"
                entry = tarfile.TarInfo(name.as_posix())
                entry.size, entry.mode = len(data), 0o644
                archive.addfile(entry, io.BytesIO(data))
    return packed.getvalue()


def again(address, port, code, seconds=90, failed="the new program did not answer; the one before comes back after 2 minutes",
          fits=lambda client: True):
    limit = time.monotonic() + seconds
    while True:
        client = None
        try:
            client = linkclient.Client(address, port, code)
            if fits(client):
                return client
        except OSError:
            pass
        if client:
            client.close()
        if time.monotonic() > limit:
            raise SystemExit(failed)
        time.sleep(1)


def find(port, own=None):
    """The address in the /24 networks of this PC that answers on this port. The code does not leave this PC for it."""
    own = own or [a for a in socket.gethostbyname_ex(socket.gethostname())[2] if not a.startswith("127.")]
    nets = {address.rpartition(".")[0] for address in own}

    def answers(address):
        try:
            socket.create_connection((address, port), 1).close()
            return address
        except OSError:
            return None
    with ThreadPoolExecutor(64) as pool:
        found = [a for a in pool.map(answers, [f"{net}.{last}" for net in sorted(nets) for last in range(1, 255)]) if a]
    if len(found) != 1:
        raise SystemExit(f"{len(found)} PCs answer on port {port}: {found}" if found else f"no PC answers on port {port}")
    return found[0]


def start_of(client):
    """A name for this start of the PC; it has another one after a restart."""
    out = io.BytesIO()
    if follow(client, good(client.call("run", command="cat /proc/sys/kernel/random/boot_id")[0])["job"], out):
        raise SystemExit("the PC did not tell which start this is")
    return out.getvalue()


def main(arguments):
    address, port, code, *ops = arguments
    if address == "find":
        address = find(int(port))
        print("found at", address, file=sys.stderr)
    client, ended = linkclient.Client(address, int(port), code), 0
    try:
        for op in ops:
            if op.startswith("run:"):
                ended = follow(client, good(client.call("run", command=op[4:])[0])["job"], sys.stdout.buffer)
            elif op == "wifi":
                ended = follow(client, good(client.call("wifi")[0])["job"], sys.stdout.buffer)
            elif op.startswith("put:"):
                put(client, Path(op[4:]).name, Path(op[4:]).read_bytes())
            elif op.startswith("stick:"):
                stick(client, op[6:])
            elif op == "load":
                put(client, "program.tar.gz", program())
                good(client.call("load", name="program.tar.gz")[0])
                client.close()
                time.sleep(3)  # the program before still listens for a second
                client = again(address, int(port), code)
                good(client.call("keep")[0])
                print("the new program runs")
            elif op == "reboot":
                before = start_of(client)
                good(client.call("reboot")[0])
                client.close()
                client = again(address, int(port), code, 420, "the PC did not come back within 7 minutes",
                               lambda new: start_of(new) != before)
                print("the PC has started again")
            elif op == "choose":
                good(client.call("choose")[0])
            else:
                print(json.dumps(linkclient.run(client, op), ensure_ascii=False))
    finally:
        client.close()
    return ended


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
