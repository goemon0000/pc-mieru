"""On the main PC of the lab: runs each line that comes in on the virtio port as a shell command and sends back what it printed."""
import subprocess
import time

with open("/dev/virtio-ports/ctl", "r+b", buffering=0) as port:
    port.write(b"READY\n")
    data = b""
    while True:
        part = port.read(4096)
        if not part:
            time.sleep(.2)
            continue
        data += part
        while b"\n" in data:
            line, data = data.split(b"\n", 1)
            mark, _, line = line.partition(b" ")
            try:
                done = subprocess.run(["bash", "-c", line.decode()], capture_output=True, timeout=900, cwd="/m")
                out = done.stdout + done.stderr + b"\nrc=%d" % done.returncode
            except subprocess.TimeoutExpired:
                out = b"TIMEOUT"
            port.write(out + b"\n==END " + mark + b"==\n")
