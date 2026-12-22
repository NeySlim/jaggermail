# Linux release packages

The Linux app (`src/Wino.Mail.Linux`, issue #1216) is released as a **beta** for `amd64`/`x86_64` in four formats made
from one Native AOT publish: a Debian package, an Arch Linux package (also for Omarchy), a Fedora RPM and a Flatpak
file for every other distribution. They are installed from the file, with no update check in the app. There is no
APT, pacman, DNF or Flatpak repository, the app is not on Flathub, and there is no arm64 build. The AUR package `jaggermail-bin` installs the
Arch package from a GitHub release of this repository; see [The AUR package](#the-aur-package).

| Step | Script | Host | Credentials |
| --- | --- | --- | --- |
| Build and verify | `scripts/release/linux/build-linux-release.sh` | Ubuntu 26.04 (native or WSL2), amd64 | None |
| The Debian package | `scripts/release/linux/build-deb.sh` | Same | None |
| The Arch package | `scripts/release/linux/build-arch.sh` | Same (or Arch), as a normal user | None |
| The RPM | `scripts/release/linux/build-rpm.sh` | Same (or Fedora) | None |
| The Flatpak | `scripts/release/linux/build-flatpak.sh` | Same (or any system with `flatpak`) | None |
| The AUR files | `scripts/release/linux/update-aur.sh` | Arch, or Ubuntu with `makepkg` | None to prepare; the owner's AUR SSH key to publish |

## Supported systems

The app needs GTK 4.20 or later, libadwaita 1.8 or later, WebKitGTK 6.0, Pango, Cairo, gdk-pixbuf, fontconfig and glibc
2.38 or later (the newest symbol version the Native AOT executable uses is `GLIBC_2.38`), on amd64/x86_64. The native
mail renderer draws mail with Pango, Cairo, gdk-pixbuf and fontconfig; WebKitGTK only shows the Exchange organisation
sign-in. Enchant (spell checking in the composer), the Liberation fonts (for
messages that name Arial, Times New Roman or Courier New) and the WebP loader of gdk-pixbuf are recommended, not
required. Fedora has no WebP loader package, so the RPM does not recommend one.

| System | Package | State |
| --- | --- | --- |
| Ubuntu 26.04, Ubuntu 26.10 | `.deb` | Installed in a clean container, libraries resolved |
| Debian forky (testing) | `.deb` | Installed in a clean container, libraries resolved |
| Arch Linux (current), Omarchy | `.pkg.tar.zst` | Installed in a clean container, libraries resolved; run on an Arch-based system with KDE Plasma 6 |
| Fedora 43, 44 and 45 | `.rpm` | Installed with `dnf` in a clean container, `rpm -V` clean, libraries resolved |
| Any distribution with Flatpak | `.flatpak` | Installed with `flatpak install --user` on a system without the GNOME runtime; run on KDE Plasma 6: keyring, tray icon, Plasma colours, GNOME Shell and KRunner search answered from the sandbox. Sign-in, file dialogs, printing and launch at sign-in were not checked in the sandbox |

The Flatpak runs on the GNOME 51 runtime of Flathub, which Flatpak installs with it, so it does not depend on the
system's GTK or glibc; it is the package for Debian 13, Fedora 42 and any distribution without a package of its own.

Debian 13 (trixie) has GTK 4.18, so the `.deb` does not install there. Fedora 42 and older lack GTK 4.20 and
libadwaita 1.8. The .NET runtime in the executable loads OpenSSL 3 or 4 and the system's ICU by name, so new OpenSSL
and ICU releases need no rebuild.

## One-time setup

Install the tools of the [Linux development guide](harness/development-linux.md#requirements) and the packaging tools:

```sh
sudo apt install clang zlib1g-dev dpkg-dev fakeroot lintian jq appstream desktop-file-utils curl git \
  makepkg pacman-package-manager rpm rpmlint libarchive-tools zstd flatpak ostree appstream-compose
```

On an Arch host only the Arch package and the Flatpak can be built (`--only arch,flatpak`): Arch has no dpkg, and the
script needs it for the `.deb` alone. The tools are
`sudo pacman -S clang zlib fakeroot jq appstream desktop-file-utils libarchive zstd namcap flatpak ostree`.

`makepkg` (Ubuntu's package of pacman's build tool) refuses to run as root, so build as a normal user. `namcap` exists
only on Arch: on Ubuntu the Arch package is not linted (`build.json` records `"not run"`); lint it on Arch with
`namcap <package>` when its contents change.

The publish must be linked against a glibc older than 2.43, or the executable binds `atan2f@GLIBC_2.43` and does
not start on Fedora 43. `check_publish_dir` refuses a publish that needs more than glibc 2.38
(`GLIBC_FLOOR` in `lib/common.sh`). On Ubuntu 26.04 (glibc 2.43) publish on Ubuntu 24.04 first, in a container or
another machine, and package that folder:

```sh
dotnet publish src/Wino.Mail.Linux/Wino.Mail.Linux.csproj -c Release -r linux-x64 -p:WinoLinuxPublish=Aot \
  -p:Version=<a.b.c> -o <publish folder>
bash scripts/release/linux/build-linux-release.sh --publish-dir <publish folder>
```

`WINO_ALLOW_NEWER_GLIBC=1` accepts a newer glibc for a package of the build host only, such as `--only arch` on Arch.

Install the .NET SDK that `global.json` selects into `~/.dotnet` (or on `PATH`). `lintian` is optional for the scripts,
but a release should be linted: without it the build prints that the package was not linted and records
`"lintian": "not run"` in `build.json`.

## Build

```sh
bash scripts/release/linux/build-linux-release.sh
```

It asks whether to translate missing resources first (as the macOS scripts do; `--translate`, `--skip-translation`,
`--non-interactive`), then runs one Native AOT publish (`-p:WinoLinuxPublish=Aot`, never `-p:PublishAot`), stages the
package tree once (`lib/stage.sh`), runs `build-deb.sh`, `build-arch.sh`, `build-rpm.sh` and `build-flatpak.sh` on that
tree, writes the build record, and checks its own output. Options: `--build-number <n>` (default: the UTC time as
`yyDDDHHMM`, as on macOS), `--output-root <path>`, `--only deb,arch,rpm,flatpak` or `--skip <kinds>` (a missing tool of a
selected format stops the preflight), `--publish-dir <dir>` (package an existing publish), `--skip-lintian`,
`--skip-rpmlint`. It needs no credentials and no network beyond NuGet, and it stops when the build folder exists.

`--from-deb <deb>` repackages a beta `.deb` that is already built: it keeps the package's version, build and file,
extracts its tree, builds the Arch package, the RPM and the Flatpak from it, and writes `build.json` (commit and
lintian result taken from the old `build.json`) and `SHA256SUMS` again. Pointed at the `.deb` in its own build folder,
it adds the other packages to that folder; if it fails there, the folder gets its old record and checksums back.
Each packaging script also runs alone with `--publish-dir`, `--root` (a tree staged by `build-linux-release.sh`) or
`--from-deb`.

The version is the Windows manifest version: `2.2.15.0` becomes app version `2.2.15` (`Wino.Mail.Linux.csproj` reads
it, as Android does), Debian and RPM version **`2.2.15~beta<build>`** (RPM release `1`, no `%{?dist}`: one package for
every Fedora) and Arch version **`2.2.15beta<build>-1`** (pacman allows no `~`). The Flatpak has no version of its own
in its reference: its branch is the channel (`beta`), and its metainfo carries the Debian version. In the first three a beta sorts before the
final version and a newer build after an older one: `vercmp 2.2.15beta2 2.2.15` and `rpm.vercmp("2.2.15~beta2",
"2.2.15")` both give `-1`.

### Output

`${WINO_RELEASES_ROOT:-~/Wino Releases}/<a.b.c.0>/Linux/<build>/`:

```text
jaggermail_<a.b.c>~beta<build>_amd64.deb              the Debian package
jaggermail-<a.b.c>beta<build>-1-x86_64.pkg.tar.zst     the Arch package
jaggermail-<a.b.c>~beta<build>-1.x86_64.rpm            the RPM
jaggermail-<a.b.c>beta<build>-x86_64.flatpak           the Flatpak, as one file
<each package>.sha256
build.json        version, build, channel, commit and dirty flag, deb/debVersion, and per package its file, version
                  and lint result (packages.deb, packages.arch, packages.rpm, packages.flatpak)
SHA256SUMS        the packages and build.json
Symbols/amd64/    jaggermail.dbg and the *.pdb files (not packaged)
publish.log, package.log, package-arch.log, package-rpm.log, package-flatpak.log
```

### The packages

All four install the same files; only `distribution` names its format, and the Flatpak has them under `/app` instead
of `/usr`. The Debian package:

```text
/usr/lib/jaggermail/      jaggermail, the four native libraries, Fonts/, Models/, Themes/, Assets/, icons/, distribution
/usr/bin/jaggermail       -> ../lib/jaggermail/jaggermail
/usr/share/applications/app.jaggermail.Mail.desktop
/usr/share/icons/hicolor/<size>/apps/app.jaggermail.Mail.png
/usr/share/icons/hicolor/scalable/apps/app.jaggermail.Mail.svg, .../symbolic/apps/app.jaggermail.Mail-symbolic.svg and app.jaggermail.Mail-unread-symbolic.svg (the tray icon)
/usr/share/metainfo/app.jaggermail.Mail.metainfo.xml (with a <release type="development"> entry)
/usr/share/gnome-shell/search-providers/app.jaggermail.Mail.search-provider.ini (mail in GNOME Shell's search)
/usr/share/krunner/dbusplugins/app.jaggermail.Mail.desktop (mail in KRunner)
/usr/share/man/man1/jaggermail.1.gz, /usr/share/doc/jaggermail/{copyright,changelog.gz}
/usr/share/lintian/overrides/jaggermail
```

The data stays beside the executable because the app reads it from `AppContext.BaseDirectory`, which Native AOT
resolves through the `/usr/bin` link. `dpkg-shlibdeps` finds only libc, libgcc and libstdc++ (GTK, libadwaita,
WebKitGTK, Pango, Cairo, gdk-pixbuf, fontconfig, libsecret, libcanberra, libpulse, ICU and OpenSSL are loaded by name at
run time), so the rest of `Depends` is in `scripts/release/linux/deb/control.in`. Its `Recommends` adds
`libenchant-2-2` (spell checking in the composer), `fonts-liberation` and `webp-pixbuf-loader`. There are no maintainer scripts: the triggers of `desktop-file-utils`,
`hicolor-icon-theme` and AppStream refresh the caches. Removing the package keeps the user's data in
`~/.local/share/jaggermail` and the keyring item.

The text file `/usr/lib/jaggermail/distribution` (`channel=beta`, `package=deb|arch|rpm|flatpak`, `build=<n>`) marks a packaged
copy. Without it a build is a development build: About shows no "(Beta)".

The **Arch package** (`build-arch.sh`, `arch/PKGBUILD.in`, `arch/makepkg.conf`) is made by `makepkg` from a generated
PKGBUILD that copies the staged tree; `arch/makepkg.conf` is a complete configuration, so neither the host's
`/etc/makepkg.conf` nor a user's `makepkg.conf` changes the result. `options=('!strip' '!debug' ...)` keeps the
executable byte for byte (the script checks its SHA-256), the package is zstd level 19, and it has no install script:
pacman's hooks refresh the icon and desktop caches. Instead of `/usr/share/doc` and the lintian overrides it carries
`/usr/share/licenses/jaggermail/` (`LICENSE`, the copyright file, plus `MIT` and `BSD-3-Clause`, which namcap requires).
`depends` lists the libraries loaded by name (gtk4, libadwaita, webkitgtk-6.0, pango, cairo, gdk-pixbuf2, fontconfig,
libsecret, libcanberra, libpulse, icu, openssl, glibc, gcc-libs, ca-certificates, hicolor-icon-theme); the Secret
Service provider (kwallet on KDE Plasma, gnome-keyring elsewhere), sounds, the portal and its KDE and GNOME backends, fonts (with ttf-liberation), webp-pixbuf-loader, Enchant, the English dictionary and krb5 are
`optdepends`. A Secret Service with an unlocked default collection is still required at run
time; Omarchy has gnome-keyring and KDE Plasma has KWallet.

The **RPM** (`build-rpm.sh`, `rpm/jaggermail.spec.in`) is made by `rpmbuild` with stripping, debug packages, build-id
links and `brp` post-processing turned off, `AutoReqProv: no` (the bundled libraries must not become Provides of the
system), RPM v4 format (`_rpmformat 4`; rpm 6 writes v6 by default) and a zstd level 19 payload. `Requires` names
the same libraries by Fedora package (`gtk4 >= 4.20`, `libadwaita >= 1.8`, `webkitgtk6.0`, `pango`, `cairo`, `gdk-pixbuf2`, `fontconfig`, `libsecret`, `libcanberra`, `pulseaudio-libs`,
`libicu`, `openssl-libs`, `glibc >= 2.38`, `libstdc++`, `libgcc`, `ca-certificates`, `hicolor-icon-theme`);
`Recommends` and `Suggests` the optional ones. rpmlint findings are checked against `rpm/rpmlint-accepted`
(`no-signature`, `explicit-lib-dependency`, and the openSUSE defaults of Ubuntu's rpmlint); any other finding fails the
build, on Ubuntu and on Fedora alike.

The **Flatpak** (`build-flatpak.sh`) is one `.flatpak` file with the reference `app/app.jaggermail.Mail/x86_64/beta` on
the runtime `org.gnome.Platform` (`FLATPAK_RUNTIME_VERSION` in `lib/common.sh`). Nothing is compiled, so the script
needs neither the SDK nor `flatpak-builder`: it writes the application folder (the staged tree as `files/`, and a
`metadata` file), composes the AppStream catalogue entry when `appstreamcli compose` exists, and runs
`flatpak build-finish`, `build-export` and `build-bundle`. It fails when the desktop entry, an icon, the metainfo, the
GNOME Shell search provider or the KRunner plugin is not exported, and with `ostree` installed it reads the bundle back
and compares the executable with the staged one. The file names Flathub as the source of the runtime, so installing it
on a system without the runtime downloads it. GTK, libadwaita, WebKitGTK, libsecret, libpulse, ICU and OpenSSL come
from the runtime.

The sandbox opens only what a service of the app uses (`FINISH_ARGS` in the script):

| Permission | For |
| --- | --- |
| `--share=network` | Mail, calendar and contact servers, the sign-in pages |
| `--socket=wayland`, `--socket=fallback-x11`, `--share=ipc`, `--device=dri` | The window |
| `--socket=pulseaudio` | The microphone of voice control |
| `--talk-name=org.freedesktop.secrets` | The protection key in the keyring, the same item as the other packages |
| `--talk-name=org.kde.StatusNotifierWatcher` | The tray icon; its bus name is `app.jaggermail.Mail.StatusNotifierItem` in the sandbox |
| `--talk-name=org.freedesktop.Notifications` | The Do Not Disturb state; notifications go through the portal |
| `--talk-name=com.canonical.Unity` | Sending the unread number again when the shell restarts |
| `--filesystem=xdg-config/kdeglobals:ro`, `xdg-data/color-schemes:ro` | The colours of the Plasma colour scheme |
| `--filesystem=xdg-config/omarchy:ro`, `xdg-data/omarchy:ro` | The Omarchy theme |

Files are opened and saved through the file chooser portal, links through the OpenURI portal, and launch at sign-in
through the Background portal. What differs from the other packages:

- The data is in `~/.var/app/app.jaggermail.Mail`, so a copy installed from another package does not share its
  accounts with the Flatpak. Both use the same keyring item.
- There are no notification sounds: the runtime has no libcanberra and no sound theme.
- The Plasma colours are read when the app starts; a colour scheme changed while it runs applies at the next start,
  and a scheme that only exists in `/usr/share/color-schemes` with no colours in `kdeglobals` is not found.
- Settings lists no browser to open links with: the sandbox does not see the installed browsers, and links open in
  the default one.
- Kerberos sign-in to an Exchange server does not see the tickets of the session.

## From the Windows PC (WSL2)

Native AOT cannot build `linux-x64` on Windows, so the Windows PC uses the same bash scripts in WSL2:

1. In WSL2 Ubuntu 26.04, install the tools above. Clone the repository inside the Linux file system (not under
   `/mnt/c`: slow, and it loses executable bits and line endings) and pull the working branch.
2. `bash scripts/release/linux/build-linux-release.sh`. Keep the default output root in the WSL home; Windows sees it as
   `\\wsl.localhost\<distro>\home\<user>\Wino Releases`.
3. Install the package once yourself: inside WSL (WSLg shows the window) or on a real Ubuntu.

No script uploads the packages, and the app has no update check: a new build is installed over the old one by hand.
The packages are not signed: share them only over a channel you trust, with their `.sha256`.

## Installing

- **Ubuntu and Debian:** open the `.deb` (App Center installs it) or run `sudo apt install ./jaggermail_<...>_amd64.deb`.
- **Fedora:** `sudo dnf install ./jaggermail-<...>.x86_64.rpm`, or open it in Software. dnf installs an unsigned package
  named on its command line.
- **Arch Linux and Omarchy:** `sudo pacman -U ./jaggermail-<...>-x86_64.pkg.tar.zst`. A local file is accepted without a
  signature (`LocalFileSigLevel = Optional`). From the AUR: `paru -S jaggermail-bin`.
- **Any other distribution, with Flatpak:** `flatpak install --user ./jaggermail-<...>-x86_64.flatpak`, then
  `flatpak run app.jaggermail.Mail` or the launcher. The file is not signed; Flatpak installs a local file without a
  signature. Remove it with `flatpak uninstall app.jaggermail.Mail`; `--delete-data` also removes its data.

## The AUR package

`scripts/release/linux/aur/jaggermail-bin` holds the `PKGBUILD` and `.SRCINFO` of the AUR package `jaggermail-bin`. It
builds nothing: it downloads the Arch package from a GitHub release, checks its SHA-256 and installs the same files. It
provides and conflicts with `jaggermail`, so it replaces a copy installed from the file.

The release it reads has the tag `v<pkgver>` (for example `v2.2.15beta<build>`) and the asset
`jaggermail-<pkgver>-1-x86_64.pkg.tar.zst`, the file name the build writes. Publishing has three steps, in this order,
and each one is the owner's decision:

1. Point the AUR files at the built package. This rewrites `pkgver` and `sha256sums`, regenerates `.SRCINFO`, fails
   when the dependency lists differ from the package (they repeat `arch/PKGBUILD.in`), and publishes nothing:

   ```sh
   bash scripts/release/linux/update-aur.sh --package <release folder>/jaggermail-<pkgver>-1-x86_64.pkg.tar.zst
   ```

2. Create the GitHub release with that tag and upload the package as its asset.
3. Commit the two files here, then copy them to a clone of `ssh://aur@aur.archlinux.org/jaggermail-bin.git`, commit
   and push. The script prints the commands. The AUR shows the maintainer line of the `PKGBUILD` and the author of that
   commit.

To try the AUR files before a release exists, copy the two files and the package into an empty folder and run `makepkg`
there: it uses the local file instead of downloading it.

## Owner test checklist

Arch, Omarchy and Fedora: install with the commands above, start from the launcher, About shows `2.2.15 (Beta)`, and
`sudo pacman -R jaggermail` or `sudo dnf remove jaggermail` leaves no package files and keeps the data.

Ubuntu:

On a clean Ubuntu 26.04: install by double click; the launcher shows the icon and "Wino Mail"; About shows
`2.2.15 (Beta)`; notifications carry the app name; `wino://` and `mailto:` open the app (after choosing it as the mail
app); `.eml` files offer Open With Wino Mail; `sudo apt remove jaggermail` leaves no package files and keeps the data.
