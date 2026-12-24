#!/usr/bin/env bash
# Collect the exact source packages of a built USB ZIP into one tar for the
# release page. Runs on Debian 13; APT verifies every file against the signed
# snapshot. Usage: sources.sh <pcmieru-usb.zip> <output.tar>
set -euo pipefail
export LC_ALL=C

ZIP=$(realpath -- "$1")
OUT=$(realpath -m -- "$2")
if [[ $OUT == "$ZIP" || $OUT -ef $ZIP ]]; then
    echo "The output must not be the ZIP itself." >&2
    exit 2
fi
WORK=$(mktemp -d)
trap 'rm -rf -- "$WORK"' EXIT
LICENSES=PCMieru/licenses
unzip -q -j "$ZIP" "$LICENSES/sources.tsv" "$LICENSES/packages.tsv" "$LICENSES/snapshot.txt" -d "$WORK/inventory"
SNAPSHOT=$(<"$WORK/inventory/snapshot.txt")
[[ $SNAPSHOT =~ ^[0-9]{8}T[0-9]{6}Z$ ]]

mkdir -p "$WORK/apt/lists/partial" "$WORK/apt/cache/archives/partial" "$WORK/sources"
: > "$WORK/apt/status"
printf 'deb-src [signed-by=/usr/share/keyrings/debian-archive-keyring.gpg check-valid-until=no] %s trixie main non-free-firmware\n' \
    "https://snapshot.debian.org/archive/debian/$SNAPSHOT/" > "$WORK/apt/sources.list"
APT=(apt-get -q -o "Dir::Etc::SourceList=$WORK/apt/sources.list" -o Dir::Etc::SourceParts=/dev/null
    -o "Dir::State=$WORK/apt" -o "Dir::State::Lists=$WORK/apt/lists" -o "Dir::State::Status=$WORK/apt/status"
    -o "Dir::Cache=$WORK/apt/cache" -o Acquire::Retries=5 -o APT::Sandbox::User=root)
"${APT[@]}" update

# The list comes out of a file: only package names and versions may reach APT.
if grep -qvP '^[a-z0-9][a-z0-9+.-]+\t[0-9][A-Za-z0-9.+~:-]*$' < <(tail -n +2 "$WORK/inventory/sources.tsv"); then
    echo "sources.tsv has a line that is not a package name and a version." >&2
    exit 1
fi
mapfile -t WANTED < <(tail -n +2 "$WORK/inventory/sources.tsv" | tr '\t' '=')
(( ${#WANTED[@]} > 0 ))
(cd "$WORK/sources" && "${APT[@]}" source --download-only --only-source -- "${WANTED[@]}")

# Do not trust the exit status alone: compare the .dsc files with the inventory.
for dsc in "$WORK/sources/"*.dsc; do
    awk '/^Source:/ && !s {s=$2} /^Version:/ && !v {v=$2} END {print s "\t" v}' "$dsc"
done | sort -u > "$WORK/got"
tail -n +2 "$WORK/inventory/sources.tsv" | sort -u > "$WORK/want"
diff "$WORK/want" "$WORK/got"

cp "$WORK/inventory/"* "$WORK/sources/"
(cd "$WORK/sources" && sha256sum -- * > "$WORK/SHA256SUMS" && mv "$WORK/SHA256SUMS" .)
tar -C "$WORK" --sort=name --owner=0 --group=0 --numeric-owner --mtime="@0" -cf "$OUT" sources
printf '%s source packages, %s bytes: %s\n' "${#WANTED[@]}" "$(stat -c %s "$OUT")" "$OUT"
