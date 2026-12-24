"""labctl.py <name> <step>...   Plays a lab PC (see lab.sh). Steps, several with commas between them in one argument:

  ret, 3, ctrl-alt-delete ...  press a key (QEMU key names; "-" holds them together)
  nx<key>:<times>              press it several times
  mouse:<x %>:<y %>            click there
  wait:<seconds>               wait
  shot:<name>                  screen picture <lab>/<name>.png
  log:<text>                   wait until the text is in the serial log
  cable:off, cable:on          pull and plug the network cable
  unplug                       pull the USB stick
  m!<command>                  run a shell command on the main PC (an argument of its own)

PCM_LAB is the work folder.
"""
import json
import os
import re
import socket
import sys
import time

LOG_LIMIT = 240
CONNECT_LIMIT = 10


def on_main(lab, line):
    mark = str(time.time_ns())  # an answer that an earlier call did not wait for may still come first
    end = f"\n==END {mark}==\n".encode()
    with socket.socket(socket.AF_UNIX) as port:
        port.connect(lab + "/main/ctl")
        port.settimeout(960)
        port.sendall(f"{mark} {line}\n".encode())
        got = b""
        while end not in got:
            part = port.recv(65536)
            if not part:
                sys.exit("the main PC has stopped")
            got += part
    print(re.split(rb"\n==END \d+==\n|READY\n", got[:got.index(end)])[-1].decode(errors="replace").strip())


class Machine:
    def __init__(self, lab):
        self.lab = lab
        self.stream = self.connect(lab + "/qmp").makefile("rw")
        self.stream.readline()
        self.send("qmp_capabilities")

    @staticmethod
    def connect(path):
        end = time.time() + CONNECT_LIMIT
        while True:
            port = socket.socket(socket.AF_UNIX)
            try:
                port.connect(path)
                return port
            except (FileNotFoundError, ConnectionRefusedError):  # a machine started a moment ago has no socket yet
                port.close()
                if time.time() > end:
                    sys.exit(f"no machine answers at {path}")
                time.sleep(.2)

    def send(self, command, /, **arguments):
        self.stream.write(json.dumps({"execute": command, "arguments": arguments}) + "\n")
        self.stream.flush()
        while True:
            line = self.stream.readline()
            if not line:
                sys.exit("the machine has stopped")
            reply = json.loads(line)
            if "error" in reply:
                sys.exit(f"{command}: {reply['error']}")
            if "return" in reply:
                return

    def key(self, keys, pause):
        self.send("send-key", keys=[{"type": "qcode", "data": key} for key in keys.split("-")])
        time.sleep(pause)

    def click(self, place):
        x, y = (int(float(part) * 32767 / 100) for part in place.split(":"))
        self.send("input-send-event", events=[
            {"type": "abs", "data": {"axis": axis, "value": value}} for axis, value in (("x", x), ("y", y))])
        time.sleep(.2)
        for down in (True, False):
            self.send("input-send-event", events=[{"type": "btn", "data": {"down": down, "button": "left"}}])
            time.sleep(.15)

    def wait_for_log(self, text):
        end = time.time() + LOG_LIMIT
        while True:
            with open(self.lab + "/console.log", errors="replace") as log:
                if text in log.read():
                    return
            if time.time() > end:
                sys.exit(f"not in the log after {LOG_LIMIT} s: {text}")
            time.sleep(.3)

    def step(self, step):
        name, _, value = step.partition(":")
        if name == "wait":
            time.sleep(float(value))
        elif name == "shot":
            time.sleep(.6)
            self.send("screendump", filename=f"{self.lab}/{value}.png", format="png")
        elif name == "log":
            self.wait_for_log(value)
        elif name == "cable":
            self.send("set_link", name="nic", up=value == "on")
        elif name == "unplug":
            self.send("device_del", id="stick")
            time.sleep(2)
        elif name == "mouse":
            self.click(value)
        elif name.startswith("nx"):
            for _ in range(int(value)):
                self.key(name[2:], .2)
        else:
            self.key(name, .35)


def main():
    if len(sys.argv) < 3 or not os.environ.get("PCM_LAB"):
        sys.exit(__doc__)
    lab = os.path.join(os.path.realpath(os.environ["PCM_LAB"]), "lab-" + sys.argv[1])
    machine = None
    for argument in sys.argv[2:]:
        if argument.startswith("m!"):
            on_main(lab, argument[2:])
            continue
        machine = machine or Machine(lab)
        for step in argument.split(","):
            machine.step(step)


if __name__ == "__main__":
    main()
