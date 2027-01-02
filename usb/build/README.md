# PCMieru USB build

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

Outputs are `pcmieru-usb.zip` and `pcmieru-usb.img`, a disk with one FAT32
partition that starts at 1 MiB. The ZIP can be extracted directly to a FAT32
stick; that stick starts PCs with UEFI. The image also starts PCs without
UEFI, because `image.py` puts GRUB for legacy BIOS in front of the partition. The rootfs is a
mmdebstrap tar streamed to mksquashfs, retaining original file ownership
even in unshare mode. The Debian archive is fixed at
[20261222T000000Z](https://snapshot.debian.org/archive/debian/20261222T000000Z/)
(trixie main and non-free-firmware, amd64). Its Release file dates from 2026-11-21.

The build gates are the two distinct Microsoft image signature issuers,
the prefix of the signed Debian GRUB and of the 32-bit one, Debian GRUB/kernel signature listings,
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
subnet. It turns no card on: the program turns on the wired cards, or the one
wireless card that was chosen. For a wireless network the program writes the
settings for `wpa_supplicant` to a file in `/run`, starts
`pcmieru-wifi@<card>.service`, and removes the file once the network was
joined or not. Networks with WPA2 or WPA3 and a password can be joined; open
ones, WEP/WPA1 and those with a user name (802.1X) cannot. The key and certificate are made by the `openssl`
command in a folder in `/run` that is removed once they are loaded. The
firmware packages for wireless cards come from non-free-firmware; a card
whose firmware is in none of them does not work.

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

Two more ways to start exist for PCs that cannot use the signed chain. Both
read the same `grub.cfg` and start the same 64-bit kernel; with a 32-bit
processor the menu is replaced by a message.

| PC | Loader | Notes |
|---|---|---|
| 32-bit UEFI | `EFI/BOOT/BOOTIA32.EFI`, the monolithic GRUB of grub-efi-ia32-unsigned | Not signed by anyone, so Secure Boot has to be off. The kernel gets `efi=noruntime`: in virtual machines 4 of 15 starts crashed inside a call into the 32-bit firmware, and none of 10 with the option. Secure Boot is therefore reported as not readable. |
| No UEFI | `boot.img` and a `core.img` made by `grub-mkimage` from grub-pc-bin | Only in the image. GRUB asks for 1024x768 or 800x600, because the program needs a picture and not text mode. |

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

The program draws on `/dev/fb0` itself (Python, Pillow and evdev; no X or
Wayland). When it cannot, it falls back to the English text screen, because
the Linux console has no Japanese letters. The erase entry does not fall
back; it stops. Progress and summary also go to ttyS0 when present.

## QEMU / OVMF Secure Boot test

Run on the department machine after building. Ubuntu 24.04 OVMF package
paths below assume the 4 MiB firmware with Microsoft keys pre-enrolled.
Use a private writable copy of the enrolled variables. Do not reuse
physical drive paths. For a run without a person, change the first menu entry in
the copy of the GRUB config inside the image: text screen, then power off.

```sh
mkdir -p usb/build/vm
cd usb/build/vm
cp ../out/pcmieru-usb.img usb.img
cp /usr/share/OVMF/OVMF_VARS_4M.ms.fd vars.fd
sed 's/ loglevel=3$/ loglevel=3 pcmieru.mode=text pcmieru.autopoweroff/' ../grub.cfg > grub.cfg
mcopy -o -i usb.img@@1M grub.cfg ::/EFI/debian/grub.cfg
mcopy -o -i usb.img@@1M grub.cfg ::/EFI/BOOT/grub.cfg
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
mdir -i usb.img@@1M ::/PCMieru/results
mcopy -i usb.img@@1M '::/PCMieru/results/*.json' .
python3 -m json.tool pcm-condition-*.json > result.pretty
grep -F 'Saved' serial.log
# Expect no matching lines, in either JSON or serial output:
grep -E 'PCM-UNIQUE-(NVME|SATA)' pcm-condition-*.json serial.log
```

Inspect secureBoot (ok/true), both internal drive rows, absent USB,
`clockTrusted: false`, measurement values/statuses, Saved and successful
poweroff. To drive the graphical screen, start QEMU with `-qmp unix:<socket>,server,nowait`
and send keys with `send-key`; `screendump` takes the pictures.

The scripts in `usb/lab/` do this with a machine that stays up, a second virtual
machine as the main PC and a network cable between them; see its README.

For the erase entry use disk images that hold a known mark in every MiB,
and check afterwards that the erased image is all zero and the other one is
unchanged. QEMU's NVMe drive accepts Format but ignores its erase setting
and has no Sanitize, and its SATA drive has no SECURITY ERASE, so those
commands need a real drive whose contents may be lost.

## Tests

```sh
(cd usb/collector && python3 -m unittest)
(cd usb/build && python3 -m unittest test_build)
(cd usb/app && python3 -W ignore -m unittest)
shellcheck usb/build/*.sh usb/lab/*.sh
```

CI runs them on Linux. On Windows the collector tests cannot run, and the
tests that need `openssl` or Linux files are skipped.

## Checked, and not checked

Checked in virtual machines with Secure Boot on: start-up, the checks, saving
to the stick and importing the result, internal disks unchanged after the
checks and after a connection, NVMe Format, overwriting, cancelling, the stick
pulled out during an erasure, Ctrl+Alt+Del, SysRq and the power button during
an erasure, and the connection to the main PC over DHCP and a direct cable.
On one real PC (2026-12-24, an earlier build without the graphical screen): start
with Secure Boot on, measuring, saving, and Windows starting afterwards.
On one real laptop (2027-01-02, a development build of the same program): the
checks a person answers for the keyboard with its Fn keys, the touchpad, the
screen, the speakers, the microphone and the camera, an SD card, and unplugging
and plugging the charger.
On real laptops: the connection over a cable and over wireless, driven by
`linkclient.py`; over wireless not yet from the window of PCMieru.

Not checked: Sanitize, NVMe secure erase and SECURITY ERASE on real drives,
removing a leftover password on a real drive, drives behind Intel RST/VMD or
a RAID card, SAS, eMMC, erasing anything on a real PC, and on real PCs 32-bit
UEFI, legacy BIOS, the headphone jack, video outputs and the lid switch.

## Rules of the records

- Mixed battery energy totals are summed only when all values are available.
  With several batteries the cycle count is unsupported, because there is no
  single counter; the chemistry is reported only when all agree.
- ATA byte counters are unsupported without known units. NVMe uses the raw
  512-byte SMART log (see the
  [NVM Express Base Specification, revision 2.0a](https://nvmexpress.org/wp-content/uploads/NVMe-Base-Specification-2.0a-2021.07.26-Ratified-3.pdf)).
- The writer checks known serial, UUID, MAC, asset and hostname echoes before
  it writes model text. A firmware string that repeats an identifier the
  program cannot find elsewhere cannot be proven free of it.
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
