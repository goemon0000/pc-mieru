import base64
import contextlib
import hashlib
import io
import json
from pathlib import Path
import socket
import sys
import tarfile
import tempfile
import threading
import time
import types
import unittest
import zipfile
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent / "app")]

import client  # noqa: E402
import session  # noqa: E402, F401 - it makes the collector importable
from link import network, operations, server, wifi  # noqa: E402
import modules.link as link_page  # noqa: E402
import start  # noqa: E402
import stick  # noqa: E402
import ui  # noqa: E402


@unittest.skipUnless(sys.platform == "linux", "needs Linux")
class Development(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.home, self.memory = Path(folder.name) / "home", Path(folder.name) / "memory"
        self.later = mock.Mock()
        service = sys.modules[link_page.Link.__module__]
        for target, name, value in ((start, "HOME", self.home), (start, "MEMORY", self.memory),
                                    (start, "later", self.later), (service, "Server", service.Server),
                                    (link_page, "Link", link_page.Link), (ui, "App", type("App", (ui.App,), {})),
                                    (operations, "Operations", type("Operations", (operations.Operations,), {}))):
            patch = mock.patch.object(target, name, value)
            patch.start()
            self.addCleanup(patch.stop)
        start.install(server, operations, network, ui, link_page, wifi)
        self.app = mock.Mock()
        self.app.link.server = types.SimpleNamespace(code="12345678", port=50000)
        self.operations = operations.Operations(self.app, mock.Mock(), {})
        for part in start.PARTS:
            (self.home / part).mkdir(parents=True)
            (self.home / part / "old").touch()

    def ask(self, op, **fields):
        return self.operations({"op": op, **fields}, {})

    def call(self, op, **fields):
        """As the client of the main PC sees it."""
        fields, data = self.ask(op, **json.loads(json.dumps(fields)))
        return {"ok": True, **fields}, data

    def test_a_command_gives_its_output_and_its_end(self):
        out = io.BytesIO()
        number = self.ask("run", command="printf one; printf two >&2; exit 3")[0]["job"]
        self.assertEqual(client.follow(self, number, out), 3)
        self.assertEqual(out.getvalue(), b"onetwo")

    def test_ssh_is_for_the_one_key_on_the_stick(self):
        medium = self.home.parent / "medium"
        door, key = medium / start.DOOR, "ssh-ed25519 " + "A" * 68 + " test"
        door.parent.mkdir(parents=True)
        running = []

        def run(command, **_):
            running.append(command)
            return types.SimpleNamespace(returncode=3)
        with mock.patch.object(start, "MEDIUM", medium), mock.patch.object(start.subprocess, "run", run):
            start.open_door()
            self.assertEqual(running, [])  # no key, no SSH
            for text in ("", key + "\n" + key, 'command="x" ' + key, "ssh-rsa AAAA"):
                door.write_text(text)
                with self.assertRaises(ValueError):
                    start.open_door()
            self.assertFalse((self.memory / "ssh_allowed").exists())
            running.clear()
            door.write_text(key + "\r\n")
            start.open_door()
        self.assertEqual((self.memory / "ssh_allowed").read_text(), key + "\n")
        self.assertEqual((self.memory / "ssh_allowed").stat().st_mode & 0o777, 0o600)
        self.assertEqual([c[0] for c in running], ["systemctl", "ssh-keygen", "systemd-run"])
        config = (HERE / "sshd_config").read_text().splitlines()
        for line in ("AuthenticationMethods publickey", "PasswordAuthentication no", "KbdInteractiveAuthentication no",
                     "PermitRootLogin prohibit-password"):
            self.assertIn(line, config)

    def test_a_command_can_be_ended(self):
        number = self.ask("run", command="exec sleep 1000")[0]["job"]
        self.ask("stop", job=number)
        self.assertEqual(client.follow(self, number, io.BytesIO()), -9)

    def test_a_file_arrives_whole_and_stays_in_its_folder(self):
        data = bytes(range(256)) * 400
        client.put(self, "a.bin", data)
        self.assertEqual((self.memory / "files/a.bin").read_bytes(), data)
        self.assertGreater(server.LIMIT, len(base64.b64encode(data[:client.CHUNK])) + 1000)
        for name in ("../x", "/x", ".x", "", None):
            with self.assertRaises(server.Refused):
                self.ask("put", name=name, at=0, data="")

    def test_the_files_of_the_stick_are_replaced(self):
        medium = self.home.parent / "medium"
        files = {"live/filesystem.squashfs": b"one", "live/vmlinuz": b"same", "PCMieru/results/pcm-x.json": b"mine"}
        for name, data in files.items():
            (medium / name).parent.mkdir(parents=True, exist_ok=True)
            (medium / name).write_bytes(data)
        running = (medium / "live/filesystem.squashfs").open("rb")
        self.addCleanup(running.close)
        # The commands run here instead of on another PC; mounting and the caches need root.
        patches = (mock.patch.object(stick, "MEDIUM", medium), mock.patch.object(stick, "MOVED", self.memory / "moved"),
                   mock.patch.object(stick, "mount"), mock.patch.object(stick, "cold"), mock.patch.object(stick, "SPARE", 0),
                   mock.patch.object(stick.subprocess, "run", return_value=mock.Mock(stdout="vfat\n")),
                   mock.patch.object(client, "PART", 4))
        for patch in patches:
            patch.start()
            self.addCleanup(patch.stop)
        ends = {}

        def call(op, **fields):
            if op != "run":
                return ({"ok": True, "ended": ends[fields["job"]][0]}, ends[fields["job"]][1][fields["at"]:]) if op == "job" \
                    else self.call(op, **fields)
            words, out, ended = client.shlex.split(fields["command"])[3:], io.StringIO(), 0
            words = [str(self.memory / w) if w.startswith("files/") else w for w in words]
            try:
                with contextlib.redirect_stdout(out):
                    stick.main(*words)
            except SystemExit as exc:
                ended, text = 1, str(exc)
                out.write(text)
            ends[len(ends)] = ended, out.getvalue().encode()
            return {"ok": True, "job": len(ends) - 1}, None

        def update(**changed):
            path = self.home.parent / "new.zip"
            with zipfile.ZipFile(path, "w") as archive:
                for name, data in {"live/filesystem.squashfs": b"two, longer", "live/vmlinuz": b"same", **changed}.items():
                    archive.writestr(name, data)
            with contextlib.redirect_stdout(io.StringIO()) as said:
                client.stick(types.SimpleNamespace(call=call), path)
            return said.getvalue()

        def now():
            return {name: path.read_bytes() for name, path in stick.files(medium).items()}

        self.assertIn("1 of 2 files differ", update())
        first = {**files, "live/filesystem.squashfs": b"two, longer", "previous/live/filesystem.squashfs": b"one"}
        self.assertEqual(now(), first)
        self.assertEqual(running.read(), b"one")
        self.assertIn("0 of 2 files differ", update())
        update(**{"live/filesystem.squashfs": b"three"})  # in the same start: "one" is what the PC runs from
        self.assertEqual(now(), {**first, "live/filesystem.squashfs": b"three"})
        (self.memory / "moved").unlink()  # started again
        update(**{"live/filesystem.squashfs": b"four", "new/empty": b""})
        last = {**first, "live/filesystem.squashfs": b"four", "previous/live/filesystem.squashfs": b"three", "new/empty": b""}
        self.assertEqual(now(), last)
        back = {**files, "live/filesystem.squashfs": b"three", "new/empty": b""}  # what the PC runs from
        digest = stick.digest  # the stick gives something else back than was written
        with mock.patch.object(stick, "digest", lambda path: digest(path) if "incoming" in path.parts else "wrong"):
            with self.assertRaisesRegex(SystemExit, "files before are back"):
                update()
        self.assertEqual(now(), back)
        with mock.patch.object(stick, "add", lambda name, piece: stick.inside(medium / "incoming", name).parent.mkdir(
                parents=True, exist_ok=True) or stick.inside(medium / "incoming", name).write_bytes(b"broken")):
            with self.assertRaisesRegex(SystemExit, "did not arrive whole"):
                update()
        self.assertEqual(now(), back)
        with self.assertRaisesRegex(SystemExit, "not a path"):
            update(**{"../x": b""})

    def test_a_new_program_replaces_the_old_one_and_can_go_back(self):
        client.put(self, "p.tar.gz", client.program())
        self.ask("load", name="p.tar.gz")
        self.assertTrue((self.home / "app/main.py").is_file())
        self.assertTrue((self.home / "collector/VERSION").read_text().endswith("+dev\n"))
        self.assertFalse((self.home / "app/tests").exists())
        self.assertEqual([call.args[1] for call in self.later.call_args_list], [start.UNDO, "pcmieru-dev-restart"])
        self.assertEqual((self.memory / "code").stat().st_mode & 0o777, 0o600)
        with mock.patch.object(start.subprocess, "run") as run:
            start.undo()
            run.assert_called_once()
        self.assertTrue((self.home / "app/old").is_file())
        self.assertTrue((self.home / "collector/old").is_file())
        self.assertTrue((self.memory / "resume").exists())

    def test_after_keep_nothing_goes_back(self):
        client.put(self, "p.tar.gz", client.program())
        self.ask("load", name="p.tar.gz")
        with mock.patch.object(start.subprocess, "run") as run:
            self.ask("keep")
            run.reset_mock()
            start.undo()
            run.assert_not_called()
        self.assertTrue((self.home / "app/main.py").is_file())

    def test_something_else_is_not_loaded(self):
        packed = io.BytesIO()
        with tarfile.open(fileobj=packed, mode="w:gz"):
            pass
        client.put(self, "p.tar.gz", packed.getvalue())
        with self.assertRaises(server.Refused):
            self.ask("load", name="p.tar.gz")
        self.assertTrue((self.home / "app/old").is_file())

    def test_the_code_and_port_come_back_once(self):
        (self.memory / "code").write_text(json.dumps({"code": "12345678", "port": 0}))
        (self.memory / "resume").touch()
        service = sys.modules[operations.__name__.rpartition(".")[0] + ".service"]
        for same in (True, False):
            with mock.patch.object(server, "certificate", return_value=(None, b"")):
                one = service.Server(None, None, "127.0.0.1", 8)
            self.addCleanup(one.close)
            self.assertEqual(one.code == "12345678", same)

    def test_the_code_waits_for_the_address_of_the_router(self):
        (self.memory / "code").write_text(json.dumps({"code": "12345678", "port": 50000}))
        (self.memory / "resume").touch()
        service = sys.modules[operations.__name__.rpartition(".")[0] + ".service"]
        for address, waits in (("169.254.3.4", True), ("192.168.10.20", False)):
            one = types.SimpleNamespace()
            with mock.patch.object(start.socket, "socket"):
                service.Server.bind(one, address, None)
            self.assertEqual((one.code, (self.memory / "resume").exists()), ("12345678", waits))

    def on_stick(self):
        """A stick whose file for the next start is in the folder of this test; mounting needs root."""
        medium = self.home.parent / "medium"
        (medium / "PCMieru").mkdir(parents=True)
        mount = mock.Mock()
        for patch in (mock.patch.object(start, "MEDIUM", medium), mock.patch.object(start.subprocess, "run", mount)):
            patch.start()
            self.addCleanup(patch.stop)
        return medium / start.ONCE, mount

    def test_after_a_restart_the_code_and_port_count_once_more(self):
        once, mount = self.on_stick()
        self.app.link.wifi = None
        with mock.patch.object(operations.Operations, "on_screen", lambda self, call: call()):
            with mock.patch.object(operations.Operations, "may_start", return_value=False):
                with self.assertRaisesRegex(server.Refused, "busy"):
                    self.ask("reboot")
            with mock.patch.object(operations.Operations, "may_start", return_value=True):
                self.app.link.wifi = "a network"
                with self.assertRaisesRegex(server.Refused, "wifi"):
                    self.ask("reboot")
                self.assertFalse(once.exists())
                self.later.assert_not_called()
                self.app.link.wifi = None
                self.ask("reboot")
        self.later.assert_called_once_with(1, "pcmieru-dev-reboot", "systemctl", "reboot")
        self.assertEqual([call.args[0][2] for call in mount.call_args_list], ["remount,rw", "remount,ro"])
        mount.reset_mock()
        for back in (True, False):  # the next start, and the one after it
            start.install(server, operations, network, ui, link_page, wifi)
            self.assertFalse(once.exists())
            self.assertEqual((self.memory / "resume").exists(), back)
            (self.memory / "resume").unlink(missing_ok=True)
        self.assertEqual([call.args[0][2] for call in mount.call_args_list], ["remount,rw", "remount,ro"])
        self.assertEqual(json.loads((self.memory / "code").read_text()), {"code": "12345678", "port": 50000})

    def test_something_else_on_the_stick_is_no_code(self):
        once, mount = self.on_stick()
        for text in ("", "[]", "{}", '{"code": "1234567", "port": 50000}', '{"code": "12345678", "port": 80}',
                     '{"code": "12345678", "port": "50000"}', '{"code": 12345678, "port": 50000}'):
            once.write_text(text)
            start.came_back()
            self.assertFalse(once.exists(), text)
            self.assertFalse((self.memory / "resume").exists(), text)

    def test_a_code_that_stays_on_the_stick_is_not_used(self):
        once, mount = self.on_stick()
        once.write_text('{"code": "12345678", "port": 50000}')
        with mock.patch.object(Path, "unlink", side_effect=OSError):
            start.came_back()
        self.assertFalse((self.memory / "resume").exists())
        self.assertEqual(mount.call_args.args[0][2], "remount,ro")

    def test_a_code_that_is_to_stay_counts_in_every_start_and_connection(self):
        once, mount = self.on_stick()
        stay = once.parent / Path(start.STAY).name
        stay.write_text('{"code": "87654321", "port": 50001}')
        once.write_text('{"code": "12345678", "port": 50000}')
        service = sys.modules[operations.__name__.rpartition(".")[0] + ".service"]
        for _ in range(2):  # two starts
            start.install(server, operations, network, ui, link_page, wifi)
            self.assertFalse(once.exists())
            for _ in range(2):  # the connection was lost in between
                one = types.SimpleNamespace()
                with mock.patch.object(start.socket, "socket") as made:
                    service.Server.bind(one, "192.168.10.20", None)
                self.assertEqual(one.code, "87654321")
                made.return_value.bind.assert_called_once_with(("192.168.10.20", 50001))
        self.assertTrue(stay.exists())
        self.assertEqual(len(mount.call_args_list), 2)  # only to remove the other file

    def test_something_else_does_not_stay(self):
        once, _ = self.on_stick()
        (once.parent / Path(start.STAY).name).write_text('{"code": "1234567", "port": 50000}')
        start.came_back()
        self.assertFalse((self.memory / "resume").exists() or (self.memory / "stay").exists())

    def test_the_pc_is_found_by_its_port(self):
        with socket.create_server(("127.0.0.1", 0)) as listening:
            port = listening.getsockname()[1]
            self.assertEqual(client.find(port, ["127.0.0.9"]), "127.0.0.1")
        with self.assertRaises(SystemExit):
            client.find(port, ["127.0.0.9"])

    def started(self, link, meanwhile=None):
        """Runs the screen of a start with this connection until the thread that connects has ended."""
        page = types.SimpleNamespace(link=link, closed=mock.Mock())

        class App(ui.App):
            def __init__(self):
                self.pages, self.done = [(types.SimpleNamespace(session=None, closed=mock.Mock()), None, 0)], False
                self.limit = time.monotonic() + 10

            def open(self, page):
                self.pages.append((page, None, 0))

            def step(self):
                if meanwhile and self.page is page:
                    meanwhile(self)
                time.sleep(0.01)
                running = any(t.name == "connect" for t in threading.enumerate())
                self.done = not running or time.monotonic() > self.limit

        with mock.patch.object(link_page, "page", return_value=page), mock.patch.object(start, "PAUSE", 0.05):
            App().run()
        self.assertFalse([t for t in threading.enumerate() if t.name == "connect"])

    def link(self, *ends):
        """Each start ends with the next (state, problem)."""
        ends, link = iter(ends), types.SimpleNamespace(state="off", problem=None, starts=0)

        def begin():
            link.starts += 1
            link.state, link.problem = next(ends)
        link.start = begin
        return link

    def test_the_connection_begins_by_itself(self):
        link = self.link(("off", "noCable"), ("off", "noAddress"), ("on", None), ("off", None))
        seen = []

        def lost(app):
            """A check is on the screen when the router goes away."""
            if link.state == "on":
                seen.append(link.starts)
                if len(seen) == 100:  # long enough to have been noticed
                    app.open(mock.Mock(name="the page of a check"))
                    link.state, link.problem = "off", "lost"
        self.started(link, lost)
        self.assertEqual((link.starts, set(seen)), (4, {3}))

    def test_someone_at_the_keyboard_decides(self):
        wireless = object.__new__(link_page.WifiPage)
        wireless.job = None
        link = self.link(("off", None))  # "End" was pressed
        self.started(link)
        self.assertEqual(link.starts, 1)
        link = self.link(*[("off", "noCable")] * 1000)
        self.started(link, lambda app: app.open(mock.Mock(name="the page for wireless networks")))
        self.assertLess(link.starts, 3)
        for problem, page in (("locked", None), ("wifiLost", None), ("lost", wireless)):
            link, looks = self.link(("on", None), ("off", None)), []

            def stop(app):
                looks.append(1)
                if len(looks) == 100:
                    if page:
                        app.open(page)
                    link.state, link.problem = "off", problem
            self.started(link, stop)
            self.assertEqual(link.starts, 1, problem)

    def test_a_network_is_tried_beside_the_cable(self):
        app, session = mock.Mock(), types.SimpleNamespace(wifi_notes=["way: usual"], command=mock.Mock())
        app.link = link = link_page.Link(app, session, network=mock.Mock(), machine={})
        link.state = "on"
        with mock.patch.object(network.Network, "start", side_effect=network.Problem("noWifi")), \
                mock.patch.object(network.Network, "stop") as stop:
            link.start(wifi.Wifi(b"home", "wlan0", -50.0, psk=True, password="password"))
            limit = time.monotonic() + 10
            while time.monotonic() < limit and "end: " not in (self.memory / "job-1").read_text():
                time.sleep(0.01)
            stop.assert_not_called()
        self.assertEqual(link.state, "on")
        self.assertRegex((self.memory / "job-1").read_text(), r"way: usual\nend: noWifi after \d+ s\n")
        self.assertEqual((self.memory / "wifi").stat().st_mode & 0o777, 0o600)
        for call in session.command.call_args_list:
            self.assertIn("wlan0", " ".join(call.args[0]))


class MainPc(unittest.TestCase):
    def test_the_zip_is_compared_by_its_contents(self):  # runs on Windows too, with the Python of the main PC
        packed = io.BytesIO()
        with zipfile.ZipFile(packed, "w") as archive:
            archive.writestr("live/", b"")
            archive.writestr("live/a", b"0123456789")
            archive.writestr("empty", b"")
        with zipfile.ZipFile(packed) as archive, mock.patch.object(client, "PART", 4):
            self.assertEqual(client.hashes(archive), {"live/a": hashlib.sha256(b"0123456789").hexdigest(),
                                                      "empty": hashlib.sha256(b"").hexdigest()})


    def test_after_a_restart_it_waits_for_the_other_start(self):
        made = []

        class Fake:
            """The PC before the restart, then nobody, then one that is cut, then the PC after it."""
            starts = [b"one", OSError, b"one", ConnectionError, b"two"]

            def __init__(self, *where):
                self.start, self.closed = self.starts[len(made)], False
                made.append(self)
                self.where, self.asked = where, []
                if self.start is OSError:
                    raise OSError

            def call(self, op, **fields):
                self.asked.append(op)
                if op == "job" and self.start is ConnectionError:
                    raise ConnectionError
                return ({"ok": True, "job": 1, "ended": 0}, self.start) if op == "job" else ({"ok": True, "job": 1}, None)

            def close(self):
                self.closed = True

        with mock.patch.object(client.linkclient, "Client", Fake), mock.patch.object(client.time, "sleep"), \
                contextlib.redirect_stdout(io.StringIO()) as said:
            client.main(["192.0.2.1", "50000", "12345678", "reboot"])
        self.assertEqual(len(made), 5)
        self.assertEqual([one.asked.count("reboot") for one in made], [1, 0, 0, 0, 0])
        self.assertEqual({one.where for one in made}, {("192.0.2.1", 50000, "12345678")})
        self.assertTrue(all(one.closed for one in made if one.start is not OSError))
        self.assertIn("started again", said.getvalue())


class Erasing(unittest.TestCase):
    def test_the_erasing_and_the_text_start_stay_as_they_are(self):
        for mode, changed in (("erase", False), ("text", False), (None, True)):
            program = types.SimpleNamespace(main=mock.Mock(), cmdline_words=lambda text, mode=mode: {"mode": mode})
            with mock.patch.dict(sys.modules, {"main": program}), mock.patch.object(start, "install") as install, \
                    mock.patch.object(start.Path, "read_text", return_value=""), contextlib.redirect_stdout(io.StringIO()):
                start.main([])
            self.assertEqual(install.called, changed)
            program.main.assert_called_once_with()


if __name__ == "__main__":
    unittest.main()
