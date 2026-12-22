# Wino.Platform.Linux

Linux platform services for the [Linux app](../Wino.Mail.Linux/AGENTS.md), over freedesktop standards and the two cross-desktop interfaces named below: XDG base directories, the Secret Service through libsecret, desktop notifications, xdg-desktop-portal through GTK, the tray icon and the task bar number. It has no views and no navigation.

## Read first

| When you | Read |
| --- | --- |
| Build or run, or need a keyring in a development session | [Linux development](../../docs/harness/development-linux.md) |
| Add a contract a head must supply | [Wino.Hosting](../Wino.Hosting/AGENTS.md) and `src/Wino.Platform.Android/AndroidPlatformRegistration.cs` |

## Hard stops

- **The protection key lives in the Secret Service and nowhere else.** `LibsecretSecureItemStore` has no file fallback. When the service is missing or locked, `LinuxPlatformBootstrap.Create` throws `SecretServiceException` and the app stops with a message. Never add an unprotected store, and never use `FileProtectionKeyProvider`, which is for `Wino.Hosting` only.
- **Item names are permanent.** The schema `app.jaggermail.Mail.SecureItem`, its attributes `application`, `scope` and `account`, and the folder names in `LinuxPaths` name existing data. Changing one orphans every installation. Read them from `LinuxAppIdentity`, never from `ForkBranding`, so the development profile (`--devel`) keeps its own id, folders, keyring item and certificate stores.
- **Freedesktop standards, plus the desktop interfaces the owner allowed (20 Dec 2026).** `org.kde.StatusNotifierItem` with `com.canonical.dbusmenu` (the tray icon, `Desktop/LinuxStatusNotifierItem`) and the `com.canonical.Unity.LauncherEntry` signal (the task bar number, `Notifications/LinuxUnreadBadge`) are allowed because several desktops read them (Plasma, GNOME Shell with the AppIndicator extension or a dock, Cinnamon, Xfce, bars of wlroots compositors) and a desktop without them shows nothing. The `Inhibited` property that Plasma's notification server adds to `org.freedesktop.Notifications` is read too (`Notifications/LinuxDoNotDisturb`), only to keep the app's own sound quiet in Do Not Disturb; a server without it reads as not disturbed. `org.gnome.Shell.SearchProvider2` (`Desktop/GnomeShellSearchProvider`) answers GNOME Shell's overview search on the application's own bus name; it holds no search logic, the head gives the results through `IDesktopSearchSource`, and its provider file sets `AutoStart=false`, so a search never starts the app. `org.kde.krunner1` (`Desktop/KRunnerSearchProvider`) answers KRunner and Plasma's launcher search the same way, over the same `IDesktopSearchSource`; no D-Bus service file may ever name the application, or a search would start it. Any other GNOME-only or KDE-only D-Bus interface still needs the owner's decision. Reading a desktop's environment variables and state files is allowed (`Desktop/LinuxDesktopEnvironment`, `Desktop/OmarchyPalette`, `Desktop/PlasmaColorScheme` for Plasma's `kdeglobals`); nothing here ever writes one. Open addresses and files through `Gtk.UriLauncher` and `Gtk.FileLauncher`, and pick files through `Gtk.FileDialog`: they use the portals inside a sandbox.
- **Sign-in:** the sign-in contracts are real: browser callbacks (`LinuxExternalAuthCallbacks`), the OAuth broker, the Outlook host (`LinuxOutlookAuthenticationHost`); the head supplies the embedded browser (`GtkEmbeddedBrowserAuthBroker`), and Gmail uses the shared loopback receiver. Do not add an OAuth client id; the rules are in the root guidance.
- The MSAL token cache item `msal-cache` / `outlook-user-cache` is permanent: renaming it signs every Outlook account out.

## Always

- Reuse a portable implementation from `Wino.Services` or `Wino.Authentication` before writing one here. `AddPortablePlatformServices` supplies the ones every non-Windows head shares.
- Call libsecret through `LibraryImport` and only through its non-variadic functions (`secret_password_lookupv_sync`, `secret_password_storev_sync`, `secret_password_clearv_sync`). Variadic C functions cannot be called safely from .NET. libcanberra (`Native/Canberra.cs`) follows the same rule: `ca_context_play_full` with a property list, a native callback as an `[UnmanagedCallersOnly]` function pointer, and a missing library means silence, not an error.
- A native callback is never a managed delegate that native code keeps: Gir.Core does not keep such delegates alive. Use an `[UnmanagedCallersOnly]` function pointer.
- Subscribe to D-Bus signals only through `Native/DBusSignals`. Gir.Core's `DBusConnection.SignalSubscribe` ends the process with a `MarshalDirectiveException` when the first signal arrives. Export a D-Bus object only through `Native/DBusObjects` (`IDBusObject`), for the same reason; a property getter returns a variant the caller frees, which `DBusObjects` handles. A method that reads a database or waits for anything answers later through `IDBusDeferredObject` and its `DBusReply`, never inside the call: the call runs on the main loop.
- The tray icon owns the bus name `org.kde.StatusNotifierItem-<pid>-1` while it is shown: the watcher removes an item only when its name leaves the bus, and the application's connection stays. In a Flatpak sandbox the name is `<application id>.StatusNotifierItem`, the only kind the sandbox lets the app own. `IsHostAvailable` is false without a StatusNotifierWatcher (stock GNOME Shell); nothing may assume a tray. The head decides when the icon shows and what its menu holds (`LinuxTray`); this project has no navigation.
- `LinuxUnreadBadge` is the one place the unread totals leave the window: `LinuxNotificationBuilder.UpdateTaskbarIconBadgeAsync` gives it the shared `IUnreadBadgeService` snapshot, it sends the task bar number, and the tray reads its state. Never count unread mail anywhere else.
- S/MIME certificates live in the per-user .NET `X509Store`s `jaggermail-personal` and `jaggermail-recipient` (owner decision). Their private keys are protected by file permissions only; the Linux guide says so, and nothing here may claim keyring protection.
- Never fix a bug in shared code from this project; record a handoff in the [port plan](../../docs/linux-port-plan.md#open-handoffs-to-shared-code).
- No `MsalCacheHelper`: it binds libsecret through variadic functions. The Outlook cache goes through `ISecureItemStore`.
- Create `GtkDispatcher` on the GTK main thread. Work from that thread runs inline; other threads queue on the main context.
- When shared code gains a contract a head must supply, register it in `LinuxPlatformRegistration.cs` in the same change.
- The microphone (`Voice/LinuxMicrophoneService`) records through libpulse (`Native/PulseAudio.cs`), which PipeWire serves through pipewire-pulse: the blocking simple API on one thread per session, s16le mono at the requested rate, so nothing is resampled here. The device list opens a short-lived main loop and context and skips `.monitor` sources; `pa_source_info` and `pa_server_info` are bound only up to the fields read, so never add a later field without checking the C header. A missing library is `Unavailable`, not an error. `debug-mic` checks it (devices, level, capture to a WAV).
- The Wino Assistant shortcuts (`Voice/LinuxGlobalShortcuts`) use the `org.freedesktop.portal.GlobalShortcuts` portal (`Native/GlobalShortcutsPortal.cs`): one session binds `assistant-voice` and `assistant-text` with preferred triggers, and the desktop owns the keys. Without the portal or the interface it reports `IsAvailable` false and binds nothing; the head falls back to in-app keys. `debug-mic portal` and `debug-mic bind` check it.
- `LinuxSandbox.IsFlatpak` is the one sandbox test. Inside a sandbox the XDG variables name the app's own folders, which is right for its data; a file of the user's desktop (`kdeglobals`, a colour scheme, Omarchy's theme) is found with `LinuxSandbox.UserFolder`, and the Flatpak must grant it read-only in `scripts/release/linux/build-flatpak.sh`. Add no permission there without a service that needs it.

## Check your change

Build through the head (`dotnet build src/Wino.Mail.Linux/Wino.Mail.Linux.csproj`), in Debug and in Release. Then start the app in a session with an unlocked keyring and confirm the changed service in the running app; the Linux guide has the commands. To check the keyring item itself:

```sh
secret-tool search application app.jaggermail.Mail
```

It prints the item's attributes and its secret, so do not paste the output anywhere.
