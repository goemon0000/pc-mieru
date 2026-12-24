"""The connection over 127.0.0.1. Needs the openssl command, so it runs on Linux only."""
import json
import socket
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

import session  # noqa: F401  (puts ../collector on the path)
import collector
from link import server as servers
from link import srp

from tests import linkclient

LINUX = sys.platform.startswith("linux")


def echo(request, state):
    if request["op"] == "broken":
        raise KeyError("SECRET-SERIAL")
    if request["op"] == "no":
        raise servers.Refused("busy")
    if request["op"] == "who":
        return {"connection": state["connection"]}, None
    if request["op"] == "data":
        return {"bytes": 3, "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"}, b"abc"
    return {"echo": request["op"]}, None


@unittest.skipUnless(LINUX, "openssl is not run on this PC")
class Connection(unittest.TestCase):
    def server(self, **options):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        options.setdefault("prefix", 8)
        made = servers.Server(collector.run, echo, "127.0.0.1", run_dir=folder.name, **options)
        self.addCleanup(made.close)
        self.assertEqual(list(servers.Path(folder.name).iterdir()), [])  # no key stays behind
        return made

    def client(self, server, code=None, **options):
        client = linkclient.Client("127.0.0.1", server.port, code or server.code, timeout=5, **options)
        self.addCleanup(client.close)
        return client

    def wrong(self, server):
        return f"{(int(server.code) + 1) % 10 ** 8:08d}"

    def raw(self, server):
        sock = socket.create_connection(("127.0.0.1", server.port), 5)
        self.addCleanup(sock.close)
        return sock

    def closed(self, sock):
        try:
            return sock.recv(1) == b""
        except ConnectionError:
            return True

    def wait(self, condition):
        end = time.monotonic() + 3
        while not condition():
            self.assertLess(time.monotonic(), end)
            time.sleep(0.01)

    def test_requests_on_the_one_card(self):
        server = self.server(device="lo")
        self.assertRegex(server.code, r"\A\d{8}\Z")
        self.assertTrue(49152 <= server.port <= 65535)
        client = self.client(server)
        self.assertTrue(server.connected)
        self.assertEqual(client.call("x")[0], {"id": 1, "ok": True, "echo": "x"})
        self.assertEqual(client.call("data")[1], b"abc")
        self.assertEqual(client.call("no")[0]["error"], "busy")
        answer = client.call("broken")[0]
        self.assertEqual(answer["error"], "failed")
        self.assertNotIn("SECRET", json.dumps(answer))
        for body in (b"{", b"[1]", b"\xff\xfe", b"[" * 50000, b'{"id": true, "op": "x"}', b'{"id": 1, "op": 2}'):
            client.send_bytes(body)
            self.assertEqual(client.receive()["error"], "invalid", body[:30])
        self.assertEqual(client.call("x")[0]["echo"], "x")

    def test_each_connection_has_its_own_number(self):
        numbers = []
        for _ in range(2):  # a second server, as after a new code
            server = self.server()
            for _ in range(2):
                client = self.client(server)
                number = client.call("who")[0]["connection"]
                self.assertEqual(server.connection, number)
                numbers.append(number)
                client.close()
                self.wait(lambda: not server.connected)
                self.assertIsNone(server.connection)
            server.close()
        self.assertEqual(numbers, sorted(set(numbers)))

    def test_a_wrong_code_five_times_stops_the_tries(self):
        server = self.server()
        for at in range(5):
            self.assertFalse(server.locked.is_set(), at)
            with self.assertRaisesRegex(linkclient.Refused, "code"):
                self.client(server, self.wrong(server))
        self.assertTrue(server.locked.wait(3))
        # Not even the right code: the owner of the server ends it, and until then nothing is proven.
        with self.assertRaises((OSError, linkclient.Refused)):
            self.client(server)

    def test_a_pc_in_the_middle(self):
        server = self.server()
        with self.assertRaisesRegex(linkclient.Refused, "code"):
            self.client(server, certificate=b"the certificate of another")
        self.assertEqual(server.failures, 1)

    def test_nothing_is_done_before_the_proof(self):
        server = self.server()
        context = linkclient.ssl.SSLContext(linkclient.ssl.PROTOCOL_TLS_CLIENT)
        context.check_hostname, context.verify_mode = False, linkclient.ssl.CERT_NONE
        with context.wrap_socket(self.raw(server)) as sock:
            payload = json.dumps({"id": 1, "op": "x"}).encode()
            sock.sendall(len(payload).to_bytes(4, "big") + payload)
            answer = sock.recv(4096)
            self.assertIn(b"version", answer)
            self.assertNotIn(b"echo", answer)
        with context.wrap_socket(self.raw(server)) as sock:
            a = srp.Client("00000000", b"c").public.hex()
            for document in ({"format": "pcmieru-link/1", "a": a}, {"id": 1, "op": "x"}):
                payload = json.dumps(document).encode()
                sock.sendall(len(payload).to_bytes(4, "big") + payload)
                answer = sock.recv(4096)
            self.assertEqual(answer, b"")
        self.assertEqual(server.failures, 0)

    def test_too_large_a_message(self):
        server = self.server()
        client = self.client(server)
        client.sock.sendall((servers.LIMIT + 1).to_bytes(4, "big"))
        self.assertTrue(self.closed(client.sock))

    def test_silence_ends_a_connection(self):
        server = self.server(handshake=0.3, idle=0.3)
        client = self.client(server)
        started = time.monotonic()
        self.assertTrue(self.closed(client.sock))
        self.assertLess(time.monotonic() - started, 3)
        self.assertTrue(self.closed(self.raw(server)))
        # A trickle of bytes does not buy more time.
        sock = self.raw(server)
        sock.settimeout(0.05)
        started = time.monotonic()
        with self.assertRaises(OSError):
            while time.monotonic() - started < 3:
                sock.sendall(b"\x16")
                try:
                    if sock.recv(1) == b"":
                        raise ConnectionError()
                except TimeoutError:
                    pass
        self.assertLess(time.monotonic() - started, 2)

    def test_a_trickle_after_the_handshake_does_not_buy_time(self):
        server = self.server(handshake=0.3)
        context = linkclient.ssl.SSLContext(linkclient.ssl.PROTOCOL_TLS_CLIENT)
        context.check_hostname, context.verify_mode = False, linkclient.ssl.CERT_NONE
        with context.wrap_socket(self.raw(server)) as sock:
            sock.settimeout(0.05)
            started = time.monotonic()
            sock.sendall((1000).to_bytes(4, "big"))
            with self.assertRaises(OSError):
                while time.monotonic() - started < 3:
                    sock.sendall(b" ")
                    try:
                        if sock.recv(1) == b"":
                            raise ConnectionError()
                    except TimeoutError:
                        pass
            self.assertLess(time.monotonic() - started, 2)

    def test_only_four_wait_for_their_proof(self):
        server = self.server()
        waiting = [self.raw(server) for _ in range(4)]
        self.wait(lambda: server.waiting == 4)
        self.assertTrue(self.closed(self.raw(server)))
        waiting[0].close()
        self.wait(lambda: server.waiting == 3)
        self.client(server)

    def test_one_mothership_at_a_time(self):
        server = self.server()
        first = self.client(server)
        with self.assertRaisesRegex(linkclient.Refused, "inUse"):
            self.client(server)
        self.assertEqual(first.call("x")[0]["echo"], "x")
        first.close()
        self.wait(lambda: not server.connected)
        self.assertEqual(self.client(server).call("x")[0]["echo"], "x")
        self.assertEqual(server.failures, 0)

    def test_another_subnet_is_cut(self):
        server = self.server(prefix=32)
        with self.assertRaises((OSError, linkclient.Refused)):
            self.client(server, source="127.0.0.2")
        self.client(server)

    def test_close_cuts_who_is_connected(self):
        server = self.server()
        client = self.client(server)
        server.close()
        self.assertTrue(self.closed(client.sock))
        self.assertIsNone(server.code)
        with self.assertRaises(OSError):
            self.raw(server)

    def test_the_command_line(self):
        server = self.server()
        with patch("builtins.print") as printed:
            linkclient.main(["127.0.0.1", str(server.port), server.code, "status"])
        self.assertIn('"echo": "status"', printed.call_args[0][0])


class Certificate(unittest.TestCase):
    def test_no_key_stays_when_openssl_fails(self):
        def command(args):
            servers.Path(args[args.index("-keyout") + 1]).write_text("half a key")
            raise collector.Unavailable("error")
        with tempfile.TemporaryDirectory() as folder:
            with self.assertRaises(collector.Unavailable):
                servers.certificate(command, folder)
            self.assertEqual(list(servers.Path(folder).iterdir()), [])


class Names(unittest.TestCase):
    def test_only_names_of_the_mothership_are_written(self):
        with tempfile.TemporaryDirectory() as folder:
            for name in ("../pcm-screen-20261224-000000.png", "pcm-x.txt", "/etc/passwd"):
                with self.assertRaises(ValueError):
                    linkclient.keep(folder, name, b"")

    def test_the_sample_of_the_proofs(self):
        sample = linkclient.Path(__file__).resolve().parents[3] / "tests/Shared/usb-link/srp.json"
        for case in json.loads(sample.read_text(encoding="utf-8")):
            certificate, salt = bytes.fromhex(case["certificateHex"]), bytes.fromhex(case["saltHex"])
            client = srp.Client(case["code"], certificate, int(case["clientSecretHex"], 16))
            server = srp.Server(case["code"], certificate, salt, int(case["serverSecretHex"], 16))
            proof, wanted = client.answer(salt, server.public)
            self.assertEqual(
                (client.public.hex(), server.public.hex(), proof.hex(), wanted.hex()),
                tuple(case[k].lower() for k in ("clientPublicHex", "serverPublicHex", "clientProofHex", "serverProofHex")))
            self.assertEqual(server.check(client.public, proof), wanted)
