#!/bin/bash
# lab.sh start <name> <stick.img> [mem MiB] [more qemu arguments] - the PC under test, booted from a copy of the stick image
#                                              FIRMWARE=uefi32 or bios instead of 64-bit UEFI with Secure Boot (see README.md)
# lab.sh erase <name> <stick.img> [mem MiB]  - the same with a third, slow drive full of marks, up to the first page of the erase entry
# lab.sh main  <name>                        - the main PC; FWD=<port> also makes its port 7000 reachable on this host
# lab.sh net   <name>                        - gives the main PC its address and a DHCP server (it needs about two minutes to start first)
# lab.sh wifi  <name> <stick.img> [mem MiB]  - "start" with wireless networks around the PC (wifi-inside.sh); "m!" of labctl.py then
#                                              runs in the PC itself. WIFI_DEBS: folder with the hostapd and udhcpd packages of Debian 13
# lab.sh check <name>                        - internal drives unchanged? identifiers in the results? copies the results to <lab>/results
# lab.sh zero  <file>...                     - is each erased drive image all zero?
# lab.sh stop  <name>                        - ends both machines at once, as a power cut does
# Work folder: PCM_LAB. Debian 13 "genericcloud" amd64 qcow2 image: PCM_LAB_BASE (only for main). Only image files are ever used as drives.
set -euo pipefail
PATH=$PATH:/usr/sbin:/sbin  # mkfs.ext4 is there, and Debian leaves it out for ordinary users
self=$(cd "$(dirname "$0")" && pwd)
do=${1:?start, erase, wifi, main, net, check, zero or stop}
work=${PCM_LAB:?set PCM_LAB to a work folder outside the repository}
work=$(realpath "$work")
if [ "$do" = zero ]; then
  shift; bad=0
  [ $# -gt 0 ] || { echo "FAIL no file given" >&2; exit 2; }
  for file in "$@"; do
    first=$(cmp -n "$(stat -L -c %s "$file")" "$file" /dev/zero 2>&1 || true)
    if [ -s "$file" ] && [ -z "$first" ]; then echo "PASS all zero: $file"; else echo "FAIL ${first:-empty file}: $file"; bad=1; fi
  done
  exit "$bad"
fi
name=${2:?name}
[[ $name =~ ^[a-z0-9-]+$ ]] || { echo "name: a-z 0-9 -" >&2; exit 2; }
lab=$work/lab-$name; main=$lab/main; mark=SECRETSN
case $do in
start)
  image=$(realpath "${3:?stick image}"); [ -f "$image" ] || { echo "the stick must be an image file" >&2; exit 2; }
  mem=${4:-3072}; shift 3; [ $# -eq 0 ] || shift
  mkdir "$lab"; cp --reflink=auto "$image" "$lab/stick.img"; machine=q35; firmware=()
  case ${FIRMWARE:-uefi} in
  uefi) code=/usr/share/OVMF/OVMF_CODE_4M.ms.fd vars=/usr/share/OVMF/OVMF_VARS_4M.ms.fd  # Secure Boot is on
    machine=q35,smm=on; firmware=(-global "driver=cfi.pflash01,property=secure,value=on") ;;
  uefi32) code=${OVMF32:?set OVMF32}/OVMF32_CODE_4M.fd vars=$OVMF32/OVMF32_VARS_4M.fd ;;
  bios) code='' ;;
  *) echo "FIRMWARE: uefi, uefi32 or bios" >&2; exit 2 ;;
  esac
  if [ -n "$code" ]; then
    cp "$vars" "$lab/vars.fd"
    firmware+=(-drive "if=pflash,format=raw,unit=0,readonly=on,file=$code" -drive "if=pflash,format=raw,unit=1,file=$lab/vars.fd")
  fi
  for drive in nvme sata; do truncate -s 2G "$lab/$drive.raw"; mkfs.ext4 -q -F -L SECRETEXT "$lab/$drive.raw" 1300M; done
  sha256sum "$lab/nvme.raw" "$lab/sata.raw" | cut -c1-64 > "$lab/before"
  # The only network is a unix socket to the main PC: a cable between the two, nothing else.
  nohup timeout "${LIMIT:-3600}" qemu-system-x86_64 -name "lab-$name" -machine "$machine,accel=kvm" -cpu host -smp "${CPUS:-2}" -m "$mem" \
    -display none -no-reboot "${firmware[@]}" \
    -smbios "type=1,manufacturer=TestCo,product=TestBook 14,serial=${mark}SYS,uuid=11111111-2222-3333-4444-555555555555" \
    -smbios "type=3,serial=${mark}CHS,asset=1" \
    -device qemu-xhci,id=x -drive "if=none,id=u,format=raw,file=$lab/stick.img" \
    -device "usb-storage,id=stick,bus=x.0,drive=u,bootindex=0,serial=${mark}USB" -device usb-tablet,bus=x.0 \
    -drive "if=none,id=n,format=raw,file=$lab/nvme.raw" -device "nvme,id=nv,drive=n,serial=${mark}NVM" \
    -drive "if=none,id=s,format=raw,file=$lab/sata.raw" -device "ide-hd,bus=ide.0,drive=s,serial=${mark}SAT" \
    -netdev "stream,id=net,server=on,addr.type=unix,addr.path=$lab/net" -device e1000e,id=nic,netdev=net,mac=52:54:00:aa:bb:01 \
    -object "filter-dump,id=dump,netdev=net,file=$lab/net.pcap" \
    -serial "file:$lab/console.log" -qmp "unix:$lab/qmp,server=on,wait=off" "$@" > "$lab/qemu.log" 2>&1 < /dev/null &
  echo $! > "$lab/pid" ;;
erase)
  image=${3:?stick image}; slow=$work/slow-$name.raw
  [ ! -e "$slow" ] || { echo "$slow exists" >&2; exit 2; }
  python3 "$self/mkslow.py" "$slow" "${SLOW_MIB:-3072}"
  CPUS=${CPUS:-4} LIMIT=${LIMIT:-5400} bash "$self/lab.sh" start "$name" "$image" "${4:-1024}" \
    -drive "if=none,id=t,format=raw,file=$slow,throttling.bps-write=20971520" -device "ide-hd,bus=ide.1,drive=t,serial=${mark}SLOW"
  # The erase entry is the last one in the start menu. When the menu appears is not known, so keep pressing down.
  keys=(); for _ in $(seq 24); do keys+=("nxdown:1" "wait:.4"); done
  timeout 300 python3 "$self/labctl.py" "$name" "${keys[@]}" shot:menu ret "log:Screen ready" wait:8 shot:erase ;;
wifi)
  image=${3:?stick image}; layer=$work/wifi-$name; debs=${WIFI_DEBS:?set WIFI_DEBS}
  mkdir "$layer" "$layer/root"  # Every squashfs in /live is part of the system: the stick itself stays as it was built.
  for deb in "$debs"/{hostapd,udhcpd}_*.deb; do dpkg-deb -x "$deb" "$layer/root"; done
  rm -rf -- "$layer/root/etc" "$layer/root/usr/lib/systemd" "$layer/root/lib"
  mkdir -p "$layer/root/m" "$layer/root/etc/systemd/system/multi-user.target.wants"
  cp "$self/wifi-inside.sh" "$layer/root/m/"; cp "$self/labagent.py" "$layer/root/m/agent.py"; cp -r "$self/../app" "$layer/root/m/"
  printf '%s\n' '[Service]' 'ExecStart=/bin/bash /m/wifi-inside.sh' StandardOutput=file:/m/log StandardError=file:/m/log \
    > "$layer/root/etc/systemd/system/lab-wifi.service"
  ln -s ../lab-wifi.service "$layer/root/etc/systemd/system/multi-user.target.wants/"
  mksquashfs "$layer/root" "$layer/lab.squashfs" -all-root -quiet -no-progress
  cp --reflink=auto "$image" "$layer/stick.img"; mcopy -i "$layer/stick.img@@1M" "$layer/lab.squashfs" ::/live/
  bash "$self/lab.sh" start "$name" "$layer/stick.img" "${4:-3072}" -device virtio-serial \
    -chardev "socket,id=c,path=$layer/ctl,server=on,wait=off" -device virtserialport,chardev=c,name=ctl
  mkdir "$main"; ln -s "$layer/ctl" "$main/ctl" ;;
main)
  base=$(realpath "${PCM_LAB_BASE:?set PCM_LAB_BASE to the Debian 13 genericcloud amd64 qcow2 image}")
  mkdir "$main"; qemu-img create -q -f qcow2 -b "$base" -F qcow2 "$main/root.qcow2" 10G
  echo 'instance-id: main' > "$main/meta-data"; printf 'network: {config: disabled}\n' > "$main/network-config"
  { echo '#cloud-config'; echo 'write_files:'
    echo "  - {path: /m/relay.py, encoding: b64, content: $(base64 -w0 "$self/labrelay.py")}"
    echo "  - {path: /m/agent.py, encoding: b64, content: $(base64 -w0 "$self/labagent.py")}"
    echo 'runcmd:'; echo '  - [bash, -c, "tar -xf /dev/disk/by-id/virtio-app -C /m; exec python3 /m/agent.py"]'; } > "$main/user-data"
  genisoimage -quiet -output "$main/seed.iso" -volid cidata -joliet -rock "$main/user-data" "$main/meta-data" "$main/network-config"
  tar -C "$self/.." --exclude=__pycache__ -cf "$main/app.tar" app collector dev; truncate -s %512 "$main/app.tar"
  forward=()
  [ -z "${FWD:-}" ] || forward=(-netdev "user,id=h,restrict=on,hostfwd=tcp:127.0.0.1:$FWD-10.0.2.15:7000"
    -device virtio-net-pci,netdev=h,mac=52:54:00:aa:bb:03)
  nohup timeout "${LIMIT:-3600}" qemu-system-x86_64 -name "lab-$name-main" -enable-kvm -cpu host -smp 2 -m 1024 -display none -no-reboot \
    -drive "file=$main/root.qcow2,if=none,id=r" -device virtio-blk-pci,drive=r,bootindex=0 -cdrom "$main/seed.iso" \
    -drive "file=$main/app.tar,format=raw,readonly=on,if=none,id=a" -device virtio-blk-pci,drive=a,serial=app \
    -netdev "stream,id=net,server=off,addr.type=unix,addr.path=$lab/net" -device virtio-net-pci,netdev=net,mac=52:54:00:aa:bb:02 \
    "${forward[@]}" -device virtio-serial -chardev "socket,id=c,path=$main/ctl,server=on,wait=off" -device virtserialport,chardev=c,name=ctl \
    -serial "file:$main/console.log" -monitor none > "$main/qemu.log" 2>&1 < /dev/null &
  echo $! > "$main/pid" ;;
net)
  cable=$(printf '%s\n' '[Match]' MACAddress=52:54:00:aa:bb:02 '[Network]' Address=192.168.77.1/24 DHCPServer=yes \
    '[DHCPServer]' EmitRouter=yes EmitDNS=yes DNS=192.168.77.1 | base64 -w0)
  relay=$(printf '%s\n' '[Match]' MACAddress=52:54:00:aa:bb:03 '[Network]' Address=10.0.2.15/24 | base64 -w0)
  timeout 100 python3 "$self/labctl.py" "$name" "m!mkdir -p /m/o; cd /etc/systemd/network; echo $relay | base64 -d > 04-relay.network; \
echo $cable | base64 -d > 05-cable.network; systemctl restart systemd-networkd; sleep 4; ip -br a" ;;
check)
  bad=0
  if sha256sum "$lab/nvme.raw" "$lab/sata.raw" | cut -c1-64 | cmp -s - "$lab/before"; then echo "PASS internal drives unchanged"
  else echo "FAIL internal drives CHANGED"; bad=1; fi
  rm -rf -- "$lab/results"; mcopy -n -s -i "$lab/stick.img@@1M" ::/PCMieru/results "$lab/"; ls "$lab/results"
  # README.txt is on every stick from the start.
  [ -n "$(find "$lab/results" -type f -size +0 ! -name README.txt -print -quit)" ] || { echo "FAIL no results on the stick"; exit 1; }
  if grep -rqiE "SECRET|11111111-2222" "$lab/results"; then echo "FAIL identifiers in the results"; bad=1; else echo "PASS no identifiers in the results"; fi
  exit "$bad" ;;
stop)
  bad=0
  for machine in "$main/pid:lab-$name-main" "$lab/pid:lab-$name"; do
    file=${machine%:*}; [ -f "$file" ] || continue
    pid=$(cat "$file")
    # Only our own machine: once it has ended, its number may belong to another program.
    ours() { grep -qzxF -- "${machine##*:}" "/proc/$pid/cmdline" 2>/dev/null; }
    ! ours || kill -TERM "$pid" || true
    for _ in $(seq 50); do ours || break; sleep .2; done
    ! ours || { echo "still running: ${machine##*:} ($pid)" >&2; bad=1; }
  done
  exit "$bad" ;;
*) echo "unknown: $do" >&2; exit 2 ;;
esac
