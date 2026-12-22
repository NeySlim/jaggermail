#!/usr/bin/env bash
# Builds the Flatpak of Jaggermail as one .flatpak file, from a Native AOT publish, a staged tree or an existing beta
# .deb. Nothing is compiled, so it needs the flatpak command only: no SDK, no runtime and no flatpak-builder.
# bash scripts/release/linux/build-flatpak.sh [--publish-dir <dir> | --root <dir> | --from-deb <deb>]
# See docs/releases-linux.md.
set -euo pipefail
umask 022

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
SCRIPT_DIR="$REPO_ROOT/scripts/release/linux"
# shellcheck source=lib/common.sh
source "$SCRIPT_DIR/lib/common.sh"
# shellcheck source=lib/stage.sh
source "$SCRIPT_DIR/lib/stage.sh"

PUBLISH_DIR=""
ROOT_DIR=""
FROM_DEB=""
BUILD_NUMBER=""
OUTPUT_DIR=""
CHANNEL="beta"
RUNTIME_REPO="https://dl.flathub.org/repo/flathub.flatpakrepo"

# What the sandbox opens, each for one service of the app. Add nothing without a service that needs it.
FINISH_ARGS=(
  --command=jaggermail
  # Mail, calendar and contact servers, and the sign-in pages.
  --share=network
  --socket=wayland
  --socket=fallback-x11
  --share=ipc
  --device=dri
  # The microphone of voice control.
  --socket=pulseaudio
  # The protection key lives in the keyring (GNOME Keyring, KWallet), as in the other packages.
  --talk-name=org.freedesktop.secrets
  # The tray icon.
  --talk-name=org.kde.StatusNotifierWatcher
  # The Do Not Disturb state of Plasma's notification server; notifications themselves go through the portal.
  --talk-name=org.freedesktop.Notifications
  # Plasma's shell owns this name: seeing it restart is what sends the unread number again.
  --talk-name=com.canonical.Unity
  # The colours of the Plasma colour scheme and of the Omarchy theme, read-only.
  --filesystem=xdg-config/kdeglobals:ro
  --filesystem=xdg-data/color-schemes:ro
  --filesystem=xdg-config/omarchy:ro
  --filesystem=xdg-data/omarchy:ro
)

usage() {
  cat <<'USAGE'
Usage: build-flatpak.sh (--publish-dir <dir> | --root <dir> | --from-deb <deb>) [options]

  --publish-dir <dir>    Package this Native AOT publish.
  --root <dir>           Package this tree, staged from a publish by build-linux-release.sh.
  --from-deb <deb>       Package the tree of this beta .deb; its version and build are kept.
  --build-number <n>     Build number of the package. Default: the UTC time as yyDDDHHMM (from the .deb with --from-deb).
  --output <dir>         Folder for the .flatpak and its .sha256. Default:
                         $WINO_RELEASES_ROOT (or ~/Wino Releases)/<a.b.c.0>/Linux/<build>.
  --channel beta         Release channel, also the Flatpak branch (beta is the only channel now).
  -h, --help             Show this help.
USAGE
}

while [ $# -gt 0 ]; do
  case "$1" in
    --publish-dir) [ $# -ge 2 ] || fail "--publish-dir needs a folder."; PUBLISH_DIR="$2"; shift 2 ;;
    --publish-dir=*) PUBLISH_DIR="${1#*=}"; shift ;;
    --root) [ $# -ge 2 ] || fail "--root needs a folder."; ROOT_DIR="$2"; shift 2 ;;
    --root=*) ROOT_DIR="${1#*=}"; shift ;;
    --from-deb) [ $# -ge 2 ] || fail "--from-deb needs a package."; FROM_DEB="$2"; shift 2 ;;
    --from-deb=*) FROM_DEB="${1#*=}"; shift ;;
    --build-number) [ $# -ge 2 ] || fail "--build-number needs a value."; BUILD_NUMBER="$2"; shift 2 ;;
    --build-number=*) BUILD_NUMBER="${1#*=}"; shift ;;
    --output) [ $# -ge 2 ] || fail "--output needs a folder."; OUTPUT_DIR="$2"; shift 2 ;;
    --output=*) OUTPUT_DIR="${1#*=}"; shift ;;
    --channel) [ $# -ge 2 ] || fail "--channel needs a value."; CHANNEL="$2"; shift 2 ;;
    --channel=*) CHANNEL="${1#*=}"; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; fail "Unknown argument: $1" ;;
  esac
done

[ "$CHANNEL" = "beta" ] || fail "Only the beta channel exists (--channel beta)."
[ -n "$PUBLISH_DIR$ROOT_DIR$FROM_DEB" ] || { usage >&2; fail "Pass --publish-dir, --root or --from-deb."; }

# ---------------------------------------------------------------- preflight
step "Preflight"
[ "$(uname -s)" = "Linux" ] || fail "This script runs on Linux (or WSL2) only."
[ "$(uname -m)" = "$PKG_ARCH" ] || fail "This script builds $PKG_ARCH packages on an $PKG_ARCH host only."
require_tools flatpak sha256sum install jq
[ -z "$PUBLISH_DIR" ] || require_tools desktop-file-validate appstreamcli strip gzip
[ -z "$FROM_DEB" ] || require_tools dpkg-deb
resolve_package_input
PKG_VERSION="$(arch_version "$CHANNEL")"
PKG_NAME="$(flatpak_file_name "$CHANNEL")"
REF="app/$APP_ID/$PKG_ARCH/$CHANNEL"
info "Version: $VERSION (folder $FULL_VERSION), build $BUILD_NUMBER, $REF on org.gnome.Platform $FLATPAK_RUNTIME_VERSION"

[ -n "$OUTPUT_DIR" ] || OUTPUT_DIR="${WINO_RELEASES_ROOT:-$HOME/Wino Releases}/$FULL_VERSION/Linux/$BUILD_NUMBER"
mkdir -p "$OUTPUT_DIR"
OUTPUT_DIR="$(cd "$OUTPUT_DIR" && pwd)"
[ ! -e "$OUTPUT_DIR/$PKG_NAME" ] || fail "$OUTPUT_DIR/$PKG_NAME exists. Choose another build number or output folder."
STAGING="$OUTPUT_DIR/.staging-flatpak"
rm -rf "$STAGING"
mkdir -p "$STAGING"

# ---------------------------------------------------------------- stage
step "Staging the application folder"
ROOT="$STAGING/root"
stage_package_input "$ROOT" flatpak
stage_license "$ROOT"
EXECUTABLE_SHA256="$(sha256_of "$ROOT/$INSTALL_DIR/jaggermail")"

# A Flatpak application folder: what the packages install under /usr is /app in the sandbox.
APP_DIR="$STAGING/app"
FILES="$APP_DIR/files"
mkdir -p "$APP_DIR/var"
mv "$ROOT/usr" "$FILES"
[ "$(readlink "$FILES/bin/jaggermail")" = "../lib/jaggermail/jaggermail" ] || fail "The link in bin does not lead to the app folder."
cat >"$APP_DIR/metadata" <<METADATA
[Application]
name=$APP_ID
runtime=org.gnome.Platform/$PKG_ARCH/$FLATPAK_RUNTIME_VERSION
sdk=org.gnome.Sdk/$PKG_ARCH/$FLATPAK_RUNTIME_VERSION
METADATA

# The catalogue entry software centres and "flatpak list" read the name and version from.
if appstreamcli compose --no-net --prefix=/ --origin="$APP_ID" --result-root="$FILES" \
  --data-dir="$FILES/share/app-info/xmls" --icons-dir="$FILES/share/app-info/icons/flatpak" \
  --components="$APP_ID" "$FILES" >"$STAGING/compose.log" 2>&1 && [ -f "$FILES/share/app-info/xmls/$APP_ID.xml.gz" ]; then
  info "AppStream catalogue entry composed"
else
  rm -rf "$FILES/share/app-info"
  info "appstreamcli compose is not available (appstream-compose): the Flatpak has no catalogue entry, only its metainfo."
fi

# ---------------------------------------------------------------- build
step "Building $PKG_NAME"
flatpak build-finish "${FINISH_ARGS[@]}" "$APP_DIR" >"$STAGING/finish.log" 2>&1 ||
  { cat "$STAGING/finish.log" >&2; fail "flatpak build-finish failed."; }
EXPORTED=(
  "share/applications/$APP_ID.desktop"
  "share/icons/hicolor/scalable/apps/$APP_ID.svg"
  "share/icons/hicolor/symbolic/apps/$APP_ID-symbolic.svg"
  "share/icons/hicolor/symbolic/apps/$APP_ID-unread-symbolic.svg"
  "share/gnome-shell/search-providers/$APP_ID.search-provider.ini"
  "share/krunner/dbusplugins/$APP_ID.desktop"
  "share/metainfo/$APP_ID.metainfo.xml"
)
for file in "${EXPORTED[@]}"; do
  [ -f "$APP_DIR/export/$file" ] || fail "flatpak build-finish did not export $file, so the desktop would not see it."
done
info "Exported the desktop entry, icons, metainfo, GNOME Shell search provider and KRunner plugin"

REPO="$STAGING/repo"
# The icons are this repository's own, and a container cannot nest the sandbox of the icon validator.
flatpak build-export --disable-sandbox --arch="$PKG_ARCH" --subject="Jaggermail $PKG_VERSION" \
  --timestamp="$(date -u -d "@${SOURCE_DATE_EPOCH:-$(date +%s)}" +%Y-%m-%dT%H:%M:%SZ)" \
  "$REPO" "$APP_DIR" "$CHANNEL" >"$STAGING/export.log" 2>&1 ||
  { cat "$STAGING/export.log" >&2; fail "flatpak build-export failed."; }
BUNDLE="$STAGING/$PKG_NAME"
# The bundle names Flathub as the place to get the GNOME runtime from when it is not installed.
flatpak build-bundle --arch="$PKG_ARCH" --runtime-repo="$RUNTIME_REPO" "$REPO" "$BUNDLE" "$APP_ID" "$CHANNEL" \
  >"$STAGING/bundle.log" 2>&1 || { cat "$STAGING/bundle.log" >&2; fail "flatpak build-bundle failed."; }

# ---------------------------------------------------------------- check
# The bundle is read back into an empty repository, and the files it holds are compared with the staged ones.
PKG="$OUTPUT_DIR/$PKG_NAME"
if command -v ostree >/dev/null 2>&1; then
  CHECK="$STAGING/check"
  ostree init --repo="$CHECK" --mode=archive
  flatpak build-import-bundle --no-update-summary "$CHECK" "$BUNDLE" >"$STAGING/import.log" 2>&1 ||
    { cat "$STAGING/import.log" >&2; fail "$PKG_NAME cannot be read back."; }
  [ "$(ostree --repo="$CHECK" cat "$REF" /files/lib/jaggermail/jaggermail | sha256sum | cut -d' ' -f1)" = "$EXECUTABLE_SHA256" ] ||
    fail "The executable in $PKG_NAME is not the staged one."
  [ "$(ostree --repo="$CHECK" cat "$REF" /files/lib/jaggermail/distribution | sed -n 's/^package=//p')" = "flatpak" ] ||
    fail "The distribution file in $PKG_NAME does not name package flatpak."
  ostree --repo="$CHECK" cat "$REF" /metadata >"$STAGING/metadata"
  grep -qx "command=jaggermail" "$STAGING/metadata" || fail "$PKG_NAME has no command."
  grep -qx "runtime=org.gnome.Platform/$PKG_ARCH/$FLATPAK_RUNTIME_VERSION" "$STAGING/metadata" || fail "$PKG_NAME names another runtime."
  mv "$BUNDLE" "$PKG"
  info "$PKG ($(( $(size_of "$PKG") / 1048576 )) MB), executable unchanged"
else
  mv "$BUNDLE" "$PKG"
  info "$PKG ($(( $(size_of "$PKG") / 1048576 )) MB); ostree is not installed, so its files were not compared."
fi

(cd "$OUTPUT_DIR" && sha256sum "$PKG_NAME" >"$PKG_NAME.sha256")
rm -rf "$STAGING"

step "Done"
info "$PKG"
info "$PKG.sha256"
