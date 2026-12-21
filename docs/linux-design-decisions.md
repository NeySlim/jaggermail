# Wino Mail for Linux: design decisions

Decisions for the GTK 4 and libadwaita app in `src/Wino.Mail.Linux` and the Linux control libraries under `controls/` (issue #1216). Shared ViewModels, services, sync, storage and the reader and editor engine are unchanged by any of them; every section below is a presentation decision. The shell, workflow and naming follow the [macOS design decisions](macos-design-decisions.md) and the [Wino design guideline](wino-design-guideline.md) unless a section here says otherwise. Project rules are in [src/Wino.Mail.Linux/AGENTS.md](../src/Wino.Mail.Linux/AGENTS.md); the developer guide is [Linux development](harness/development-linux.md).

## Tray icon and task bar number (20 December 2026)

| Topic | Decision |
| --- | --- |
| Interfaces | The tray icon is an `org.kde.StatusNotifierItem` with a `com.canonical.dbusmenu` menu; the unread number is the `com.canonical.Unity.LauncherEntry` signal. Neither is a freedesktop standard, both are read by several desktops, and a desktop that reads neither (stock GNOME Shell) shows nothing. |
| When the icon shows | While App close behavior is "Run in the background with tray icon" and a StatusNotifierWatcher is on the session bus, for the whole run of the app, not only while the window is closed. Without a tray the option is not offered and a stored tray choice reads as "without tray icon". |
| Icon | The symbolic app icon, so it takes the panel's colour like the desktop's own icons; a second icon with a red dot while an account that feeds the tray has unread mail. The description under the name is the unread total of the task bar number. No blinking and no "needs attention" state. |
| Click and menu | A click opens the window, with the activation token of the click when the tray sends one (Plasma does), so the compositor gives it the focus. It never hides the window: closing does that, and closing without an account quits. The menu holds Open, New Mail and Exit, in the app's language. |
| Number | The total of the accounts whose "Taskbar badge" switch is on, as on the other platforms, sent again when Plasma's shell restarts. Zero hides it. |
| Settings | Settings › General › App close behavior gains the tray option where a tray exists. Settings › Mail › Unread badges shows each account's share of the number, and an account's page the "Taskbar badge" switch and, where a tray exists, the "Tray icon" switch. |

## Icon tiles and mode marks (21 December 2026)

The owner finds flat icons dull. With the Colorful icon style, the places of the app get relief; the Monochrome style and high contrast keep the plain glyphs.

| Topic | Decision |
| --- | --- |
| App marks | The four marks (Mail, Calendar, Contacts, To Do) keep their colours and get a soft gradient, a light rim and a soft shadow. No glass effect. The files hold no filter and no clip path, so every renderer draws them the same. |
| Tiles | In the folder rows of the sidebar and in the Settings sidebar, a glyph sits on a small raised tile of its accent colour, drawn white. The colour is the one the glyph has in the colour font; a glyph without one gets a grey tile. A row the user coloured (a category, a virtual folder, a task list, an account group) gets a tile of that colour, with a black glyph on a light one. |
| Not tiles | Commands stay plain: toolbars, menus, buttons, the "New mail" row. Account rows keep the account picture. |
| Mode switcher | The four modes show the app marks instead of glyphs; Settings keeps its glyph. The selected mode is marked the way the "App switcher style" setting says. |
| No new setting | "Icon style" decides: Colorful is tiles and marks, Monochrome is glyphs. |

## Desktop search (20 December 2026)

GNOME Shell's overview search, and KRunner with Plasma's launcher search, show mail from Jaggermail under the app's name, like Files or Calendar show theirs.

| Topic | Decision |
| --- | --- |
| Interface | `org.gnome.Shell.SearchProvider2` on the application's bus name at `/app/jaggermail/Mail/SearchProvider`, announced by `app.jaggermail.Mail.search-provider.ini` in `/usr/share/gnome-shell/search-providers`. It is GNOME's own interface (owner decision, 20 Dec 2026); another desktop's search gets its own adapter over the same source. |
| KRunner | `org.kde.krunner1` on the same bus name at `/app/jaggermail/Mail/KRunner`, announced by `/usr/share/krunner/dbusplugins/app.jaggermail.Mail.desktop` (owner decision, 21 Dec 2026). Same results, as matches with the sender and date as subtext, ranked in the index's order below applications; no actions and no "show more". The click's activation token gives the window the focus. Plasma's System Settings › Search turns it off. No D-Bus service file names the app, so KRunner never starts it. |
| Never starts the app | The provider file sets `AutoStart=false`: the Shell asks only while the app runs, in a window or in the background. Typing in the overview never starts a mail client and its synchronization. |
| Results | The hits of the local full-content index for the typed words, best match first, at most ten (the Shell shows five). No Junk, Deleted or Drafts. A query shorter than three characters gets nothing. Mail whose content is not downloaded yet is not found; the background download fills that in. |
| A result | Name: the subject, or "No subject". Description: the sender and the date. Icon: `mail-unread-symbolic` or `mail-read-symbolic` from the icon theme. |
| Opening | A result opens that mail in the main window, the way a notification click does, also from another mode and when the window was hidden in the background. "Show more" opens the mail list with the same words searched in all folders. |
| App lock | While the app is locked the provider returns no result and no description. A result or a search activated then shows the lock screen and continues after the unlock. |
| No setting | GNOME Settings › Search lists Jaggermail with its own switch and order; the app adds none. |
| Answering | Every method answers after its work, off the main loop's call, and a new question cancels the search before it. |

## Plasma profile (20 December 2026)

On KDE Plasma (`XDG_CURRENT_DESKTOP` names `KDE`) the app keeps its libadwaita layout and takes Plasma's colours, accent and habits. It reads Plasma's files and never writes them.

| Topic | Decision |
| --- | --- |
| Colours | The `[Colors:…]` groups of `kdeglobals`, or the scheme file named by `ColorScheme` when `kdeglobals` holds none. Applied under the same rule as the Omarchy palette: Follow the Plasma colors is on (Settings › Personalization, default on, key `LinuxFollowPlasmaColors`), the Default Wino theme is selected, no theme-editor preview is shown, and the scheme's light or dark mode is the applied one. |
| Mapping | Window, sidebars and dialogs ← `Window/BackgroundNormal`; every foreground ← `Window/ForegroundNormal`; lists and text ← `View/BackgroundNormal`; header bars ← `Header/BackgroundNormal`, and `Header][Inactive` while the window is not active; cards and popovers ← `Button/BackgroundNormal`; destructive and error, success, warning ← the window's negative, positive and neutral foregrounds. |
| Accent | `AccentColor` when the user picked one, else `Selection/BackgroundNormal`. It applies with any Wino theme while Follow the Plasma colors is on, because libadwaita rounds the desktop's accent to one of its own nine colours. An accent picked in the app still wins. |
| Live changes | A file monitor on `kdeglobals`, settled for 250 ms. Plasma rewrites the file for unrelated settings, so the app applies again only when the colours or the accent differ. Light and dark follow the desktop through libadwaita as before. |
| Window buttons | Their place and order come from the desktop's `gtk-decoration-layout`, as everywhere. Minimize and maximize are bare glyphs and close keeps its disc, as Breeze draws them; hovering shows the disc. The windows keep libadwaita's header bars: an `Adw.ApplicationWindow` has no server-side title bar. |
| Do Not Disturb | Plasma's notification server holds the banners back itself. The app reads its `Inhibited` property before it plays a notification sound and stays silent while it is true. Notifications are still sent, so they reach the history. |
| Dialogs | Files open and save through `Gtk.FileDialog`, which uses the file chooser portal, so Plasma shows its own dialog. Printing uses the renderer's GTK print dialog. |
| Keyring, tray, number | KWallet serves the Secret Service; the tray icon and the task bar number are in the section above. |
| Out of scope | Fonts and icons already follow Plasma through GTK's settings. The reader and composer (the native mail renderer) are not themed from the palette. No Kvantum or Breeze widget style: the controls stay libadwaita's. |

## Tiling profile and Omarchy theme (22 November 2026)

The app targets GNOME on Wayland, and the same binary runs on tiling compositors (Hyprland, Sway, Niri, river, i3) and on Omarchy, an Arch and Hyprland desktop that themes the whole system from one palette. On those desktops the compositor owns window placement, size and closing, and GNOME's window chrome looks out of place.

| Topic | Decision |
| --- | --- |
| Detection | `Wino.Platform.Linux` reads only environment variables and state files: `XDG_CURRENT_DESKTOP` (split on `:`) naming Hyprland, sway, niri, river or i3, or `HYPRLAND_INSTANCE_SIGNATURE`, `SWAYSOCK`, `NIRI_SOCKET`, means Tiling; `$XDG_STATE_HOME/omarchy/current/theme` (or `~/.config/omarchy/current/theme`) means Omarchy. No compositor IPC and no D-Bus. |
| Window style setting | Settings › Personalization › Window style: Automatic (the detected style), Standard, Tiling. Stored under the head-local key `LinuxWindowStyle`; the first window reads it from `preferences.json` before the services start. |
| Window buttons | Hidden for every window at once through the GTK setting `gtk-decoration-layout` (`:`) in the Tiling style, and reset to the desktop's value in Standard. No view adds or removes window buttons itself. Windows close through the compositor. `Adw.Dialog` sheets (About, the folder picker, the message source) were expected to lose their close button too; libadwaita 1.10 keeps it in dialogs, and Escape closes them as before. A dialog must never depend on its header close button alone. |
| Flat look | The Tiling style adds one block to the theme stylesheet: window corners and shadows off, 2 to 4 px control and card radii, thin outlines instead of shadows on cards, boxed lists and popovers. Pills (999 px) stay round. It is part of the one theme provider, not a CSS class on windows, so it covers every window, dialog and popover and switches live. |
| Omarchy palette | Applied only when all hold: Omarchy is detected, Follow the Omarchy theme is on (Settings › Personalization, default on, key `LinuxFollowOmarchyTheme`), the Default Wino theme is selected, no theme-editor preview is shown, and the palette's mode (`mode` in `colors.toml`, or `light.mode`) equals the applied light or dark. Otherwise the app looks exactly as without it. An accent picked in Wino wins over the palette's accent. |
| Palette mapping | Window, view and header bar ← `background`; every foreground ← `foreground`; sidebars ← `dark_background`; cards, popovers and dialogs ← `lighter_background` (else 6 % foreground over background); accent ← `accent`; destructive and error ← `red` (else `color1`), success ← `green` (`color2`), warning ← `yellow` (`color3`). `selection` and `muted` are not mapped. The colours replace libadwaita's named colours in both spellings; `ThemeCss` is the only place that redefines them. |
| Live changes | The theme follows Omarchy without a restart: file monitors on Omarchy's `current` folder (the theme folder is replaced on every switch) and on the theme folder itself, settled for 250 ms. Omarchy flips the desktop's colour scheme itself; the app follows it as on GNOME. |
| Window identity | The program name is the application id, so every window, also Settings and the embedded sign-in browser (not added to the application on purpose), reports the Wayland app id `app.winomail.Mail` for compositor rules. |
| Small tiles | Minimum sizes stay as on GNOME (420 × 420 shell, 360 × 400 Settings, 360 × 240 secondary windows). Content must survive a 460 × 490 tile: below 620 sp the Welcome and account setup footers put their links on a line of their own, and rows of action buttons (setup notices, the Wino Intelligence offer, certificate actions) are `Adw.WrapBox`es that wrap instead of widening the page. These breakpoints only trigger below widths that clipped before, so GNOME layouts are unchanged. |
| Out of scope | The reader and composer (the native mail renderer) are not themed from the palette. |

## Keyboard-first navigation (22 November 2026)

The owner asked that shortcuts cover the most used actions and that the UI is easier to navigate with the keyboard. Omarchy and Hyprland users drive everything from the keyboard, and Super with any key belongs to the compositor, so no Wino key uses Super. The same keys stay correct on GNOME.

| Topic | Decision |
| --- | --- |
| One table | Every fixed key is a row of `LinuxKeymap`: registration, the router, the shortcuts overview, tooltips, menu hints and the recorder's conflict check read it. The configurable shortcuts stay in the shared service and Settings. |
| Two kinds of fixed key | Global keys are application accelerators. Keys that depend on the focus (F6, Escape, Alt+Down, Ctrl+J, Ctrl+P, zoom, Ctrl+T, Alt+1 to 5, Ctrl+D, Ctrl+Shift+A) are matched by the window's router after the configurable shortcuts, because accelerators also fire inside dialogs, popovers and entries. A key that does not apply passes on to the focused widget. |
| Window guard | The shell's actions act only while the main window is active, so F9, F5, Ctrl+1 to 4 or Alt+Left in a pop-out or in Settings leave the shell alone. Ctrl+F opens the find bar of the active pop-out; F1 shows the overview over the active window; Ctrl+W closes the active window through its own close request (a visible dialog first). |
| Panes | F6 and Shift+F6 cycle the visible panes: sidebar, content, detail (reader, composer, contact detail, task drawer), trailing panel. The stacked layout offers only the page it shows. While the keyboard moves focus, the pane that holds it gets a thin inner accent line; a click removes it. |
| Escape, Enter, Right | Escape steps from the detail, the trailing panel, an overlay sidebar or the search entry back to the content; a trailing panel that floats over the content closes, and its header button takes the focus. In the list it clears the selection as before. Enter on a list row, and Right on a mail row that is not a collapsed conversation, move into the detail once it shows. Enter on a sidebar row moves to the content. |
| Focus never lost | Removing or hiding the focused widget (a sent composer, the reader between messages) put the focus nowhere or on the split; the shell gives it back to the pane that had it. A page change focuses the new content unless the user is in the sidebar list or the header. |
| Next and previous | Alt+Down and Alt+Up move through messages, contacts, tasks and calendar periods; with the reader focused the focus stays in the reader. |
| Reader | The reader's body counts as text input only for Ctrl+A, Ctrl+C and Ctrl+Insert, so Delete, Ctrl+U and the single keys work while reading. Zoom is per reader window and not stored. |
| Single keys | Gmail-style letters for Mail only, acting with the focus in the message list or the reader, never in an entry, the composer or the sidebar (whose type-ahead keeps the letters). A head-local setting (Settings › Keyboard shortcuts), on by default with the Tiling window style and off elsewhere; the user's choice wins. No chords. |
| Forward | Seeded once as the configurable Mail shortcut Ctrl+L, so Settings and the menu hints show it; Reset to defaults seeds it again. |
| Shift+Delete | Runs the mode's Delete shortcut with Shift held; the request coordinator makes it a permanent delete after its confirmation. |
| Dialogs | Alert responses and form dialog buttons get unique Alt+letter mnemonics; Escape and the default response were already right. |
| Left out | A command palette, Go to Inbox, save and discard draft keys, a contact edit key, next and previous in pop-outs. |

| Key | Action | Where |
| --- | --- | --- |
| F6, Shift+F6 | Next and previous pane | Main window, all modes, also from text fields |
| F9 | Show or hide the sidebar and focus it, or the content | Main window |
| Escape | Back to the list (detail, trailing panel, overlay sidebar, search); close a floating trailing panel; clear the selection in the list | Main window |
| Enter, Right | Open the selected item into the reader, composer, contact detail or task drawer | Lists |
| Alt+Down, Alt+Up | Next and previous message, contact, task or calendar period | Main window |
| Alt+Left | Back | Main window |
| Ctrl+1 to Ctrl+4 | Mail, Calendar, People, To Do | Main window |
| F5 | Synchronize | Main window |
| Ctrl+F | Search, or find in the active pop-out | Main window and pop-outs |
| F1, Ctrl+? | Keyboard shortcuts overview | Main window and pop-outs |
| Ctrl+comma | Settings | Main window and pop-outs |
| Ctrl+W | Close the active window (its dialog first) | Main window and pop-outs |
| Ctrl+Q | Quit | Main window and pop-outs |
| Ctrl+N, Ctrl+R, Ctrl+Shift+R, Ctrl+L | New mail, reply, reply all, forward (configurable) | Mail |
| Ctrl+U, Ctrl+Shift+G, Ctrl+Shift+A, Ctrl+Shift+V, Ctrl+Shift+T | Read or unread, flag, archive, move, create task (configurable) | Mail |
| Delete, Shift+Delete | Delete, delete permanently | Mail |
| Ctrl+Enter | Send (configurable) | Composer |
| Ctrl+J | Junk or not junk | Mail list and reader |
| Ctrl+O | Pop out the reader or the docked composer | Mail |
| Ctrl+P | Print the message | Reader, also popped out |
| Ctrl+plus or Ctrl+equal, Ctrl+minus, Ctrl+0 | Zoom in, zoom out, reset zoom | Reader, also popped out |
| Ctrl+Shift+A | Attach files | Focus in the composer, also popped out |
| Ctrl+T | Today | Calendar |
| Alt+1 to Alt+5 | Day, Week, Work week, Month, Year | Calendar |
| Ctrl+D | Complete the selected tasks | To Do |
| Ctrl+Alt+P, Ctrl+Alt+A | Ask Wino Assistant by voice, by typing (a second press sends or closes the bubble) | Every Wino window while Wino Assistant runs |
| j, k | Next and previous message | Mail, single keys on |
| r, a, f | Reply, reply all, forward | Mail, single keys on |
| e, #, u, s, v | Archive, delete, read or unread, flag, move | Mail, single keys on |
| /, ? | Search, shortcuts overview | Mail, single keys on |

The Settings window is not an application window: it keeps its own Ctrl+W and Escape, and the application keys do not reach it. The overview also lists keys GTK widgets handle themselves: Ctrl+A and Ctrl+Z in the list, Left and Right on conversations and calendar periods, Menu and Shift+F10, F10, and Ctrl+B, Ctrl+I, Ctrl+U, Ctrl+K, Ctrl+F and Ctrl+H in the composer.

## Wino Assistant (6 December 2026)

- **Own window.** The bubble is a small undecorated, non-resizable top-level window with a transparent background (`LinuxVoiceBubbleHost`), sized by the bubble's content and transient for the main window while it is shown. It is not a popover or an overlay of the main window, because the assistant opens while Wino is in the background. The window belongs to the application, so it carries the app id `app.winomail.Mail`; tiling compositors float it as a fixed-size transient window.
- **No position.** Wayland lets no client place a window, so the compositor decides where the bubble opens and Settings has no "Bubble position" row.
- **Portal-owned keys.** The system-wide shortcuts go through `org.freedesktop.portal.GlobalShortcuts`: Wino proposes Ctrl+Alt+P (voice) and Ctrl+Alt+A (typing) once, and the desktop owns the keys from then on. There is no shortcut recorder; Settings shows the desktop's description of the keys, a switch per shortcut (an activation of a switched-off shortcut is dropped) and "Change in system settings" when the portal can open them. The keys differ from Windows and macOS (Ctrl+Alt+T opens a terminal on GNOME and Ubuntu).
- **In-app fallback.** The same two keys are fixed application keys (`LinuxKeymap`), so they work while a Wino window has the focus on a desktop without the portal; Settings then says so. They act in every Wino window, the bubble included, and only while Wino Assistant runs and voice control is on.
- **Tiling look.** Under the Tiling style the bubble drops its soft shadow for a 1 px outline, like popovers.
