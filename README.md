<p align="center">
  <img src="branding/jaggermail/logo/Mail.svg" width="90" height="90" alt="Jaggermail logo">
</p>

<h1 align="center">Jaggermail</h1>

<p align="center">
  A native mail, calendar, contacts and tasks client for Microsoft 365, Gmail and open standards. A fork of Wino Mail.
</p>

## What this is

Jaggermail is a personal fork of Wino Mail. It keeps Wino's shared .NET backend, its mail renderer and its native interfaces. It removes everything tied to an account with the app's maker, lets you choose the AI provider, and goes further on Linux desktop integration.

## Differences from Wino Mail

Compared with Wino Mail at the commit this fork started from:

| | Wino Mail | Jaggermail |
| --- | --- | --- |
| Account with the app's maker | Wino Account, with paid plans (Plus, Pro) and add-ons | None: the only sign-ins are your mailboxes, and there is nothing to buy |
| Number of mail accounts | Three for free, more with a purchase | No limit |
| AI provider | Wino Intelligence, through Wino's servers | The one you choose: a model on your computer or network (Ollama, LM Studio or another OpenAI-compatible server), a service with your own key (OpenAI, Mistral, Gemini, Grok, DeepSeek, OpenRouter, Claude), or ChatGPT with your own subscription |
| AI usage | A paid subscription with an allowance | No allowance: only your provider's own limits, and a monthly ceiling you set yourself for automatic sorting |
| AI on the device | The small bundled model needs the Pro plan | The bundled model works for everyone. Added: translation on the device with Mozilla's Firefox Translations models, and the key sentences of a message |
| Assistant | Typed or spoken | Typed only: dictation is not there yet |
| Push relay | New mail can come through Wino's relay | Removed: the app checks your mail servers itself |
| Error reports | Sentry is built in | Removed from the Linux and Windows apps and the shared code |
| DNS lookups for account setup and sender checks | Google's DNS over HTTPS | The system's DNS servers, Google's only where the system does not tell them |
| Outlook sign-in | Wino's Microsoft Entra application | Jaggermail's own |
| Linux desktop | GTK 4 and libadwaita on freedesktop standards | The same, plus a tray icon, an unread number, GNOME Shell and KRunner search, and Plasma colors |
| Names and logos | Wino's | Its own names and logos; on Linux, navigation icons sit on raised tiles in the Colorful style |
| Releases and updates | Published packages, and an update check in the Linux app | Beta packages for Arch Linux, Ubuntu, Debian and Fedora, a Flatpak, and no update check |

With your own provider, nothing is sent for automatic sorting or for the assistant before you agree to it, per feature, and the agreement says what is sent and where.

## Status

This is a work in progress. The Linux app is released as beta packages for Arch Linux, Ubuntu, Debian and Fedora and as a Flatpak; everything else is built from source.

| Platform | State in this fork |
| --- | --- |
| Linux (amd64) | Developed and run here: GTK 4, libadwaita |
| Windows 10 and 11 | Changed alongside Linux, built less often: WinUI 3 |
| macOS, iOS, Android | Inherited from Wino Mail, not built or tested in this fork |

## Install

Arch Linux and its derivatives, from the AUR:

```bash
paru -S jaggermail-bin
```

Ubuntu 26.04 or later and Debian testing, with the `.deb` from the [releases](https://github.com/NeySlim/jaggermail/releases):

```bash
sudo apt install ./jaggermail_*_amd64.deb
```

Fedora 43 or later, with the `.rpm` from the releases:

```bash
sudo dnf install ./jaggermail-*.x86_64.rpm
```

Any other distribution, with the `.flatpak` from the releases:

```bash
flatpak install --user ./jaggermail-*.flatpak
```

## Linux integration

- Tray icon with a menu, and an unread number on the task bar or dock
- Mail search from GNOME Shell's overview and from KRunner on Plasma
- Plasma colors and accent, followed live, and sounds muted in Do Not Disturb
- Credentials in the Secret Service (GNOME Keyring or KWallet)
- AppStream metadata, a `.desktop` entry, `mailto` handling and native notifications
- Packages for Debian and Ubuntu (`.deb`), Arch Linux (`.pkg.tar.zst`) and Fedora (`.rpm`), and a Flatpak, built by the scripts in `scripts/release/linux`

## Accounts

**Microsoft 365 (Office 365) and Outlook.com**, without IMAP and without an app password:

- Sign-in on Microsoft's own page, with your organization's multi-factor authentication
- Mail, calendar, contacts and Microsoft To Do
- Focused Inbox, categories, shared mailboxes and aliases
- Meeting invitations answered from the message
- On-premises Exchange, experimental: MAPI over HTTP, Exchange Web Services or ActiveSync

**Gmail and Google Workspace**, through Google's own APIs:

- Sign-in on Google's own page
- Mail with labels, Google Calendar, Google Contacts and Google Tasks

**Open standards**, for every other server:

- IMAP, POP3 and SMTP for mail, with S/MIME signing and encryption
- CalDAV for calendars and tasks, CardDAV for contacts
- Server settings filled in for iCloud, Fastmail, Yahoo Mail, Infomaniak, mailbox.org, Posteo and others

Microsoft accounts sign in with Jaggermail's own Microsoft Entra application. Its publisher is not verified: Microsoft says so on the consent screen, and an organization's administrator may have to approve it.

The full feature list is in the [feature map](docs/feature-map.md) and the [feature guide](docs/feature-guide.md).

## Build on Linux

You need the .NET 11 SDK, GTK 4 and libadwaita.

```bash
dotnet build src/Wino.Mail.Linux/Wino.Mail.Linux.csproj
```

```bash
src/Wino.Mail.Linux/bin/Debug/net11.0/jaggermail
```

The [Linux development guide](docs/harness/development-linux.md) covers the setup and the development profile, and the [Linux release guide](docs/releases-linux.md) covers the packages. The guides for the other platforms are in `docs/harness`.

## Author

Jaggermail is developed and maintained by Lionel Alarcon ([NeySlim](https://github.com/NeySlim)).

## Credits

Jaggermail exists because of Wino Mail, written by Burak Kaan Köse and its contributors. If you want the original app, with releases for Windows, macOS and Linux, go to [Wino Mail](https://github.com/bkaankose/Wino-Mail).

## License

[GPL-3.0](LICENSE.md). Fork changes: Copyright (C) 2026 Lionel Alarcon.
