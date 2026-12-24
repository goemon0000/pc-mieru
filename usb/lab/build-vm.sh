#!/bin/bash
# build-vm.sh <new out folder> [cpus] [mem MiB] - runs usb/build/build.sh as root in a throwaway Debian 13 virtual machine.
# For a build host whose own packages do not fit. The host is not changed: the repository files go in, and the image comes back,
# as raw tar drives. PCM_LAB: work folder. PCM_LAB_BASE: Debian 13 "genericcloud" amd64 qcow2 image. The build machine needs the internet.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../.." && pwd)
out=${1:?out folder}; cpus=${2:-8}; mem=${3:-12288}
work=$(realpath "${PCM_LAB:?set PCM_LAB to a work folder outside the repository}")
base=$(realpath "${PCM_LAB_BASE:?set PCM_LAB_BASE to the Debian 13 genericcloud amd64 qcow2 image}")
mkdir "$out"; out=$(realpath "$out"); vm=$(mktemp -d "$work/vm.XXXXXX")
trap 'rm -rf -- "$vm"' EXIT
qemu-img create -q -f qcow2 -b "$base" -F qcow2 "$vm/root.qcow2" 40G
cat > "$vm/run.sh" <<'RUN'
set -ex
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q --no-install-recommends mmdebstrap squashfs-tools dosfstools mtools sbsigntool binutils zip python3
bash usb/build/build.sh root /job/out
sha256sum /job/out/pcmieru-usb.*
RUN
tar --exclude=__pycache__ -cf "$vm/in.tar" -C "$vm" run.sh -C "$repo" usb LICENSE tests/Shared/condition
truncate -s %512 "$vm/in.tar"; truncate -s 12G "$vm/out.raw"
echo 'instance-id: job' > "$vm/meta-data"
cat > "$vm/user-data" <<'CLOUD'
#cloud-config
bootcmd:
  - [systemctl, mask, --now, --no-block, "serial-getty@ttyS0.service"]
runcmd:
  - [bash, -c, "mkdir -p /job/out; tar -xf /dev/disk/by-id/virtio-jobin -C /job; cd /job; bash run.sh > out/log 2>&1; echo $? > out/rc; tar -cf /dev/disk/by-id/virtio-jobout -C /job/out .; sync; poweroff"]
CLOUD
genisoimage -quiet -output "$vm/seed.iso" -volid cidata -joliet -rock "$vm/user-data" "$vm/meta-data"
nice -n 10 timeout "${LIMIT:-3000}" qemu-system-x86_64 -enable-kvm -cpu host -smp "$cpus" -m "$mem" -display none -no-reboot \
  -serial "file:$out/console.log" -monitor none \
  -drive "file=$vm/root.qcow2,if=none,id=r" -device virtio-blk-pci,drive=r,bootindex=0 -cdrom "$vm/seed.iso" \
  -drive "file=$vm/in.tar,format=raw,readonly=on,if=none,id=i" -device virtio-blk-pci,drive=i,serial=jobin \
  -drive "file=$vm/out.raw,format=raw,if=none,id=o" -device virtio-blk-pci,drive=o,serial=jobout \
  -nic user,model=virtio-net-pci
tar -xf "$vm/out.raw" -C "$out"
code=$(cat "$out/rc"); echo "build: $code (log: $out/log)"; exit "$code"
