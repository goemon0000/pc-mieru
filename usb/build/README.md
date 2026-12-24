# PCMieru USB build (B1)

Run on the department's Ubuntu 24.04 amd64 build machine. The build needs
Debian archive keys, mmdebstrap, squashfs-tools (with `-tar`), dosfstools,
mtools, sbsigntool, binutils, Python 3 and zip. QEMU testing also needs
qemu-system-x86, ovmf and a Microsoft-enrolled OVMF variables template.
For unshare mode configure the normal subordinate UID/GID mappings and user
namespaces. Run from the repository root.

```sh
# Prerequisites on the department machine only
sudo apt-get install mmdebstrap debian-archive-keyring squashfs-tools \
    dosfstools mtools sbsigntool binutils python3 zip uidmap \
    qemu-system-x86 ovmf
sudo bash usb/build/build.sh root "$PWD/usb/build/out"
# Alternatively, with working user namespaces:
bash usb/build/build.sh unshare "$PWD/usb/build/out"
```

Outputs are `pcmieru-usb.zip` and `pcmieru-usb.img` (FAT32 superfloppy).
The ZIP can be extracted directly to a FAT32 stick. The rootfs is a
mmdebstrap tar streamed to mksquashfs, retaining original file ownership
even in unshare mode. The Debian archive is fixed at
[20261222T000000Z](https://snapshot.debian.org/archive/debian/20261222T000000Z/)
(trixie main, amd64). Its Release file dates from 2026-11-21.

The build gates are the two distinct Microsoft image signature issuers,
the signed Debian GRUB prefix, Debian GRUB/kernel signature listings,
copyright for every installed package, and squashfs strictly below 4 GiB.
It reports if the ZIP exceeds the 600 MB goal. The ZIP includes full
copyright texts, `packages.tsv`, `sources.tsv` (including Built-Using and
Static-Built-Using references), snapshot and signature evidence in
`PCMieru/licenses`. Source-package archives matching this inventory must
be made available alongside the release before publishing, as required by
§6.2. `bash usb/build/sources.sh <pcmieru-usb.zip> <output.tar>` (Debian 13, as root)
collects them: it reads the inventory inside the ZIP, downloads exactly
those source packages from the same snapshot, and fails unless the names
and versions match one to one. Publish the tar in the same GitHub Release
as the ZIP it was made from.

## Connection to the main PC

The protocol and its rules are in docs/SPEC-USB-TOOLS.md, section 6; the code
is in `usb/app/link/`. The network stays off until "Start connection": the
image keeps the networkd socket and wait-online service masked, does not
enable the service, and `pcmieru-link.network` takes only an address and a
subnet on wired cards. The key and certificate are made by the `openssl`
command in a folder in `/run` that is removed once they are loaded. No NIC
firmware from non-free-firmware is in the image, so some network cards may
not work.

`usb/app/tests/linkclient.py` plays the main PC, for example against a
virtual machine whose network card is reachable from the host:

```sh
python3 usb/app/tests/linkclient.py <address> <port> <code> hello start:all wait results picture
```

It saves the result files and the picture into the current folder. The tests
of the connection itself need the `openssl` command and run on Linux only.

## Boot chain inspection

The following Debian packages were downloaded and extracted into local
`tmp/` for inspection. Their SHA256 hashes match their pinned Packages.xz
entries. APT will authenticate snapshot metadata on the build machine.

| Component | Package version | Inspection |
|---|---|---|
| shim | shim-signed 1.51~1+deb13u1+16.1-2~deb13u1 | `sbverify --list` on usr/lib/shim/shimx64.efi.signed reports signature 1, Microsoft Corporation UEFI CA 2011 / Windows UEFI Driver Publisher; signature 2, Microsoft UEFI CA 2023 / Microsoft UEFI CA 2023 signer. `strings -el` contains the sibling loader `grubx64.efi`. |
| GRUB | grub-efi-amd64-signed 1+2.12+9+deb13u4 | `sbverify --list` reports Debian Secure Boot CA / Debian Secure Boot Signer 2022 - grub2. `strings -a -t x` shows `/EFI/debian` at file offset 0x28c688. `objdump -h` locates the mods section; the PE module parser in verify.py reads its type-3 prefix object and returns /EFI/debian. |
| kernel | linux-image-6.12.117+deb13-amd64 6.12.117-1 | `sbverify --list` on boot/vmlinuz-6.12.117+deb13-amd64 reports Debian Secure Boot CA / Debian Secure Boot Signer 2022 - linux. |
| live-boot | live-boot and live-boot-initramfs-tools 1:20250815~deb13u1 | Inspected /usr/lib/live/boot/0001-init-vars.sh, 9990-main.sh, 9990-misc-helpers.sh, 3020-swap and initramfs hooks. The medium mount is /run/live/medium; stock find_livefs falls back to scanning all disks. The hook copies all live-boot components into the initramfs and /usr/bin/live-boot sources them in filename order. |

The build copies the signed binaries byte-for-byte to
`EFI/BOOT/BOOTX64.EFI`, `EFI/BOOT/grubx64.efi`, and `live/vmlinuz`.
It supplies `EFI/debian/grub.cfg` for the embedded prefix and a copy in
`EFI/BOOT` for firmware-relative lookup. The initrd and squashfs are
generated locally. Listing signatures establishes their presence and
issuer names. Actual firmware trust, shim validation, and GRUB/kernel
loading require the boot test.

GRUB probes the UUID of its current boot filesystem and passes it to
live-boot. The late live-boot override accepts only a unique matching USB
FAT filesystem; it will fail rather than scan or mount internal disks.
There is no label or capacity heuristic. The Python saver uses the
live-boot mount's actual major:minor from /proc/self/mountinfo, checks
USB ancestry and FAT, remounts that mount only, writes/fsyncs/renames,
fsyncs the directory, re-reads and remounts read-only in a finally block.
Existing timestamp files cause a save failure. Module blacklists, empty
fstab, disabled resume/GPT/swap/persistence, service masks and a block
read-only udev rule provide additional protections.

The first prototype uses English tty1 because the Linux virtual console
cannot render Japanese and a KMS terminal would add graphics/font packages
and another runtime dependency. The distribution instructions are bilingual.
Progress and summary are also written to ttyS0 when present.

## QEMU / OVMF Secure Boot test

Run on the department machine after building. Ubuntu 24.04 OVMF package
paths below assume the 4 MiB firmware with Microsoft keys pre-enrolled.
Use a private writable copy of the enrolled variables. Do not reuse
physical drive paths. Add the test-only kernel argument to the copy of
the GRUB config in the image, so the VM powers off by itself.

```sh
mkdir -p usb/build/vm
cd usb/build/vm
cp ../out/pcmieru-usb.img usb.img
cp /usr/share/OVMF/OVMF_VARS_4M.ms.fd vars.fd
sed 's/ loglevel=3$/ loglevel=3 pcmieru.autopoweroff/' ../grub.cfg > grub.cfg
mcopy -o -i usb.img grub.cfg ::/EFI/debian/grub.cfg
mcopy -o -i usb.img grub.cfg ::/EFI/BOOT/grub.cfg
truncate -s 2G nvme.raw
truncate -s 2G sata.raw
sha256sum nvme.raw sata.raw > disks.before
qemu-system-x86_64 -enable-kvm -machine q35,smm=on -cpu host -m 4096 \
    -global driver=cfi.pflash01,property=secure,value=on \
    -drive if=pflash,format=raw,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.secboot.fd \
    -drive if=pflash,format=raw,file=vars.fd \
    -device qemu-xhci,id=xhci \
    -drive if=none,id=stick,format=raw,file=usb.img \
    -device usb-storage,bus=xhci.0,drive=stick,bootindex=1 \
    -drive if=none,id=nvmedisk,format=raw,file=nvme.raw \
    -device nvme,drive=nvmedisk,serial=PCM-UNIQUE-NVME-983214 \
    -drive if=none,id=satadisk,format=raw,file=sata.raw \
    -device ide-hd,bus=ide.0,drive=satadisk,serial=PCM-UNIQUE-SATA-882134 \
    -nic none -serial file:serial.log -no-reboot
sha256sum -c disks.before
mdir -i usb.img ::/PCMieru/results
mcopy -i usb.img '::/PCMieru/results/*.json' .
python3 -m json.tool pcm-condition-*.json > result.pretty
grep -F 'Saved' serial.log
# Expect no matching lines, in either JSON or serial output:
grep -E 'PCM-UNIQUE-(NVME|SATA)' pcm-condition-*.json serial.log
```

Inspect secureBoot (ok/true), both internal drive rows, absent USB,
`clockTrusted: false`, measurement values/statuses, Saved and successful
poweroff. For B2 also
prepare partitioned internal disk images with filesystem/swap/RAID
signatures, repeat hash comparison, inject NVMe critical warning with the
available QEMU test mechanism, and import the result in the Windows reader.
The synthetic unit tests already cover the flag and percent-used >100.

## Verified and remaining

```sh
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s usb/collector -v
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s usb/build -v
bash -n usb/build/build.sh
sh -n usb/build/live-medium.sh
shellcheck usb/build/build.sh usb/build/live-medium.sh
```

The initial B1 pass had 17 pure tests, including a deliberate leak mutation detected
by the privacy assertion, and both fixtures were checked without edits.
The USB fixture uses producer.version 0.1.0; the spec uses 0.10.0 and the
writer follows the spec. Mixed battery energy totals are summed only when
all values are available. With multiple batteries cycle count is unsupported
because there is no single cycle counter; chemistry is reported only when
all agree. ATA byte counters are unsupported without known units. NVMe
uses raw 512-byte SMART logs and exact little-endian counters (see the
[NVM Express Base Specification, revision 2.0a](https://nvmexpress.org/wp-content/uploads/NVMe-Base-Specification-2.0a-2021.07.26-Ratified-3.pdf)).
Emulated PCI NVMe/SATA in QEMU intentionally exercise the same paths.
GPU names use the PCI ID database; VRAM only where exposed.
The writer checks known serial/UUID/MAC/asset/hostname echoes before
emitting model text; firmware strings without a discoverable identifier
source cannot be proven identifier-free on arbitrary hardware.

The image build, final ZIP size, initramfs behavior, FAT32 boot, actual
Secure Boot validation, disk-hash comparison, remount and poweroff,
Windows import, and real machines remain unverified. No build, image
mount or VM run was attempted here. Battery, temperature, real SMART,
physical USB/Secure Boot and RTC behavior require hardware tests.

## Department review follow-up

- Identifier echo matching ignores normalized markers containing only one
  distinct character (including single-character placeholders). Markers
  shorter than five characters match the entire normalized field; longer
  markers match substrings. Tests preserve BIOS/DIMM/model values containing
  `0` and `1` while suppressing an eight-character serial echoed with
  separators in a product name.
- USB records always set `clockTrusted` to false because the RTC's time
  zone is unknown. The console shows the PC date and time without a Z
  suffix. The timestamp and filename formats remain those of §2.
- Storage inventory includes unsupported internal whole disks with bus
  `other`, readable guarded model and capacity, and unsupported health,
  including SAS, hardware RAID and physical-path virtio. When removability
  cannot be read, the disk remains an `other` row without a SMART query.
  Known USB, removable, virtual sysfs, network and special block devices
  are excluded. The AHCI `remapped_nvme` counts give one `raid` row per
  hidden disk with all other wrapped fields `notCollected`. The console
  reports the combined count or, for a successfully enumerated empty list,
  “Internal drives: none found”. ATA SMART uses `smartctl -d sat`.
- The ZIP includes `PCMieru/results/README.txt`. If the results directory
  is missing, the saver creates it after verifying the writable remount,
  checking both directory components for symlinks and validating their
  filesystem. Existing timestamp files are refused. The fixed `PCMieru`
  parent is required.
- Set the release version in `usb/collector/VERSION` when preparing the
  corresponding app release. The build bundles this file beside the
  collector, and the collector reads it for `producer.version`. The
  builder contains no separate app-version literal.

Follow-up verification on the development machine: 29 collector tests and
3 build tests passed (32 total). These include actual temporary-file
save/re-read and mocked remount checks, missing directory, existing results,
symlinks before and after remount, unsupported block-device inventory,
multiple AHCI remapping counts, and reading a changed release version.
The original fixture and privacy mutation tests still pass. Bash syntax
checks and ShellCheck 0.10.0 passed. No image build, actual remount or
QEMU test was run. Real Intel RST remapping, SAS/RAID/virtio sysfs and
SAT SMART behavior remain to be verified on the department machine.
