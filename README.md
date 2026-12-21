<p align="center">
  <img src="branding/jaggermail/logo/Mail.svg" width="90" height="90" alt="Jaggermail logo">
</p>

<h1 align="center">Jaggermail</h1>

<p align="center">
  A native mail, calendar, contacts and tasks client. A fork of <a href="https://github.com/bkaankose/Wino-Mail">Wino Mail</a>.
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
| Releases and updates | Published packages, and an update check in the Linux app | No release and no update check: you build from source |

With your own provider, nothing is sent for automatic sorting or for the assistant before you agree to it, per feature, and the agreement says what is sent and where.

## Status

This is a work in progress with no release and no published package. You build it from source.

| Platform | State in this fork |
| --- | --- |
| Linux (amd64) | Developed and run here: GTK 4, libadwaita |
| Windows 10 and 11 | Changed alongside Linux, built less often: WinUI 3 |
| macOS, iOS, Android | Inherited from Wino Mail, not built or tested in this fork |

## Linux integration

- Tray icon with a menu, and an unread number on the task bar or dock
- Mail search from GNOME Shell's overview and from KRunner on Plasma
- Plasma colors and accent, followed live, and sounds muted in Do Not Disturb
- Credentials in the Secret Service (GNOME Keyring or KWallet)
- AppStream metadata, a `.desktop` entry, `mailto` handling and native notifications
- Packages for Debian and Ubuntu (`.deb`), Arch Linux (`.pkg.tar.zst`) and Fedora (`.rpm`), built by the scripts in `scripts/release/linux`

## Accounts

Outlook and Microsoft 365, Gmail and Google Workspace, on-premises Exchange, any IMAP or POP3 server, and CalDAV and CardDAV for calendars, contacts and tasks.

Outlook signs in with Jaggermail's own Microsoft Entra application. Its publisher is not verified, so Microsoft says so on the consent screen.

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

GNU General Public License v3.0, the same as Wino Mail. See [`LICENSE.md`](LICENSE.md). The changes made in this fork are Copyright (C) 2026 Lionel Alarcon.
