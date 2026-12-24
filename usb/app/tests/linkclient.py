"""The mothership side of pcmieru-link/1, for the tests and for trying a virtual machine by hand.

    python linkclient.py <address> <port> <code> <op...>

Operations: hello, status, start:all, start:<KEY>, wait, cancel, results, picture, and erase:<id>, the id of the
permission that the status of the erasing start shows.
Answers are printed; results and pictures are saved in the current folder."""
import hashlib
import hmac
import json
from pathlib import Path
import re
import socket
import ssl
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from link import srp  # noqa: E402

NAME = re.compile(r"pcm-[a-z]+-[0-9]{8}-[0-9]{6}\.(json|txt|png)")


class Refused(Exception):
    pass


class Client:
    def __init__(self, address, port, code, timeout=30, certificate=None, source=None):
        """certificate replaces the one of the connection in the proof, as a PC in the middle would see it."""
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        context.check_hostname, context.verify_mode = False, ssl.CERT_NONE  # The code proves who it is.
        plain = socket.create_connection((address, port), timeout, source_address=(source, 0) if source else None)
        self.sock = context.wrap_socket(plain)
        self.number = 0
        try:
            exchange = srp.Client(code, certificate or self.sock.getpeercert(binary_form=True))
            self.send({"format": "pcmieru-link/1", "a": exchange.public.hex()})
            answer = self.expect("salt", "b")
            proof, wanted = exchange.answer(bytes.fromhex(answer["salt"]), bytes.fromhex(answer["b"]))
            self.send({"proof": proof.hex()})
            if not hmac.compare_digest(bytes.fromhex(self.expect("proof")["proof"]), wanted):
                raise Refused("proof")
        except BaseException:
            self.close()
            raise

    def close(self):
        self.sock.close()

    def send_bytes(self, payload):
        self.sock.sendall(len(payload).to_bytes(4, "big") + payload)

    def send(self, document):
        self.send_bytes(json.dumps(document).encode("utf-8"))

    def exactly(self, count):
        data = bytearray()
        while len(data) < count:
            part = self.sock.recv(min(count - len(data), 65536))
            if not part:
                raise ConnectionError()
            data += part
        return bytes(data)

    def receive(self):
        length = int.from_bytes(self.exactly(4), "big")
        if length > 256 * 1024:
            raise ConnectionError()
        return json.loads(self.exactly(length))

    def expect(self, *names):
        answer = self.receive()
        if "error" in answer:
            raise Refused(answer["error"])
        return {name: answer[name] for name in names}

    def call(self, op, **fields):
        """(answer, bytes after it or None)"""
        self.number += 1
        self.send({"id": self.number, "op": op, **fields})
        answer = self.receive()
        data = None
        if answer.get("ok") and "bytes" in answer:
            if not 0 <= answer["bytes"] <= 8 * 1024 * 1024:
                raise ConnectionError()
            data = self.exactly(answer["bytes"])
            if hashlib.sha256(data).hexdigest() != answer["sha256"]:
                raise ConnectionError()
        return answer, data


def keep(folder, name, data):
    if not NAME.fullmatch(name):
        raise ValueError("a name that the mothership does not take")
    (Path(folder) / name).write_bytes(data)


def run(client, op, folder="."):
    if op.startswith("erase:"):
        return client.call("erase", permit=op[6:])[0]
    if op.startswith("start:"):
        return client.call("start", what=op[6:])[0]
    if op == "hello":
        return client.call("hello", language="ja")[0]
    if op == "wait":
        while True:
            status = client.call("status")[0]
            if not status.get("job"):
                return status
            time.sleep(2)
    answer, data = client.call(op)
    if op == "picture" and data:
        keep(folder, answer["name"], data)
    if op == "results" and answer.get("ok"):
        for found in answer["files"]:
            keep(folder, found["name"], client.call("file", name=found["name"])[1])
    return answer


def main(arguments):
    address, port, code, *ops = arguments
    client = Client(address, int(port), code)
    try:
        for op in ops:
            print(json.dumps(run(client, op), ensure_ascii=False))
    finally:
        client.close()


if __name__ == "__main__":
    main(sys.argv[1:])
