import base64
import contextlib
import io
import json
from pathlib import Path
import sys
import tarfile
import tempfile
import time
import types
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent / "app")]

import client  # noqa: E402
import session  # noqa: E402, F401 - it makes the collector importable
from link import network, operations, server, wifi  # noqa: E402
import modules.link as link_page  # noqa: E402
import start  # noqa: E402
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
