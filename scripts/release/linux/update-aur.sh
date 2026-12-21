#!/usr/bin/env bash
# Points the AUR package jaggermail-bin (scripts/release/linux/aur/jaggermail-bin) at a built Arch package: rewrites
# pkgver and sha256sums in its PKGBUILD, checks its dependency lists against the package and regenerates .SRCINFO.
# It publishes nothing. Run as a normal user where makepkg exists (Arch, or Ubuntu with apt install makepkg):
# bash scripts/release/linux/update-aur.sh --package <jaggermail-...-x86_64.pkg.tar.zst>
# See docs/releases-linux.md ("The AUR package").
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
SCRIPT_DIR="$REPO_ROOT/scripts/release/linux"
# shellcheck source=lib/common.sh
source "$SCRIPT_DIR/lib/common.sh"

AUR_NAME="jaggermail-bin"
AUR_DIR="$SCRIPT_DIR/aur/$AUR_NAME"
PKG=""

usage() {
  cat <<'EOF'
Usage: update-aur.sh --package <file>

  --package <file>   The Arch package that build-linux-release.sh or build-arch.sh built.
  -h, --help         Show this help.
EOF
}

while [ $# -gt 0 ]; do
  case "$1" in
    --package) [ $# -ge 2 ] || fail "--package needs a file."; PKG="$2"; shift 2 ;;
    --package=*) PKG="${1#*=}"; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; fail "Unknown argument: $1" ;;
  esac
done

[ -n "$PKG" ] || { usage >&2; fail "Pass --package."; }
[ -f "$PKG" ] || fail "Package not found: $PKG"
[ "$(id -u)" -ne 0 ] || fail "makepkg refuses to run as root. Run this script as a normal user."
require_tools makepkg bsdtar sha256sum

PKGINFO="$(bsdtar -xOf "$PKG" .PKGINFO)" || fail "$PKG has no .PKGINFO."
pkginfo_value() { awk -v key="$1" '$1 == key && $2 == "=" { sub(/^[^=]*= /, ""); print; exit }' <<<"$PKGINFO"; }
pkginfo_list() { awk -v key="$1" '$1 == key && $2 == "=" { sub(/^[^=]*= /, ""); print }' <<<"$PKGINFO" | sort; }
[ "$(pkginfo_value pkgname)" = "jaggermail" ] || fail "$PKG is not the jaggermail package."
FULL_PKGVER="$(pkginfo_value pkgver)"
[[ "$FULL_PKGVER" =~ ^(.+)-1$ ]] || fail "The package release of $PKG must be 1 ($FULL_PKGVER)."
PKG_VERSION="${BASH_REMATCH[1]}"
FILE_NAME="jaggermail-$PKG_VERSION-1-$PKG_ARCH.pkg.tar.zst"
[ "$(basename "$PKG")" = "$FILE_NAME" ] || fail "$PKG must be named $FILE_NAME, as the release asset is."
PKG_SHA256="$(sha256_of "$PKG")"

sed -i -e "s/^pkgver=.*/pkgver=$PKG_VERSION/" -e "s/^pkgrel=.*/pkgrel=1/" \
  -e "s/^sha256sums=.*/sha256sums=('$PKG_SHA256')/" "$AUR_DIR/PKGBUILD"
if ! grep -q "^pkgver=$PKG_VERSION$" "$AUR_DIR/PKGBUILD" || ! grep -q "^sha256sums=('$PKG_SHA256')$" "$AUR_DIR/PKGBUILD"; then
  fail "$AUR_DIR/PKGBUILD was not rewritten."
fi
(cd "$AUR_DIR" && makepkg --printsrcinfo >.SRCINFO) || fail "makepkg --printsrcinfo failed."
grep -q "pkgver = $PKG_VERSION$" "$AUR_DIR/.SRCINFO" || fail ".SRCINFO does not name $PKG_VERSION."

# The AUR PKGBUILD repeats the lists of arch/PKGBUILD.in; a list that differs from the package would install it wrongly.
srcinfo_list() { awk -v key="$1" '$1 == key && $2 == "=" { sub(/^[^=]*= /, ""); print }' "$AUR_DIR/.SRCINFO" | sort; }
[ "$(srcinfo_list depends)" = "$(pkginfo_list depend)" ] ||
  fail "depends in $AUR_DIR/PKGBUILD differs from the package. Copy the list of arch/PKGBUILD.in."
[ "$(srcinfo_list optdepends)" = "$(pkginfo_list optdepend)" ] ||
  fail "optdepends in $AUR_DIR/PKGBUILD differs from the package. Copy the list of arch/PKGBUILD.in."

TAG="v$PKG_VERSION"
step "AUR package files"
info "$AUR_DIR/PKGBUILD: pkgver $PKG_VERSION, sha256 $PKG_SHA256"
info "$AUR_DIR/.SRCINFO regenerated"
cat <<EOF

The AUR package downloads this asset, so the release comes first:

  release tag    $TAG
  release asset  $FILE_NAME

Then commit the two files here and publish them to the AUR (the owner's AUR SSH key is needed):

  git clone ssh://aur@aur.archlinux.org/$AUR_NAME.git ~/aur-$AUR_NAME   # once; later: git -C ~/aur-$AUR_NAME pull
  cp "$AUR_DIR/PKGBUILD" "$AUR_DIR/.SRCINFO" ~/aur-$AUR_NAME/
  git -C ~/aur-$AUR_NAME add PKGBUILD .SRCINFO
  git -C ~/aur-$AUR_NAME commit -m "Update to $PKG_VERSION"
  git -C ~/aur-$AUR_NAME push
EOF
