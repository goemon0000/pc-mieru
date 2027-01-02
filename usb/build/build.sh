#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C

SNAPSHOT=20261222T000000Z
MIRROR="https://snapshot.debian.org/archive/debian/$SNAPSHOT/"
BASE=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)

# Called inside the mmdebstrap chroot via a customize hook.
if [[ ${1:-} == --configure ]]; then
    [[ $BASE == /opt/pcmieru && -f /etc/debian_version ]] || exit 2
    cd /opt/pcmieru
    install -m 644 live-medium.sh /usr/lib/live/boot/9999-pcmieru
    install -m 644 pcmieru.service /etc/systemd/system/pcmieru.service
    if [[ -d dev ]]; then  # only in an image made with PCM_DEV=1
        sed -i 's|/opt/pcmieru/app/main.py|/opt/pcmieru/dev/start.py|' /etc/systemd/system/pcmieru.service
        grep -q '^ExecStart=.*/opt/pcmieru/dev/start.py$' /etc/systemd/system/pcmieru.service
        # Nothing starts SSH but dev/start.py, and every start makes its own key.
        rm -f /etc/ssh/ssh_host_*
        mkdir -p /etc/systemd/system-generators
        for name in system/ssh.service system/ssh.socket system-generators/systemd-ssh-generator; do
            ln -sf /dev/null "/etc/systemd/$name"
        done
        [[ -x /usr/sbin/sshd ]]
    fi
    mkdir -p /etc/initramfs-tools/conf.d /etc/modprobe.d /etc/systemd/system /etc/udev/rules.d
    printf 'RESUME=none\n' > /etc/initramfs-tools/conf.d/resume
    printf 'MODULES=most\n' > /etc/initramfs-tools/conf.d/pcmieru
    # Include USB controllers and storage even if absent from the build host.
    printf 'xhci_pci\nehci_pci\nohci_pci\nuhci_hcd\nusb_storage\nuas\nvfat\n' >> /etc/initramfs-tools/modules
    printf 'blacklist md_mod\nblacklist dm_mod\n' > /etc/modprobe.d/pcmieru.conf
    # Saving power is of no use here, and a card of this kind (RTL8812AE) found networks but could not join one.
    printf 'options rtl8821ae ips=0 fwlps=0\n' >> /etc/modprobe.d/pcmieru.conf
    printf 'PCMieru\n' > /etc/hostname
    : > /etc/fstab
    : > /etc/resolv.conf
    : > /etc/machine-id
    mkdir -p /etc/network
    : > /etc/network/interfaces
    # No services that can configure a network, assemble disks, or run SMART
    # monitoring, or clear the PC's own hibernation and crash records in its
    # firmware variables. Empty fstab plus disabled GPT discovery prevents auto-mount.
    for unit in getty@tty1.service serial-getty@ttyS0.service \
        swap.target systemd-hibernate-resume.service systemd-hibernate-clear.service systemd-pstore.service \
        systemd-networkd.socket systemd-networkd-wait-online.service \
        systemd-resolved.service networking.service NetworkManager.service \
        wpa_supplicant.service systemd-timesyncd.service \
        smartmontools.service smartd.service nvmefc-boot-connections.service nvmf-autoconnect.service \
        udisks2.service lvm2-monitor.service lvm2-lvmpolld.service mdmonitor.service grub-common.service \
        sleep.target suspend.target hibernate.target hybrid-sleep.target ctrl-alt-del.target \
        systemd-logind.service; do
        ln -sf /dev/null "/etc/systemd/system/$unit"
    done
    # "Connect to the main PC" starts systemd-networkd by hand. It never starts with the PC.
    rm -f /etc/systemd/system/*.wants/systemd-networkd* /etc/systemd/system/dbus-org.freedesktop.network1.service
    # The same for joining a wireless network: only the unit for one card, with no install section.
    rm -f /etc/systemd/system/*.wants/wpa_supplicant* /etc/systemd/system/dbus-fi.w1.wpa_supplicant1.service
    install -m 644 pcmieru-wifi@.service /etc/systemd/system/
    install -D -m 644 pcmieru-link.network /etc/systemd/network/20-pcmieru-link.network
    # Erasing a drive takes hours. Closing the lid, the power key (logind) and
    # Ctrl+Alt+Del, even pressed many times, must not end it.
    mkdir -p /etc/systemd/system.conf.d /etc/sysctl.d
    printf '[Manager]\nCtrlAltDelBurstAction=none\n' > /etc/systemd/system.conf.d/pcmieru.conf
    # The same for Alt+SysRq. The name sorts after the default of Debian.
    printf 'kernel.sysrq = 0\n' > /etc/sysctl.d/zz-pcmieru.conf
    systemctl set-default multi-user.target
    systemctl enable pcmieru.service
    # No network autoconnect udev rule from nvme-cli, and no rule from hdparm,
    # which changes the power settings of every disk it finds.
    for rule in /usr/lib/udev/rules.d/*nvmf* /usr/lib/udev/rules.d/*nvme*connect* /usr/lib/udev/rules.d/*hdparm*; do
        [[ -e $rule ]] || continue
        ln -sf /dev/null "/etc/udev/rules.d/${rule##*/}"
    done
    # Additional block-level protection for non-USB physical disks, including
    # hotplug. No change to on-disk metadata is made by BLKROSET.
    install -m 644 99-pcmieru-readonly.rules /etc/udev/rules.d/
    update-initramfs -u -k all
    mkdir -p /export/EFI/BOOT /export/EFI/debian /export/live /export/PCMieru/results
    cp /usr/lib/shim/shimx64.efi.signed /export/EFI/BOOT/BOOTX64.EFI
    cp /usr/lib/grub/x86_64-efi-signed/grubx64.efi.signed /export/EFI/BOOT/grubx64.efi
    # PCs whose UEFI is 32-bit (tablets with an Atom, Macs before 2008). Nobody signs a shim for them.
    cp /usr/lib/grub/i386-efi/monolithic/grubia32.efi /export/EFI/BOOT/BOOTIA32.EFI
    # PCs without UEFI. Everything grub.cfg uses is in the one file, which image.py puts in front of the partition.
    mkdir /bios
    cp /usr/lib/grub/i386-pc/boot.img /bios/
    grub-mkimage -O i386-pc -p '(,msdos1)/EFI/debian' -o /bios/core.img \
        biosdisk part_msdos fat normal linux probe test echo sleep reboot cpuid all_video
    cp grub.cfg /export/EFI/debian/grub.cfg
    cp grub.cfg /export/EFI/BOOT/grub.cfg
    kernels=(/boot/vmlinuz-*)
    [[ ${#kernels[@]} == 1 && -f ${kernels[0]} ]]
    cp "${kernels[0]}" /export/live/vmlinuz
    cp "/boot/initrd.img-${kernels[0]##*/vmlinuz-}" /export/live/initrd.img
    cp README.txt /export/PCMieru/README.txt
    cp results-README.txt /export/PCMieru/results/README.txt
    cp LICENSE /export/PCMieru/LICENSE.txt
    python3 -B manifest.py /export/PCMieru/licenses
    printf '%s\n' "$SNAPSHOT" > /export/PCMieru/licenses/snapshot.txt
    exit
fi

# A development stick obeys commands of the main PC (usb/dev/README.md). It is never given to others.
case "${PCM_DEV:-}" in '') NAME=pcmieru-usb ;; 1) NAME=pcmieru-usb-dev ;; *) echo 'PCM_DEV is 1 or not set.' >&2; exit 2 ;; esac
MODE=${1:-auto}
case "$MODE" in auto|root|unshare) ;; *) echo "Usage: $0 [auto|root|unshare] [output-directory]" >&2; exit 2 ;; esac
OUT=${2:-"$BASE/out"}
mkdir -p "$OUT"
OUT=$(cd "$OUT" && pwd)
for command in mmdebstrap mksquashfs mkfs.fat mcopy sbverify strings python3 zip; do
    command -v "$command" >/dev/null
done
# The importer refuses every result of a version that is not written like this.
if ! grep -qxE '[A-Za-z0-9.+-]{1,64}' "$BASE/../collector/VERSION" || (( $(wc -l < "$BASE/../collector/VERSION") > 1 )); then
    echo "usb/collector/VERSION is not a version the importer accepts." >&2
    exit 1
fi
WORK=$(mktemp -d)
trap 'rm -rf -- "$WORK"' EXIT
mkdir "$WORK/pcmieru" "$WORK/stick"
squash() { mksquashfs - "$1" -tar -noappend -comp xz -quiet -no-progress; }
# Try the tar input on one small file before the long package download.
tar -C "$BASE" -c README.txt | squash "$WORK/probe.squashfs"
rm "$WORK/probe.squashfs"
cp "$BASE"/{build.sh,manifest.py,live-medium.sh,ended.sh,grub.cfg,pcmieru.service,99-pcmieru-readonly.rules,pcmieru-link.network,pcmieru-wifi@.service,README.txt,results-README.txt} "$WORK/pcmieru/"
mkdir "$WORK/pcmieru/collector"
cp "$BASE/../collector/"{collector.py,main.py,VERSION} "$WORK/pcmieru/collector/"
tar -C "$BASE/.." --exclude=__pycache__ --exclude=tests -c app | tar -C "$WORK/pcmieru" -x
cp "$BASE/../../LICENSE" "$WORK/pcmieru/LICENSE"
if [[ -n ${PCM_DEV:-} ]]; then
    mkdir "$WORK/pcmieru/dev"
    cp "$BASE/../dev/"{start.py,sshd_config} "$WORK/pcmieru/dev/"
    sed -i '1s/$/+dev/' "$WORK/pcmieru/collector/VERSION"
fi
# mmdebstrap exports the real uid/gid metadata in tar even in unshare mode.
# shellcheck disable=SC2016 # Hooks expand $1 inside mmdebstrap.
mmdebstrap --mode="$MODE" --architectures=amd64 --variant=minbase \
    --keyring=/usr/share/keyrings/debian-archive-keyring.gpg \
    --aptopt='Acquire::Check-Valid-Until "false"' \
    --aptopt='APT::Install-Recommends "false"' \
    --include=systemd-sysv,udev,initramfs-tools,busybox,live-boot,live-boot-initramfs-tools,linux-image-amd64,shim-signed,grub-efi-amd64-signed,grub-efi-ia32-unsigned,grub-pc-bin,python3,python3-pil,fonts-ipaexfont-gothic,python3-qrcode,alsa-utils,alsa-ucm-conf,firmware-sof-signed,firmware-intel-sound,firmware-cirrus,stressapptest,nvme-cli,hdparm,sg3-utils,mmc-utils,smartmontools,dmidecode,util-linux,iproute2,wpasupplicant,iw,wireless-regdb,firmware-iwlwifi,firmware-realtek,firmware-atheros,firmware-brcm80211,firmware-mediatek,firmware-misc-nonfree,firmware-libertas,openssl,pciutils,pci.ids \
    ${PCM_DEV:+--include=openssh-server} \
    --customize-hook="copy-in $WORK/pcmieru /opt" \
    --customize-hook='chroot "$1" /bin/bash /opt/pcmieru/build.sh --configure' \
    --customize-hook="copy-out /export /bios $WORK" \
    --customize-hook='rm -rf "$1/export" "$1/bios"' \
    trixie "$WORK/root.tar" "deb $MIRROR trixie main non-free-firmware"
mv "$WORK/export/"* "$WORK/stick/"
STICK="$WORK/stick"
SHIM="$STICK/EFI/BOOT/BOOTX64.EFI"
GRUB="$STICK/EFI/BOOT/grubx64.efi"
sbverify --list "$SHIM" > "$STICK/PCMieru/licenses/shim-signatures.txt"
# Require separate image signatures and inspect GRUB's prefix module.
python3 -B "$BASE/verify.py" "$STICK/PCMieru/licenses/shim-signatures.txt" "$GRUB" "$STICK/EFI/BOOT/BOOTIA32.EFI" \
    > "$STICK/PCMieru/licenses/grub-prefix.txt"
sbverify --list "$GRUB" > "$STICK/PCMieru/licenses/grub-signatures.txt"
sbverify --list "$STICK/live/vmlinuz" > "$STICK/PCMieru/licenses/kernel-signatures.txt"
grep -q 'Debian Secure Boot CA' "$STICK/PCMieru/licenses/grub-signatures.txt"
grep -q 'Debian Secure Boot CA' "$STICK/PCMieru/licenses/kernel-signatures.txt"
strings -el "$SHIM" > "$WORK/shim-strings"
grep -Fq 'grubx64.efi' "$WORK/shim-strings"
squash "$STICK/live/filesystem.squashfs" < "$WORK/root.tar"
SIZE=$(stat -c %s "$STICK/live/filesystem.squashfs")
(( SIZE < 4294967296 )) || { echo 'Squashfs exceeds FAT32 file limit' >&2; exit 1; }
# Build a disk with one FAT32 partition (no loop device or mount necessary).
# Allow 256 MiB for result files, FAT metadata, and the other boot files.
BYTES=$(du -sb "$STICK" | cut -f1)
MIB=$(( (BYTES + 1048575) / 1048576 + 257 ))
truncate -s "${MIB}M" "$WORK/$NAME.img"
mkfs.fat -F 32 -n PCMIERU --offset 2048 -h 2048 "$WORK/$NAME.img"
python3 -B "$BASE/image.py" "$WORK/bios" "$WORK/$NAME.img"
mcopy -i "$WORK/$NAME.img@@1M" -s "$STICK/"* ::/
(
    cd "$STICK"
    zip -q -r "$WORK/$NAME.zip" .
)
if (( $(stat -c %s "$WORK/$NAME.zip") > 600000000 )); then
    echo 'ZIP exceeds the 600 MB target' >&2
fi
mv "$WORK/$NAME.img" "$WORK/$NAME.zip" "$OUT/"
printf 'Artifacts in %s\n' "$OUT"
