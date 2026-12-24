"""The console entry point and the only writer (the live medium)."""
import os
from pathlib import Path
import re
import tempfile

from collector import Collector, run, serialize, summary, Unavailable

MEDIUM = Path("/run/live/medium")
SPARE = 1024 * 1024  # stays free on the USB drive, for the folder and the new file next to the old one


def usb_path(path):
    return any(re.fullmatch(r"usb\d+", component) for component in path.parts)


def mounted_medium(mountinfo, sys_root=Path("/sys"), medium=MEDIUM):
    """Use the kernel mount record at live-boot's exact mountpoint."""
    records = []
    for line in mountinfo.splitlines():
        before, sep, after = line.partition(" - ")
        if not sep:
            continue
        parts, fs = before.split(), after.split()
        if len(parts) >= 6 and parts[4] == str(medium):
            records.append((parts, fs))
    if len(records) != 1:
        raise ValueError()
    parts, fs = records[0]
    if len(fs) < 3 or fs[0] != "vfat" or parts[3] != "/" or not re.fullmatch(r"\d+:\d+", parts[2]):
        raise ValueError()
    path = (sys_root / "dev/block" / parts[2]).resolve(strict=True)
    if not usb_path(path):
        raise ValueError()
    disk = path.parent if (path / "partition").exists() else path
    return parts[2], disk.name, "ro" in parts[5].split(",")


def live_medium():
    return mounted_medium(Path("/proc/self/mountinfo").read_text())


def results_directory(create=False):
    parent = MEDIUM / "PCMieru"
    directory = parent / "results"
    medium_device = MEDIUM.stat().st_dev
    if (parent.is_symlink() or parent.resolve() != parent or not parent.is_dir()
            or parent.stat().st_dev != medium_device):
        raise ValueError()
    if directory.is_symlink() or directory.resolve() != directory:
        raise ValueError()
    if not directory.exists() and create:
        directory.mkdir()
        parent_fd = os.open(parent, os.O_DIRECTORY | os.O_RDONLY | os.O_NOFOLLOW)
        try:
            os.fsync(parent_fd)
        finally:
            os.close(parent_fd)
    if directory.exists() and (not directory.is_dir() or directory.stat().st_dev != medium_device):
        raise ValueError()
    return directory


def save(document, identity, step=lambda name: None, overwrite=False):
    step("check")
    payload = serialize(document)
    timestamp = document["measuredAtUtc"]
    if not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", timestamp):
        raise ValueError()
    name = "pcm-condition-" + timestamp.replace("-", "").replace(":", "").replace("T", "-").removesuffix("Z") + ".json"
    save_payload(payload, name, identity, step, overwrite)


def save_payload(payload, name, identity, step=lambda name: None, overwrite=False):
    """overwrite is only for a file that this start of the program wrote itself."""
    if not re.fullmatch(r"pcm-[a-z]+-[0-9]{8}-[0-9]{6}\.(json|txt|png)", name):
        raise ValueError()
    device, disk, readonly = live_medium()
    if (device, disk) != identity or not readonly:
        raise ValueError()
    # Refuse unexpected directory/mount layouts before remounting.
    directory = results_directory()
    destination = directory / name
    temp = None
    try:
        step("remount")
        run(["mount", "-o", "remount,rw", str(MEDIUM)])
        if live_medium() != (device, disk, False):
            raise ValueError()
        step("space")
        room = os.statvfs(MEDIUM)
        if room.f_bavail * room.f_frsize < len(payload) + SPARE:
            raise OSError()
        step("write")
        results_directory(create=True)
        if destination.is_symlink() or destination.exists() and not overwrite:
            raise FileExistsError()
        fd, temp_name = tempfile.mkstemp(prefix=".pcm-", suffix=".tmp", dir=directory)
        temp = Path(temp_name)
        with os.fdopen(fd, "wb") as handle:
            handle.write(payload)
            handle.flush()
            os.fsync(handle.fileno())
        os.rename(temp, destination)
        temp = None
        dir_fd = os.open(directory, os.O_DIRECTORY | os.O_RDONLY | os.O_NOFOLLOW)
        try:
            os.fsync(dir_fd)
        finally:
            os.close(dir_fd)
        step("verify")
        # Read back from the USB drive, not from the copy still in memory.
        fd = os.open(destination, os.O_RDONLY | os.O_NOFOLLOW)
        try:
            os.posix_fadvise(fd, 0, 0, os.POSIX_FADV_DONTNEED)
        finally:
            os.close(fd)
        if destination.read_bytes() != payload:
            raise OSError()
    finally:
        try:
            if temp is not None:
                temp.unlink(missing_ok=True)
        finally:
            # Even if the rw remount failed or timed out, attempt restoration.
            if live_medium()[:2] == identity:
                run(["mount", "-o", "remount,ro", str(MEDIUM)])
            if live_medium() != (device, disk, True):
                raise ValueError()


def display(text):
    print(text, flush=True)
    try:
        fd = os.open("/dev/ttyS0", os.O_WRONLY | os.O_NOCTTY | os.O_NONBLOCK)
        try:
            os.write(fd, (text + "\n").replace("\n", "\r\n").encode("utf-8"))
        finally:
            os.close(fd)
    except OSError:
        pass


def main():
    display("Starting PCMieru USB")
    identity = None
    try:
        device, disk, readonly = live_medium()
        if readonly:
            identity = (device, disk)
    except (OSError, ValueError):
        disk = None
    steps = ["measure"]
    try:
        document = Collector(boot_disk=disk).collect(progress=display)
        display(summary(document))
        steps.append("find")
        if identity is None:
            raise ValueError()
        save(document, identity, steps.append)
        display("Saved")
    except Exception:
        # No exception strings or raw device output reach the console, only our own step name.
        display(f"Could not save (step: {steps[-1]})")
    display("Press Enter to power off")
    try:
        if "pcmieru.autopoweroff" not in Path("/proc/cmdline").read_text().split():
            input()
        run(["systemctl", "poweroff"])
    except (EOFError, OSError, Unavailable):
        display("Power off requested manually")


if __name__ == "__main__":
    main()
