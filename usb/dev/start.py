"""Starts the screen of a development stick: the main PC may also run commands and replace the program.

Only "PCM_DEV=1 build.sh" puts this file into an image. The program itself has no hook for it, so a stick that is
given to others cannot do any of this. See README.md in this folder. The erasing start stays as it is.

The connection by cable begins by itself, so that nobody has to be at the keyboard.
Everything is kept in memory and is gone when the power is off, but for the port and the code of the connection: when the
main PC asks for a restart they wait on the stick for the next start, which removes them before it uses them. Someone can
also put them on the stick to stay (STAY); then every start and every new connection has the same ones."""
import base64
import contextlib
import dataclasses
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import sys
import tarfile
import threading
import time

HOME = Path("/opt/pcmieru")
MEMORY = Path("/run/pcmieru-dev")
MEDIUM = Path("/run/live/medium")
ONCE = "PCMieru/dev-once.json"  # on the stick, from the restart that the main PC asked for until the start after it
STAY = "PCMieru/dev-stay.json"  # the same two, for every start; nothing here writes it
DOOR = "PCMieru/dev-ssh.pub"  # one public key; who has the private one may use SSH. Nothing here writes it
PARTS = ("app", "collector")  # what a new program replaces; not this folder, so that the way back stays
NAME = re.compile(r"[A-Za-z0-9_][A-Za-z0-9._+-]{0,99}")
SERVICE, UNDO = "pcmieru.service", "pcmieru-dev-undo"
TRIAL = 120  # seconds a new program has until the main PC must have come back
PIECE = 4 * 1024 * 1024  # of the output of a command, in one answer
PATIENCE = 8  # seconds; the main PC must ask again within 15
PAUSE = 10  # seconds before the next try to connect, long enough to press a button of the page
TEXT = {
    "dev.mark": ("開発用（配布しないでください）", "Development only. Do not give away"),
    "dev.trying": ("無線 LAN を試しています（長くて 2 分ほど）", "Trying the Wi-Fi network (at most about 2 minutes)"),
    "dev.joined": ("無線 LAN につながりました", "Joined the Wi-Fi network"),
    "dev.notJoined": ("無線 LAN につながりませんでした。記録は母艦から読めます",
                      "Could not join the Wi-Fi network. The main PC can read the record"),
}


def private(path, text):
    """Writes a file that only root can read."""
    path.unlink(missing_ok=True)
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w", encoding="utf-8") as file:
        file.write(text)


def later(seconds, name, *command):
    """Outside this service, which the command is going to end."""
    subprocess.run(["systemd-run", "--quiet", "--collect", f"--on-active={seconds}", "--timer-property=AccuracySec=100ms",
                    f"--unit={name}", *command], check=True, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                   stderr=subprocess.DEVNULL, timeout=10)


@contextlib.contextmanager
def writable():
    """The stick, which is read-only again after."""
    try:
        subprocess.run(["mount", "-o", "remount,rw", str(MEDIUM)], check=True, timeout=120)
        yield MEDIUM / ONCE
    finally:
        os.sync()
        subprocess.run(["mount", "-o", "remount,ro", str(MEDIUM)], check=True, timeout=120)


def use(text):
    """The next connection has this port and code. Anything else than a port and a code is an error."""
    kept = json.loads(text)
    if not re.fullmatch(r"[0-9]{8}", kept["code"]) or type(kept["port"]) is not int or not 1024 <= kept["port"] <= 65535:
        raise ValueError("not a port and a code")
    private(MEMORY / "code", json.dumps({"code": kept["code"], "port": kept["port"]}))
    (MEMORY / "resume").touch()


def came_back():
    """After a restart that the main PC asked for its port and code count once more, as after a new program.
    Those that stay on the stick count in every start."""
    if (MEDIUM / ONCE).exists():
        with contextlib.suppress(Exception):  # a new code then, as in any other start
            with writable() as path:
                text = path.read_text(encoding="utf-8")
                path.unlink()
            use(text)
    if (MEDIUM / STAY).exists():
        with contextlib.suppress(Exception):
            use((MEDIUM / STAY).read_text(encoding="utf-8"))
            (MEMORY / "stay").touch()


def open_door():
    """SSH for the one key on the stick, in its own unit: it stays while the screen starts again.

    The key of this PC is made in every start and stays in memory. The main PC reads it through the connection
    that has the code (ssh_host.pub), so it does not have to trust the first answer."""
    unit, host = "pcmieru-dev-ssh", MEMORY / "ssh_host"
    if not (MEDIUM / DOOR).exists():
        return
    if subprocess.run(["systemctl", "is-active", "--quiet", unit], timeout=10).returncode == 0:
        return
    key = (MEDIUM / DOOR).read_text(encoding="ascii").strip()
    if not re.fullmatch(r"ssh-ed25519 [A-Za-z0-9+/]{68}( [A-Za-z0-9@._-]+)?", key):
        raise ValueError("not one public key")
    private(MEMORY / "ssh_allowed", key + "\n")
    if not host.exists():
        subprocess.run(["ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-C", "", "-f", str(host)], check=True,
                       stdin=subprocess.DEVNULL, timeout=60)
    subprocess.run(["systemd-run", "--quiet", "--collect", f"--unit={unit}", "--property=RuntimeDirectory=sshd",
                    "--property=Restart=on-failure", "--property=RestartSec=5",
                    "/usr/sbin/sshd", "-D", "-f", str(HOME / "dev/sshd_config")],
                   check=True, stdin=subprocess.DEVNULL, timeout=10)


def swap(source, target):
    """Puts the parts in source in the place of those of the program, and those into target."""
    target.mkdir()
    for part in PARTS:
        shutil.move(HOME / part, target / part)
        shutil.move(source / part, HOME / part)


def undo():
    """The new program did not let the main PC back in: the one before returns."""
    good, bad = MEMORY / "good", MEMORY / "bad"
    if not good.exists():
        return
    shutil.rmtree(bad, ignore_errors=True)
    swap(good, bad)
    shutil.rmtree(good)
    (MEMORY / "resume").touch()
    subprocess.run(["systemctl", "restart", SERVICE], check=True)


class Work:
    """Something that runs while the main PC asks for its output."""

    def __init__(self, number):
        self.path, self.ended, self.process = MEMORY / f"job-{number}", None, None
        self.path.touch(0o600)

    def command(self, text):
        with self.path.open("ab") as out:
            self.process = subprocess.Popen(["/bin/bash", "-c", text], stdin=subprocess.DEVNULL, stdout=out, stderr=out,
                                            cwd=MEMORY, env={**os.environ, "LC_ALL": "C.UTF-8"}, start_new_session=True)
        threading.Thread(target=self.reap, daemon=True).start()
        return self

    def reap(self):
        self.ended = self.process.wait()

    def say(self, line):
        with self.path.open("a", encoding="utf-8") as out:
            out.write(line + "\n")


def install(server, operations, network, ui, link_page, wifi):
    """Adds the operations to the checking start. The arguments are the modules of the program."""
    Refused, described = server.Refused, operations.described
    jobs = {}
    MEMORY.mkdir(mode=0o700, exist_ok=True)
    came_back()
    with contextlib.suppress(Exception):  # the screen and the other connection work without it
        open_door()

    def new_job():
        number = max([int(p.name[4:]) for p in MEMORY.glob("job-*")], default=0) + 1
        jobs[number] = Work(number)
        return number, jobs[number]

    def place(request):
        name = request.get("name")
        if not isinstance(name, str) or not NAME.fullmatch(name):
            raise Refused("invalid")
        folder = MEMORY / "files"
        folder.mkdir(mode=0o700, exist_ok=True)
        return folder / name

    def op_run(self, request, state):
        if not isinstance(request.get("command"), str):
            raise Refused("invalid")
        number, job = new_job()
        job.command(request["command"])
        return {"job": number}, None

    def op_job(self, request, state):
        """The output from "at" on, and how it ended. Waits a moment for something new."""
        job, at = jobs.get(request.get("job")), request.get("at", 0)
        if job is None or type(at) is not int or at < 0:
            raise Refused("notFound")
        limit = time.monotonic() + PATIENCE
        while job.ended is None and job.path.stat().st_size <= at and time.monotonic() < limit:
            time.sleep(0.1)
        ended = job.ended  # before reading: what was written until then is in the file
        with job.path.open("rb") as file:
            file.seek(at)
            data = file.read(PIECE)
        return {"ended": ended if len(data) < PIECE else None, **described("output", data)}, data

    def op_stop(self, request, state):
        job = jobs.get(request.get("job"))
        if job is None or job.process is None:
            raise Refused("notFound")
        if job.ended is None:
            os.killpg(job.process.pid, signal.SIGKILL)
        return {}, None

    def op_put(self, request, state):
        path, at = place(request), request.get("at")
        if type(at) is not int or at != (path.stat().st_size if at and path.exists() else 0):
            raise Refused("invalid")
        with path.open("ab" if at else "wb") as file:
            file.write(base64.b64decode(request.get("data", ""), validate=True))
        return {"path": str(path)}, None

    def op_load(self, request, state):
        """Replaces the program with the one in a file that was put, and starts it. Without "keep" it goes back."""
        new, good = MEMORY / "new", MEMORY / "good"
        if good.exists():
            raise Refused("busy")
        shutil.rmtree(new, ignore_errors=True)
        with tarfile.open(place(request)) as archive:
            archive.extractall(new, filter="data")
        if not all((new / name).is_file() for name in ("app/main.py", "collector/collector.py", "collector/VERSION")):
            raise Refused("invalid")
        listening = self.app.link.server
        private(MEMORY / "code", json.dumps({"code": listening.code, "port": listening.port}))
        swap(new, good)
        (MEMORY / "resume").touch()
        later(TRIAL, UNDO, "/usr/bin/python3", "-B", str(HOME / "dev/start.py"), "undo")
        later(1, "pcmieru-dev-restart", "systemctl", "restart", SERVICE)
        return {}, None

    def op_keep(self, request, state):
        subprocess.run(["systemctl", "stop", UNDO + ".timer"], stderr=subprocess.DEVNULL, timeout=10)
        shutil.rmtree(MEMORY / "good", ignore_errors=True)
        return {}, None

    def op_reboot(self, request, state):
        """Restarts the PC. The main PC comes back with the same port and code, once and only by cable."""
        def leave():
            if not self.may_start():
                raise Refused("busy")
            link = self.app.link
            if link.wifi:  # its password is not kept, so the PC would not come back
                raise Refused("wifi")
            with writable() as path:
                private(path, json.dumps({"code": link.server.code, "port": link.server.port}))
            later(1, "pcmieru-dev-reboot", "systemctl", "reboot")
        self.on_screen(leave)
        return {}, None

    def op_wifi(self, request, state):
        """Joins the network that was chosen on the screen once more, while the cable stays connected."""
        try:
            kept = json.loads((MEMORY / "wifi").read_text(encoding="utf-8"))
        except FileNotFoundError:
            raise Refused("notFound") from None
        chosen = wifi.Wifi(**{**kept, "ssid": bytes.fromhex(kept["ssid"])})
        return {"job": trial(self.app, self.session, chosen)}, None

    def op_choose(self, request, state):
        """Shows the page to choose a wireless network, for someone at the keyboard."""
        def show():
            if not self.may_start():
                raise Refused("busy")
            self.app.open(link_page.WifiPage(self.app, self.app.link))
        self.on_screen(show)
        return {}, None

    def trial(app, session, chosen):
        number, job = new_job()

        def tell(key, tone, seconds):
            app.post(lambda: app.tell(key, tone, seconds))

        def work():
            net, begin = network.Network(session), time.monotonic()
            net.lock = app.link.network.lock  # a search uses the same card
            tell("dev.trying", "", 200)
            word = "failed"
            try:
                found = net.start(lambda: False, chosen)
                word = "joined"
                job.say(f"address: {found[1]}/{found[2]}")
            except network.Problem as exc:
                word = exc.word
            except Exception as exc:
                job.say(f"error: {type(exc).__name__}")
            finally:
                # Not net.stop(): it would take the cable away too.
                net.quietly(["systemctl", "stop", network.JOINER.format(chosen.card)])
                net.quietly(["ip", "addr", "flush", "dev", chosen.card])
                net.quietly(["ip", "link", "set", "dev", chosen.card, "down"])
                for line in session.wifi_notes:
                    job.say(line)
                job.say(f"end: {word} after {time.monotonic() - begin:.0f} s")
                job.ended = 0 if word == "joined" else 1
                tell(*(("dev.joined", "good", 20) if word == "joined" else ("dev.notJoined", "warning", 20)))

        threading.Thread(target=work, daemon=True).start()
        return number

    class Server(server.Server):
        """After a new program was loaded, the main PC comes back with the same code and port."""

        def bind(self, address, device):
            resume = MEMORY / "resume"
            if not resume.exists():
                return super().bind(address, device)
            # Without the router it may still give another address, for the same code.
            if not address.startswith("169.254.") and not (MEMORY / "stay").exists():
                resume.unlink()
            kept = json.loads((MEMORY / "code").read_text(encoding="utf-8"))
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            if device:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_BINDTODEVICE, device.encode() + b"\0")
            sock.bind((address, kept["port"]))
            sock.listen(8)
            sock.settimeout(0.2)
            self.code = kept["code"]
            return sock

    class Link(link_page.Link):
        def start(self, wifi=None):
            if wifi:
                private(MEMORY / "wifi", json.dumps({**dataclasses.asdict(wifi), "ssid": wifi.ssid.hex()}))
                if self.state == "on" and not self.wifi:
                    trial(self.app, self.session, wifi)
                    return
            super().start(wifi)

    checking = operations.Operations
    for method in (op_run, op_job, op_stop, op_put, op_load, op_keep, op_reboot, op_wifi, op_choose):
        setattr(checking, method.__name__, method)
        checking.OPS += (method.__name__[3:],)
    service = sys.modules[link_page.Link.__module__]
    service.Server, link_page.Link = Server, Link

    plain_init, plain_layout, plain_run = ui.App.__init__, ui.App.layout, ui.App.run

    def init(self, *arguments, **options):
        plain_init(self, *arguments, **options)
        self.words.add(TEXT)

    def layout(self, page, width, height):
        plain_layout(self, page, width, height)
        side = max(self.px(24), (width - self.px(960)) // 2)
        self.pen.text((side, height - self.px(32)), self.words("dev.mark"), ui.DANGER, self.fonts.get(13), anchor="lm")

    def run(self):
        if len(self.pages) == 1:
            page = link_page.page(self, self.pages[0][0].session)
            self.open(page)
            threading.Thread(target=connect, args=(self, page), name="connect", daemon=True).start()
        return plain_run(self)

    def connect(app, page):
        """The cable or the router can take a while, and can be gone for a while later, during a check too.

        Whoever ends it, chooses Wi-Fi or, before it was connected once, opens another page decides from there on."""
        link, was_on, choosing = page.link, False, link_page.WifiPage.__module__
        while app.page is page or was_on and type(app.page).__module__ != choosing:
            link.start()
            while link.state != "off":
                was_on = was_on or link.state == "on"
                time.sleep(0.2)
            if link.problem in (None, "locked", "wifiLost"):
                return
            time.sleep(PAUSE)

    ui.App.__init__, ui.App.layout, ui.App.run = init, layout, run


def main(arguments):
    if arguments == ["undo"]:
        undo()
        return
    sys.path.insert(0, str(HOME / "app"))
    import main as program
    if program.cmdline_words(Path("/proc/cmdline").read_text()).get("mode") not in ("text", "erase"):
        import modules.link as link_page
        from link import network, operations, server, wifi
        import ui
        install(server, operations, network, ui, link_page, wifi)
    program.main()


if __name__ == "__main__":
    main(sys.argv[1:])
