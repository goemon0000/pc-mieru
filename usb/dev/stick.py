"""Runs on the PC under test: replaces the files of the stick it was started from. client.py sends it and calls it.

    list             the files on the stick, as JSON: {path: sha256}
    open <bytes>     makes the stick writable, if that many bytes and some more are free
    add <path> <file>  puts the file at the end of the new one for that path, and removes it
    swap <file>      the new files are complete: {path: sha256}. Checks them and puts them in place
    close            the end, also after a failure: what is not in place goes, the stick is read-only again

The files that the PC runs from stay on the stick, in "previous", until the first change after the next start: they are
in use, and "live" may only hold one system."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import sys

MEDIUM = Path("/run/live/medium")
MOVED = Path("/run/pcmieru-dev/moved")  # the paths in "previous" that were in place when this PC started
SPARE = 64 * 1024 * 1024


def mount(how):
    subprocess.run(["mount", "-o", f"remount,{how}", str(MEDIUM)], check=True, timeout=120)


def cold():
    """What is read next comes from the stick, not from memory."""
    os.sync()
    Path("/proc/sys/vm/drop_caches").write_text("3")


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def inside(folder, name):
    parts = PurePosixPath(name).parts
    if not parts or parts[0] in ("/", "incoming", "previous") or ".." in parts or "\\" in name:
        raise SystemExit(f"not a path for the stick: {name}")
    return folder.joinpath(*parts)


def files(folder):
    return {p.relative_to(folder).as_posix(): p for p in sorted(folder.rglob("*")) if p.is_file()}


def listed():
    kept = ("incoming/", "previous/", "PCMieru/results/pcm-")
    return {name: digest(path) for name, path in files(MEDIUM).items() if not name.startswith(kept)}


def begin(size):
    if not subprocess.run(["findmnt", "-nro", "FSTYPE", str(MEDIUM)], capture_output=True, text=True).stdout.startswith("vfat"):
        raise SystemExit("the PC was not started from a stick")
    mount("rw")
    shutil.rmtree(MEDIUM / "incoming", ignore_errors=True)
    moved = json.loads(MOVED.read_text()) if MOVED.exists() else []
    for name, path in files(MEDIUM / "previous").items():
        if name not in moved:
            path.unlink()
    room = os.statvfs(MEDIUM)
    if room.f_bavail * room.f_frsize < size + SPARE:
        raise SystemExit("not enough space on the stick")


def add(name, piece):
    path = inside(MEDIUM / "incoming", name)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("ab") as new, open(piece, "rb") as file:
        shutil.copyfileobj(file, new, 1 << 20)
        new.flush()
        os.fsync(new.fileno())
    os.unlink(piece)


def swap(wanted):
    cold()
    for name, value in wanted.items():
        if digest(inside(MEDIUM / "incoming", name)) != value:
            raise SystemExit(f"did not arrive whole: {name}")
    moved = json.loads(MOVED.read_text()) if MOVED.exists() else []
    try:
        exchange(wanted, moved)
    except BaseException:
        for name in moved:  # back to what this PC was started from
            if (MEDIUM / "previous" / name).exists():
                (MEDIUM / "previous" / name).replace(MEDIUM / name)
        MOVED.unlink(missing_ok=True)
        raise


def exchange(wanted, moved):
    for name in wanted:
        path, before = inside(MEDIUM, name), inside(MEDIUM / "previous", name)
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.exists() and name not in moved:
            before.parent.mkdir(parents=True, exist_ok=True)
            moved.append(name)
            MOVED.write_text(json.dumps(moved))
            path.rename(before)
        (MEDIUM / "incoming").joinpath(name).replace(path)
    cold()
    for name, value in wanted.items():
        if digest(MEDIUM / name) != value:
            raise SystemExit(f"wrong on the stick, so the files before are back: {name}")


def close():
    try:
        shutil.rmtree(MEDIUM / "incoming", ignore_errors=True)
    finally:
        os.sync()
        mount("ro")


def main(op, *arguments):
    if op == "list":
        print(json.dumps(listed()))
    elif op == "open":
        begin(int(arguments[0]))
    elif op == "add":
        add(*arguments)
    elif op == "swap":
        swap(json.loads(Path(arguments[0]).read_text(encoding="utf-8")))
    elif op == "close":
        close()
    else:
        raise SystemExit(op)


if __name__ == "__main__":
    main(*sys.argv[1:])
