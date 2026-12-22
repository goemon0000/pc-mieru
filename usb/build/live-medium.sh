#!/bin/sh
# shellcheck disable=SC2154 # mountpoint and LIVE_MEDIA are live-boot globals.
# Sourced last by Debian live-boot in the initramfs.
# Restrict discovery to the FAT UUID passed by GRUB on the boot USB.
# Never try the stock fallback, which mounts candidate internal filesystems.
find_livefs ()
{
    case "${LIVE_MEDIA}" in
        /dev/disk/by-uuid/????-????) ;;
        *) return 1 ;;
    esac
    wanted="${LIVE_MEDIA##*/}"
    case "$wanted" in
        *[!0-9A-Fa-f-]*) return 1 ;;
    esac

    found=""
    # A duplicated UUID is ambiguous. Probe only USB block devices; never mount
    # an internal disk, even when someone has copied the USB's UUID onto it.
    for item in /sys/class/block/*
    do
        [ -e "$item" ] || continue
        path="$(readlink -f "$item")" || continue
        case "$path" in
            */usb[0-9]*/*) ;;
            *) continue ;;
        esac
        candidate="/dev/${item##*/}"
        [ -b "$candidate" ] || continue
        [ "$(blkid -s TYPE -o value "$candidate" 2>/dev/null)" = vfat ] || continue
        [ "$(blkid -s UUID -o value "$candidate" 2>/dev/null)" = "$wanted" ] || continue
        [ -z "$found" ] || return 1
        found="$candidate"
    done
    [ -n "$found" ] || return 1
    # Also require the udev link to resolve to the exact USB candidate.
    [ "$(readlink -f "$LIVE_MEDIA")" = "$found" ] || return 1
    mount -t vfat -o ro,noatime,nodev,nosuid,noexec "$found" "$mountpoint" || return 1
    if [ -f "$mountpoint/live/filesystem.squashfs" ]; then
        printf '%s\n' "$mountpoint"
        return 0
    fi
    umount "$mountpoint"
    return 1
}
