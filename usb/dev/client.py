"""The main PC side of a development stick (README.md in this folder).

    python client.py <address> <port> <code> <op...>

run:<command>  runs it as root and prints its output; the exit code is the one of this program
put:<file>     copies a file to /run/pcmieru-dev/files
load           replaces the program with the one of this work tree and connects again
choose         shows the page to choose a wireless network
wifi           joins the network chosen last once more, and prints the record
Everything else is passed on to linkclient.py."""
import base64
import io
import json
from pathlib import Path
import sys
import tarfile
import time

USB = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(USB / "app/tests"))

import linkclient  # noqa: E402

CHUNK = 45000  # as base64 it must fit into a message of 64 KiB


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


def again(address, port, code, seconds=90):
    limit = time.monotonic() + seconds
    while True:
        try:
            return linkclient.Client(address, port, code)
        except OSError:
            if time.monotonic() > limit:
                raise SystemExit("the new program did not answer; the one before comes back after 2 minutes") from None
            time.sleep(1)


def main(arguments):
    address, port, code, *ops = arguments
    client, ended = linkclient.Client(address, int(port), code), 0
    try:
        for op in ops:
            if op.startswith("run:"):
                ended = follow(client, good(client.call("run", command=op[4:])[0])["job"], sys.stdout.buffer)
            elif op == "wifi":
                ended = follow(client, good(client.call("wifi")[0])["job"], sys.stdout.buffer)
            elif op.startswith("put:"):
                put(client, Path(op[4:]).name, Path(op[4:]).read_bytes())
            elif op == "load":
                put(client, "program.tar.gz", program())
                good(client.call("load", name="program.tar.gz")[0])
                client.close()
                time.sleep(3)  # the program before still listens for a second
                client = again(address, int(port), code)
                good(client.call("keep")[0])
                print("the new program runs")
            elif op == "choose":
                good(client.call("choose")[0])
            else:
                print(json.dumps(linkclient.run(client, op), ensure_ascii=False))
    finally:
        client.close()
    return ended


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
