"""pcmieru-link/1: TLS, the proof of the 8 digits, and one request after another (SPEC-USB-TOOLS.md, section 6).

Nothing here is logged: not the code, not the key and not what is asked."""
import ipaddress
import itertools
import json
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import tempfile
import threading

from . import srp

FORMAT = "pcmieru-link/1"
LIMIT = 64 * 1024  # of a message of the other side
WAITING = 4  # connections that have not proven the code yet
TRIES = 5  # wrong codes
HANDSHAKE, IDLE = 10, 15  # seconds
# One count for all servers: after a new code, no connection has the number of an earlier one.
NUMBERS = itertools.count(1)


class Refused(Exception):
    """A request that is answered with an error word."""


def certificate(command, run_dir):
    """A new key and a certificate signed by itself: (context of the server, certificate as DER).

    The files are in memory (/run), for this user only, and gone when this returns."""
    folder = Path(tempfile.mkdtemp(prefix="pcmieru-link-", dir=run_dir))
    try:
        key, public = folder / "key.pem", folder / "cert.pem"
        command(["openssl", "req", "-x509", "-newkey", "ec", "-pkeyopt", "ec_paramgen_curve:P-256", "-nodes",
                 "-days", "2", "-subj", "/CN=pcmieru", "-keyout", str(key), "-out", str(public)])
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(public, key)
        return context, ssl.PEM_cert_to_DER_cert(public.read_text(encoding="ascii"))
    finally:
        shutil.rmtree(folder, ignore_errors=True)


def exactly(sock, count):
    data = bytearray()
    while len(data) < count:
        part = sock.recv(min(count - len(data), 65536))
        if not part:
            raise ConnectionError()
        data += part
    return bytes(data)


def receive(sock):
    length = int.from_bytes(exactly(sock, 4), "big")
    if length > LIMIT:
        raise ConnectionError()
    return exactly(sock, length)


def parse(body):
    """The object of a message, or None."""
    try:
        document = json.loads(body.decode("utf-8"))
    except (ValueError, RecursionError):
        return None
    return document if isinstance(document, dict) else None


def send(sock, document, data=None):
    payload = json.dumps(document, ensure_ascii=False, allow_nan=False).encode("utf-8")
    sock.sendall(len(payload).to_bytes(4, "big") + payload)
    if data:
        sock.sendall(data)


def hex_of(document, name, size):
    text = (document or {}).get(name)
    if not isinstance(text, str) or len(text) != size * 2:
        raise ConnectionError()
    return bytes.fromhex(text)


def shut(sock):
    try:
        sock.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass


class Server:
    """Listens from its creation until close(). Each one has its own code, port and key.

    handler(request, state) returns (fields of the answer, bytes to follow or None), or raises Refused."""

    def __init__(self, command, handler, address, prefix, device=None, run_dir="/run", changed=lambda: None,
                 handshake=HANDSHAKE, idle=IDLE):
        self.handler, self.changed, self.handshake, self.idle = handler, changed, handshake, idle
        self.network = ipaddress.ip_network(f"{address}/{prefix}", strict=False)
        self.code = f"{secrets.randbelow(10 ** 8):08d}"
        self.context, self.certificate = certificate(command, run_dir)
        self.lock = threading.Lock()
        self.locked = threading.Event()  # too many wrong codes
        self.closed, self.connected, self.failures, self.waiting = False, False, 0, 0
        self.connection = None  # the number of who is connected
        self.open = set()  # a second handle of each connection, to end it from another thread
        self.listener = self.bind(address, device)
        self.port = self.listener.getsockname()[1]
        self.thread = threading.Thread(target=self.accept, daemon=True)
        self.thread.start()

    def bind(self, address, device):
        for attempt in range(20):
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            try:
                if device:  # Not reachable through another card, whatever the routes say.
                    sock.setsockopt(socket.SOL_SOCKET, socket.SO_BINDTODEVICE, device.encode() + b"\0")
                sock.bind((address, 49152 + secrets.randbelow(65536 - 49152)))
                sock.listen(8)
                sock.settimeout(0.2)
                return sock
            except OSError:
                sock.close()
                if attempt == 19:
                    raise

    def accept(self):
        while not self.closed:
            try:
                sock, peer = self.listener.accept()
            except TimeoutError:
                continue
            except OSError:
                break
            with self.lock:
                if (self.closed or self.waiting >= WAITING
                        or ipaddress.ip_address(peer[0]) not in self.network):
                    sock.close()
                    continue
                self.waiting += 1
                handle = sock.dup()
                self.open.add(handle)
            threading.Thread(target=self.serve, args=(sock, handle), daemon=True).start()
        self.listener.close()

    def serve(self, sock, handle):
        timer = threading.Timer(self.handshake, shut, [handle])  # for all of the proof, however slowly it comes
        timer.daemon = True
        timer.start()
        waiting, mine = True, False
        try:
            sock.settimeout(self.handshake)
            with self.context.wrap_socket(sock, server_side=True) as tls:
                proof = self.prove(tls)
                if proof is None:
                    return
                timer.cancel()
                with self.lock:
                    self.waiting -= 1
                    waiting = False
                    mine = not self.connected
                    self.connected = True
                if mine:
                    self.connection = next(NUMBERS)
                if not mine:
                    send(tls, {"error": "inUse"})
                    return
                send(tls, {"proof": proof.hex()})
                self.changed()
                tls.settimeout(self.idle)
                self.answer(tls)
        except (OSError, ValueError):
            pass  # A broken or silent connection just ends.
        finally:
            timer.cancel()
            sock.close()
            with self.lock:
                if waiting:
                    self.waiting -= 1
                if mine:
                    self.connected, self.connection = False, None
                self.open.discard(handle)
                handle.close()
            self.changed()

    def prove(self, tls):
        """The proof of this side when the other one knows the code."""
        first = parse(receive(tls))
        if first is None or first.get("format") != FORMAT:
            send(tls, {"error": "version"})
            return None
        public = hex_of(first, "a", srp.SIZE)
        exchange = srp.Server(self.code, self.certificate)
        send(tls, {"format": FORMAT, "salt": exchange.salt.hex(), "b": exchange.public.hex()})
        claim = hex_of(parse(receive(tls)), "proof", 32)
        with self.lock:  # One at a time, so that there are never more than TRIES guesses.
            if self.failures >= TRIES:
                return None
            proof = exchange.check(public, claim)
            if proof is None:
                self.failures += 1
            last = self.failures >= TRIES
        if proof is None:
            try:
                send(tls, {"error": "code"})
            finally:
                if last:
                    self.locked.set()
                    self.changed()
        return proof

    def answer(self, tls):
        state = {"connection": self.connection}
        while not self.closed:
            request = parse(receive(tls))
            number = (request or {}).get("id")
            number = number if type(number) is int else None
            data = None
            try:
                if number is None or not isinstance(request.get("op"), str):
                    raise Refused("invalid")
                fields, data = self.handler(request, state)
                reply = {"id": number, "ok": True, **fields}
            except Refused as exc:
                reply = {"id": number, "ok": False, "error": str(exc)}
            except Exception:  # The text of an error could hold a name of this PC.
                reply, data = {"id": number, "ok": False, "error": "failed"}, None
            send(tls, reply, data)

    def close(self):
        with self.lock:
            self.closed = True
            for handle in self.open:
                shut(handle)
        self.thread.join(2)
        self.code = None
