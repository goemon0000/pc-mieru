# PCMieru USB lab

Two virtual machines with a network cable between them: a PC that is started
from the USB stick, and a main PC. They are used by hand before a change of the
USB edition is merged. CI only checks that these scripts can be read; it starts
no machine.

Nothing here touches a real drive. The stick and the internal drives are image
files in the work folder, and the stick image is copied first. Keep it that way:
do not pass a device to these scripts.

The host needs Linux on amd64 with KVM, qemu-system-x86, qemu-utils, ovmf, mtools,
e2fsprogs, genisoimage and Python 3. The main PC also needs the Debian 13 "genericcloud" amd64 qcow2 image from
https://cloud.debian.org/images/cloud/trixie/ (check it against the SHA512SUMS there).

```sh
export PCM_LAB=~/pcm-lab                                  # work folder, outside the repository
export PCM_LAB_BASE=$PCM_LAB/debian-13-genericcloud-amd64.qcow2
cd usb/lab
./build-vm.sh $PCM_LAB/out                                # or usb/build/build.sh on the host
```

The PC has a 64-bit UEFI with Secure Boot. `FIRMWARE=bios` in front of `start`, `erase` or
`wifi` gives it a legacy BIOS instead, and `FIRMWARE=uefi32` a 32-bit UEFI. The latter needs
`OVMF32=<folder>` with `OVMF32_CODE_4M.fd` and `OVMF32_VARS_4M.fd` from the package
`ovmf-ia32` of Debian 13. `-cpu host,-lm` at the end of `start` hides the 64-bit mode of the
processor.

## Checks, and the connection to a main PC

```sh
./lab.sh start a $PCM_LAB/out/pcmieru-usb.img
./lab.sh main a                                           # then wait about two minutes
./lab.sh net a
python3 labctl.py a "log:Screen ready" cable:off,wait:1,cable:on,wait:4
python3 labctl.py a nxdown:14,ret,wait:1,ret,wait:12,shot:number
```

The last picture, `$PCM_LAB/lab-a/number.png`, shows the address, the port and the
eight-digit number. If another line of the menu is selected, take pictures with
`shot:` and press other keys; the steps are listed at the top of `labctl.py`.

```sh
python3 labctl.py a "m!cd /m/o && python3 /m/app/tests/linkclient.py <address> <port> <number> hello start:all wait results"   # about ten minutes
./lab.sh stop a
./lab.sh check a                                          # only once the machine is off
```

The power button of the stick PC does nothing, on purpose. "Power off" on its screen
or `stop` turns it off. The folder `$PCM_LAB/lab-a` stays for a look afterwards.
Delete it yourself before the next `start a`, and `$PCM_LAB/slow-b.raw` as well before
the next `erase b`.

## Wi-Fi

`wifi` starts the PC with a simulated wireless card and three simulated networks around
it. They run inside the PC under test, on a layer that is added to the copy of the stick,
so there is no main PC. It needs squashfs-tools, and the packages `hostapd` and `udhcpd`
of Debian 13 in a folder (check them against the SHA256 in the package list of Debian).

```sh
WIFI_DEBS=<folder> ./lab.sh wifi w $PCM_LAB/out/pcmieru-usb.img
python3 labctl.py w "log:wireless networks are up" nxdown:14,wait:1,ret,wait:2,mouse:71:95.7,wait:12,shot:list
python3 labctl.py w ret,wait:1,p,a,s,s,spc,shift-3,1,shift-2,w,o,r,d,ret,wait:15,shot:number   # Japanese layout
python3 labctl.py w "m!mkdir -p /m/o; cd /m/o; ip netns exec ap python3 /m/app/tests/linkclient.py <address> <port> <number> hello start:all wait results"
```

`m!` runs in the PC under test here. The names and passwords of the networks are at the top
of `wifi-inside.sh`. They also offer a default route and a name server: `m!ip route` must
show neither, and `/run/pcmieru-wifi.conf` must be gone once the number is shown.
This does not test a real card or its firmware.

## Erasing

```sh
./lab.sh erase b $PCM_LAB/out/pcmieru-usb.img             # third drive: full of marks, 20 MB/s
python3 labctl.py b mouse:40:39.6,wait:2,ret,3,wait:1,shot:confirm   # the slow drive; on mains power; its size
python3 labctl.py b mouse:84.9:95.7,wait:3,shot:started   # "erase"; about eight minutes
./lab.sh zero $PCM_LAB/slow-b.raw                         # after the erasure
```

`check` then reports the two other drives as unchanged, unless they were chosen.
Pull the stick (`unplug`), the cable (`cable:off`) or the power (`./lab.sh stop b`) in the
middle to see what the record says.

## The window of PCMieru against the lab

`LinkLabTests` (tests/PcMieru.Gui.Tests) plays the real window with the real connection.
It is skipped unless these are set. Give the main PC a port on this host, start the
relay in it, and open a tunnel from the Windows PC:

```sh
FWD=17000 ./lab.sh main a                                 # instead of "main" above
python3 labctl.py a "m!setsid nohup python3 /m/relay.py 0.0.0.0 7000 <address> <port> > /m/o/relay.log 2>&1 < /dev/null &"
```

```sh
ssh -N -L 127.0.0.1:17000:127.0.0.1:17000 <lab host> &
PCMIERU_LINK_LAB="127.0.0.1 17000 <number>" PCMIERU_LINK_LAB_OUT=<new folder> \
    dotnet test tests/PcMieru.Gui.Tests -c Release --filter FullyQualifiedName~LinkLabTests
```

Give a new folder every time: the test takes a record that is already there for its own.
`steps.log` in that folder says what the test waits for. At WAITING FOR ANOTHER SCREEN
press "back" on the stick PC, because the page with the number is never copied. At
WAITING FOR A PERMIT give the permit there. The window sees the PC through a tunnel, so this does
not test the rule that only an address of the same network is accepted; the
tests of PcMieru.Link do.

`pcap.py <lab>/net.pcap` lists what went over the cable, one line for every frame.
