# Jaggermail feature guide

This is the detailed guide to every user-visible feature of Jaggermail as the code has it today: where each feature is
on every platform, its UI labels, what it needs and where its code is. The public website docs in the Wino-Account-Web
repository (`content/docs`) are written from it, so it is the source of truth for what the apps do. For a quick view
of which features exist on which platform, see the matrix in [feature-map.md](feature-map.md).
Any change that adds, moves, renames or removes a user-visible feature updates this guide and the matrix in the same
commit.

Platforms: Windows, macOS, iPhone, iPad, Android, Linux (beta)

Last checked against `main` at `abf1ae3c7` (version 2.2.17). Anything marked `(unverified)` was not confirmed in the code.

## How to read this file

- UI labels are the English strings from `src/Wino.Core.Domain/Translations/en_US/resources.json`.
- "Where" paths start at the platform's Settings entry:
  - **Windows:** "Settings" in the app switcher at the bottom of the navigation pane. The Settings pane has Home, Manage Accounts and Wino Intelligence, then the groups General, Mail, Calendar, People and To Do.
  - **macOS:** app menu > "Settings…" (Cmd+,). This opens a Settings window with the same sidebar. There is no Home page; the window opens on General.
  - **iPhone and iPad:** tap the account picture to open the drawer, then "Settings" at its foot. Settings opens as a sheet with the same sections.
  - **Android:** the "Settings" row at the foot of the drawer (phone), the rail (tablet), or the mode card (wide windows).
  - **Linux:** "Settings" in the app switcher, the header "More" menu, or Ctrl+comma. It opens a separate Settings window with the same sidebar.
- Account settings:
  - **Windows, macOS and Linux:** Settings > Manage Accounts > (account) opens the account page. It has "Edit name, picture and color", an "Apps" section (Mail, Calendar, People, To Do), "Sign-in and servers", "Troubleshooting" and "Remove this account".
  - **iPhone and iPad:** the account page lists its apps as rows (Mail, Calendar, Contacts and To Do); each app opens its own page. There are no account tabs.
  - **Android:** the account page lists its apps as rows (Mail, Calendar, People, To Do); each row opens that app's own page with its switch, source and settings.
- "Settings > Mail > Preferences" means the Preferences page in the Mail group. The Calendar, People and To Do groups each also have a page called "Preferences".
- Settings pages appear only where the platform supports them (`src/Wino.Core.Domain/Models/Settings/SettingsPageAvailability.cs`):

  | Settings page | Windows | macOS | iPhone / iPad | Android | Linux |
  | --- | --- | --- | --- | --- | --- |
  | Companion | yes | yes (menu bar) | no | no | no |
  | Widgets / Live Tiles | yes | no | no | no | no |
  | App lock | yes | no | no | no | yes |
  | Keyboard Shortcuts | yes | yes | iPad only | no | yes |
  | Backup and restore | yes | yes | no | no | yes |
  | Signature and Encryption (S/MIME) | yes | yes | no | no | yes |
  | Wino Assistant | yes | yes | no | no | yes |

- Capability flags per platform are set in:
  - Windows: `src/Wino.Mail.WinUI/CoreUWPContainerSetup.cs`
  - macOS: `src/Wino.Mail.MacOS/Composition.cs`
  - iPhone and iPad: `src/Wino.Platform.iOS/IOSPlatformRegistration.cs`
  - Android: `src/Wino.Platform.Android/AndroidPlatformRegistration.cs`
  - Linux: `src/Wino.Platform.Linux/LinuxPlatformRegistration.cs`

---

## Getting started

### Install
- **What:** Get Wino Mail for your device.
- **Where:**
  - Windows: an MSIX package built from the repository; it does not update itself.
  - macOS: a notarized DMG that updates itself with Sparkle (app menu > "Check for Updates…"). A Mac App Store package is also built, but the website says the store listing is coming soon.
  - iPhone and iPad: App Store (release status unverified).
  - Android: Google Play is the target. Not published yet; the app is tested from local APKs.
  - Linux (beta, amd64 only): `.deb`, an Arch Linux package and a Fedora RPM. The app does not check for updates.
- **Needs:** Nothing. The app is free.
- **Code:** `docs/releases.md`, `docs/releases-linux.md`, `docs/releases-android.md`

### Welcome screen
- **What:** The first screen you see. It shows "Welcome to Wino Mail" and "Get started by adding an account", with links under "Already have a setup? Import from".
- **Where:**
  - Windows, macOS, Linux: the links are "Backup file" and "Other mail clients".
  - iPhone, iPad, Android: "Backup file". The link shows even though these platforms have no Backup and restore page; whether it works there is unverified.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/WelcomePageV2.xaml`, `src/Wino.Mail.ViewModels/WelcomePageV2ViewModel.cs`, `src/Wino.Mail.Linux/Views/Onboarding/WelcomeView.cs`

### Add an account
- **What:** You type your email address. Wino finds the provider and signs you in, then you choose what the account is used for (Mail, Calendar, People, To Do), its name, its color and how much mail to download ("Download mail from the last").
- **Where:**
  - All platforms: Welcome screen > "Get started by adding an account", or Settings > Manage Accounts > "Add Account". On Android the Add Account action is the “+” button in the Manage Accounts app bar.
  - The address-first page ("Where is your mailbox?") has "Choose the provider", "Set up manually" and "Advanced setup".
  - The review step ("Choose what this account is used for") opens with the account name as its headline: a large field with the placeholder "Name this account" and the line "Only you see this name. It tells your accounts apart in Wino.", with the color button beside it. There is no default name. The Continue or "Sign in with …" button stays enabled; pressing it without a name (or with a name another account already has) shakes the field and shows it in red with the reason ("Enter a name for this account." or "An account with the same name already exists.") until the name is changed.
- **Needs:** Nothing. There is no limit on the number of accounts.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountSetupPage.xaml`, `src/Wino.Mail.ViewModels/Data/AccountSetupNavigation.cs`

### Supported providers
- **What:** The kinds of account Wino can connect.
- **Where:** Add account (all platforms). The provider list is under "Choose the provider" / "All providers" / "IMAP / SMTP".
- **Needs:** Depends on the provider:
  - **Outlook / Microsoft 365** (Microsoft sign-in): mail, calendar, contacts and Microsoft To Do. Server categories, Focused Inbox, server-side mail filters and automatic replies. Outlook accounts are never offered read receipts.
  - **Gmail / Google Workspace** (Google sign-in): mail with labels, Google Calendar, Google Contacts and Google Tasks. Google Tasks and contacts sync automatically on a quota window (the exact interval is unverified); manual sync is always allowed. Automatic replies are managed in Gmail itself ("Managed in Gmail").
  - **IMAP / SMTP:** any server. Calendar and contacts come from CalDAV and CardDAV, and To Do from CalDAV, when they are set up.
  - **POP3:** mail only. Account Mail settings have "POP3 downloads" options: "Leave messages on the server", "Remove from the server after", and "Remove from the server when deleted here".
  - **Exchange Server (on-premises), experimental:** setup warns "Exchange Server support is experimental". "Connection method" can be Automatic, MAPI over HTTP, Exchange Web Services (EWS) or Exchange ActiveSync (EAS). Sign-in is by password or the organization's own sign-in page. Mail, calendar, contacts and To Do come from the server, plus server categories, server mail filters and automatic replies (EWS and MAPI).
  - **Local account:** no mail. Calendar, People and To Do are kept on the device only ("Local account setup").
  - **Known IMAP providers** (server settings filled in for you):
    - **Featured:** iCloud (needs an app-specific password; CalDAV and CardDAV are set up too) and Yahoo Mail (app password; CalDAV).
    - **App password required:** AOL, AT&T Mail, Fastmail (also CalDAV and CardDAV), Mail.ru, Zoho Mail (regions: zoho.com, zoho.eu, zoho.in, zoho.com.au).
    - **Normal password:** BT Mail, Infomaniak (also DAV), IONOS (regions: .com, .de, .fr, .es), Libero, mailbox.org (also DAV), Migadu, Orange, Posteo (also DAV), Runbox, Seznam, STRATO.
    - **IMAP must be turned on first in the provider's web settings:** GMX, Mail.com, WEB.DE.
    - **Third-party access must be allowed first:** Comcast / Xfinity.
    - **Authorization code required:** NetEase 163 Mail, QQ Mail.
    - **Separate email password required:** T-Online.
    - **Needs the local Proton Mail Bridge:** Proton Mail.
    - **Yandex Mail:** sign in with Yandex (OAuth) or an app password (also CalDAV and CardDAV).
  - On iPhone and iPad, providers whose sign-in needs a loopback redirect are not offered (`OAuthLoopbackRedirect: false`). Which providers this hides is unverified.
- **Code:** `src/Wino.Services/Configuration/known-imap-providers.json`, `src/Wino.Core.Domain/Models/Accounts/MailProviderTraits.cs`, `src/Wino.Providers.*/Providers/*Provider.cs`

### Import from other mail apps
- **What:** Reads the account list of another mail app and sets up each account you pick through the normal setup page. Passwords and tokens are not imported.
- **Where:**
  - Windows: Welcome > "Other mail clients", or Settings > Manage Accounts > "Import from other mail clients". Reads Thunderbird, Outlook (classic) and the new Outlook.
  - macOS: same two entry points. Reads Thunderbird only.
  - Linux: same two entry points. Reads Thunderbird, Evolution and GNOME Online Accounts.
  - iPhone, iPad, Android: not available.
- **Needs:** The other app must be installed on the same computer.
- **Code:** `src/Wino.Core/Services/MailClientImport/MailClientAccountImportService.cs`, `src/Wino.Mail.WinUI/Dialogs/MailClientImportDialog.xaml`

### Restore a backup
- **What:** Restores your accounts and settings from an encrypted backup file.
- **Where:** All platforms: Welcome screen > "Backup file". Windows, macOS and Linux also have Settings > General > Backup and restore.
- **Needs:** The backup file and its passphrase.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/BackupRestorePage.xaml`

---

## Accounts

### Manage Accounts
- **What:** The list of your accounts and account groups. Buttons: "Add Account", "Reorder Accounts", "Create account group", "Import from other mail clients".
- **Where:** All platforms: Settings > Manage Accounts (Import is not on iPhone, iPad or Android).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountManagementPage.xaml`, `src/Wino.Mail.MacOS/Views/Settings/ManageAccountsPageViewController.cs`, `src/Wino.Mail.Android/Views/Settings/Accounts/ManageAccountsPageFragment.cs`

### Account name, picture and color
- **What:** Rename the account, change, refresh or remove its profile picture, and pick an "Account color".
- **Where:**
  - Windows, macOS, Linux: Settings > Manage Accounts > (account) > "Edit name, picture and color". On Windows and macOS the "Account color" card shows the current color (or "No color") and opens a grid of colors with "Reset" and "Cancel".
  - iPhone, iPad: Account details; the picture is a detail page, and the name and color are rows at the top.
  - Android: Account details > General. iPhone, iPad and Android pick the account color from a grid of colors with "Reset" right on that page.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountHubPage.xaml`

### Apps used by an account
- **What:** Turn Mail, Calendar, People and To Do on or off for each account.
- **Where:**
  - Windows, macOS, Linux: Settings > Manage Accounts > (account) > "Apps".
  - iPhone, iPad: Account details > Apps. Mail, Calendar, Contacts and To Do each open their own page with a main switch; there are no account tabs on iPhone and iPad.
  - Android: Account details.
- **Needs:** The provider must offer that app (see Supported providers).
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountHubPage.xaml`

### Sign-in and servers
- **What:** Shows the connection state. Here you can "Sign in again", update the password, and edit the server settings (IMAP, SMTP, CalDAV, CardDAV, Exchange "Connection method").
- **Where:**
  - Windows, macOS, Linux: (account) > "Sign-in and servers".
  - iPhone, iPad: Account details > "Server settings" (IMAP and CalDAV settings; Exchange connection and sign-in rows).
  - Android: Account details. IMAP accounts have "Open settings" there; Exchange accounts have password and sign-in rows. This folding-in is inferred and unverified.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountSignInPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/ImapCalDavSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/ExchangeSettingsPage.xaml`

### Fix sign-in
- **What:** An account that needs you to sign in again shows "Fix sign-in" on its page, plus an item in the navigation pane.
- **Where:** All platforms: the account page and the navigation pane.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.ViewModels/MenuItems/FixAccountIssuesMenuItem.cs`

### Remove an account
- **What:** Removes the account and its data from this device.
- **Where:**
  - Windows, macOS, Linux: (account) > "Remove this account".
  - iPhone, iPad, Android: Account details > "Delete this account".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountHubPage.xaml`

### Account groups
- **What:** Group several accounts under one name, icon and color. With "Combine folders" on, the group becomes one inbox whose Inbox, Sent, Drafts and other common folders are merged (this used to be called linked inboxes). Icons include Billing, Bank, Shipping, Newsletter, Code, Flag, Attachment, Calendar, Chat and Alerts besides the earlier ones.
- **Where:** All platforms: Settings > Manage Accounts > "Create account group", or select a group > "Edit account group". Android picks the icon on its own page, colors are discs, and it reorders group members with Move up and Move down.
- **Needs:** At least 2 accounts.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountGroupDetailsPage.xaml`, `src/Wino.Mail.ViewModels/MenuItems/AccountGroupMenuItem.cs`

### Reorder accounts
- **What:** Change the order of accounts in the navigation pane.
- **Where:** All platforms: Settings > Manage Accounts > "Reorder Accounts".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Dialogs/AccountReorderDialog.xaml`

### Protocol diagnostics (per account)
- **What:** Record the account's server traffic, then "Export protocol logs" ("Save archive") to share with support.
- **Where:**
  - Windows, macOS, Linux: (account) > "Troubleshooting".
  - iPhone, iPad, Android: Account details ("Protocol diagnostics").
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountTroubleshootingPage.xaml`

---

## Mail

### Mail synchronization
- **What:** Wino syncs mail on a schedule and when you refresh. IMAP accounts also listen with IDLE, and Exchange accounts with server notifications, so their new mail arrives at once.
  - Settings > Mail > Preferences > "Email sync interval" sets the schedule on Windows, macOS and Linux. On iPhone, iPad and Android the system decides when the app runs, and the intervals are fixed.
  - Windows, macOS and Linux synchronize at once when the computer wakes up or the network comes back or changes.
  - Android has no Sync button; pull to refresh.
  - Per account, "Mail synchronization period" can be widened later; "Downloading older mail…" shows while it works.
- **Where:**
  - Settings > Mail > Preferences.
  - The account's Mail page > "Initial synchronization".
- **Needs:** Widening the period works for Outlook, Gmail and IMAP.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MailPreferencesPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

### Folders
- **What:** The account's folders in the navigation pane. With Personalization > "Folder navigation" set to "All accounts as a tree", every account (and every account group) expands to show its folders in one list; a click on an account only expands or collapses it, and the expanded accounts are remembered on this device. Right-click (or long-press) a folder for: "Pin" / "Unpin", "Rename", "Delete", "Create sub folder", "Empty this folder", "Mark all as read", and "Don't sync this folder".
- **Where:**
  - Windows, macOS, Linux: right-click a folder in the navigation pane.
  - Windows: Shift+F10 or the Menu key on the focused folder. The menu lists only the operations available for that folder.
  - iPhone, iPad: the folder menu in the drawer (Mailboxes). In the tree a tap on an account expands or collapses it.
  - Android: long-press in the drawer (unverified which items show).
- **Needs:** Renaming and deleting work only on folders that are not system folders.
- **Code:** `src/Wino.Services/ContextMenuItemService.cs`, `src/Wino.Mail.ViewModels/MenuItems/FolderMenuItem.cs`

### Move folders by drag
- **What:** Drag a folder in the navigation pane onto another folder of the same account to make it a subfolder there; its mail and its own subfolders move with it. Drop it on the account's row to move it to the top level. The folder under the pointer is highlighted when the drop is allowed, and the drag shows "Move to (folder)"; a row that cannot take the drop is not highlighted. Holding the drag over a collapsed folder or account expands it, and holding it near the top or bottom edge scrolls the list. The same highlight, expanding and scrolling apply when messages are dragged onto folders. The folder list changes after the server confirms the move.
- **Where:**
  - Windows: drag a folder row in the navigation pane with the mouse or pen.
  - macOS: drag a folder row in the sidebar with the mouse or trackpad.
  - Linux: drag a folder row in the sidebar with the mouse; the drag card shows "Move to (folder)" or "Can't move here".
- **Needs:** System folders (Inbox, Sent, Drafts and the like) cannot be dragged and cannot receive a folder. Folders move only inside their own mailbox. Outlook, Gmail (labels are renamed), IMAP and Exchange accounts; not POP3.
- **Code:** `src/Wino.Core.Domain/Models/Folders/FolderMoveRules.cs`, `src/Wino.Mail.ViewModels/MailAppShellViewModel.FolderMove.cs`, `src/Wino.Core/Requests/Folder/MoveFolderRequest.cs`, `src/Wino.Mail.WinUI/Styles/ShellMenu/ShellMenuTemplates.xaml.cs`, `src/Wino.Mail.WinUI/Styles/ShellMenu/ShellDropFeedback.cs`, `src/Wino.Mail.MacOS/Views/Shell/ShellSidebarViewController.FolderDrag.cs`, `src/Wino.Mail.MacOS/Views/Shell/ShellSidebarViewController.Drop.cs`, `src/Wino.Mail.Linux/Views/Shell/ShellSidebarView.FolderDrag.cs`, `src/Wino.Mail.Linux/Views/Shell/FolderDragPayload.cs`

### Pinned folders
- **What:** Pinned folders appear at the top of the account in the navigation pane.
- **Where:** All platforms: folder menu > "Pin". You can also manage them in the account's Mail page > "Customize folder list".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/FolderCustomizationPage.xaml`

### Customize folder list and system folders
- **What:** "Customize folder list" lets you rename, hide and reorder folders. "Configure System Folders" maps Sent, Drafts, Junk, Trash and Archive. "Synchronize" chooses which folders sync.
- **Where:**
  - Windows, macOS, Linux: (account) > Mail > "Folders and organization".
  - iPhone, iPad: Account details > Mail > Folders > "Folder list". Edit turns on the reorder handles; swipe a folder to hide or pin it; press and hold a folder to rename it.
  - Android: Account details > Mail.
- **Needs:** Gmail shows its category tabs as "Categories".
  - Folder color: on Windows, macOS and Linux the "Folder color" button on a folder in "Customize folder list", on iPhone and iPad press and hold a folder in "Folder list" > "Folder color", on Android the palette button on a folder in "Customize folder list". It opens a grid of colors with "Reset" and "Cancel"; the color is kept on this device and drawn behind the folder name in that list and in the folder list (sidebar, Mailboxes drawer, navigation drawer or folder pane). Gmail labels and shared mailbox levels can't get one; Gmail labels keep the colors set on the server.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/FolderCustomizationPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

### Folders to synchronize
- **What:** "Folders to synchronize" chooses "Only system folders" or "All folders" for an account, and folders the server creates later follow it. Changing it resets the "Synchronize" choices of the account's own folders; containers, shared mailboxes and shared IMAP folders keep theirs.
- **Where:** Windows and Linux: (account) > Mail > "Folders and organization" > "Folder Configuration", a drop-down. macOS: Settings > (account) > Mail > "Folder Configuration", a pop-up on the "Folders to synchronize" row. iPhone and iPad: Settings > (account) > Mail > "Folders", the "Folders to synchronize" row at the top. Android: (account) > Mail, the "Folders to synchronize" row above "Synchronize"; it opens a choice dialog.
- **Needs:** Not for POP3, which only downloads the Inbox. Until it is changed, IMAP accounts use "Only system folders" and Outlook, Gmail and Exchange accounts "All folders". Gmail synchronizes changes for the whole mailbox, so on Gmail the choice mainly decides which folders the first download covers. On IMAP, mail that a server rule files into a synchronized folder arrives live when the server supports NOTIFY, otherwise at the next mail interval; on Outlook it arrives at the next mail interval. Refreshing any folder checks the others too.
- **Code:** `src/Wino.Core.Domain/Extensions/FolderSynchronizationModeExtensions.cs`, `FolderService.InsertFolderAsync` and `ApplyFolderSynchronizationModeAsync` in `src/Wino.Services/FolderService.cs`, `src/Wino.Mail.ViewModels/AccountSettings/AccountMailSettingsPageViewModel.cs`, `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`, `src/Wino.Mail.MacOS/Views/Settings/AccountPages/AccountMailPageViewController.cs`, `src/Wino.Mail.UIKit/Views/Settings/AccountDetailsPageViewController.cs`, `src/Wino.Mail.Android/Views/Settings/Accounts/AccountMailPageFragment.cs`, `src/Wino.Mail.Linux/Views/Settings/Accounts/AccountMailSettingsPage.cs`

### Virtual folders
- **What:** A virtual folder shows mail from the folders you choose that matches your conditions. Nothing is moved or copied, and nothing changes on the server. Every platform.
  - Sources: "All accounts" or chosen accounts (a wrapping set of account tiles with avatar, name and address, "All accounts" first), and the Inbox, Sent, Archive, "All folders", "Folders named…" (exact name, upper and lower case ignored, optionally with subfolders; a "?" button lists the folders found) or "Pick folders…". "Include Junk, Deleted and Drafts" is off by default.
  - Conditions: "Match" "All conditions" or "Any condition", with the mail filter fields plus unread, flagged and received (Today, Last 7, 30 or 90 days, This year). No conditions shows all mail in the sources.
  - "Start from" offers All inboxes, All unread, Flagged everywhere, From a person, Combine folders by name and Recent attachments.
  - "Icon and colors" picks one of the account group icons and an optional text and background color, each with its own "Reset".
  - In the folder list virtual folders sit above More (one account at a time) or above the accounts (tree), in one shared order. Right-click one for Edit, Move up, Move down, "Show in this account's folder list", "Move back" and "Hide in this account". Mail cannot be dropped on a virtual folder.
  - Opening one lists its mail like any folder, with no strip above it. Rows carry their account and real folder. Synchronize syncs the source folders. Search looks only in its results on this device. A message that stops matching stays until you leave the folder. A deleted or renamed picked folder shows "A source folder is missing.".
  - The unread count on a virtual folder never counts toward the taskbar badge, tiles or notifications.
- **Where:**
  - Windows: Settings > Mail > "Virtual folders" (list, reorder, "New virtual folder"); (account) > Mail > "Folders and organization" > "Customize folder list" has a "Virtual folders" section between Pinned and More, where the pin places a folder in that account's list. Every row there also has Move up and Move down, and Alt+Up and Alt+Down move the focused row.
  - macOS: Settings > Mail > "Virtual folders" (list with Move up and Move down, "New virtual folder"); (account) > "Customize folder list" has the same "Virtual folders" section, and every row there has Move up and Move down. Right-click a virtual folder in the sidebar for its actions.
  - Linux: Settings > Mail > "Virtual folders" (list with drag, Move up, Move down, Edit and Delete, "New virtual folder"); (account) > Mail > "Folders and organization" > "Customize folder list" has the "Virtual folders" section between Pinned and More, with the same row actions as on Windows. Right-click a virtual folder in the sidebar for its menu.
  - Android: Settings > Mail > "Virtual folders" (list with Move up, Move down, Edit and Delete; "New virtual folder" in the app bar); (account) > Mail > "Folder list" has the "Virtual folders" section between Pinned and More, and every row's reorder button offers Move up and Move down. Long-press a virtual folder in the drawer for its actions.
  - iPhone, iPad: Settings > Mail > "Virtual folders" ("+" or "New virtual folder"; tap a folder to edit it, press and hold for Move up, Move down, Edit and Delete, Edit to drag). The editor's "Which folders match" row lists what "Folders named…" finds. In Mailboxes press and hold a virtual folder for its menu. Account details > Mail > Folders > "Folder list" has a "Virtual folders" section between Pinned and More; press and hold a row for Move up, Move down, "Show in this account's folder list", "Move back", "Hide in this account" and "Edit virtual folder" (every real folder row also has Move up and Move down).
- **Needs:** Only mail already synchronized to this device is searched.
- **Code:** `src/Wino.Services/VirtualFolderService.cs`, `src/Wino.Core.Domain/Presentation/VirtualFolderConditions.cs`, `src/Wino.Mail.ViewModels/VirtualFolderEditorPageViewModel.cs`, `src/Wino.Mail.WinUI/Views/Settings/VirtualFoldersPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/VirtualFolderEditorPage.xaml`, `src/Wino.Mail.Linux/Views/Settings/VirtualFoldersPage.cs`, `src/Wino.Mail.Linux/Views/Settings/VirtualFolderEditorPage.cs`, `src/Wino.Mail.Linux/Views/Mail/MailListView.VirtualFolders.cs`, `src/Wino.Mail.Android/Views/Settings/GeneralAndMail/VirtualFolderEditorPageFragment.cs`


### Message list
- **What:** The list of conversations in a folder. You can:
  - Select several ("Select Multiple", "Select all messages").
  - Use "Filter messages" and "Undo".
  - Sort "by date", "by name" or "flagged first" (in "Filter messages" on Windows). "flagged first" shows flagged conversations in a "Flagged" group under the pinned ones, then the rest by date; flagging or unflagging a message moves it. The "Flagged" filter still shows only flagged mail.
  - Drag messages onto folders (Windows, macOS, Linux).
  - Resize the list (Windows: "Resize message list").
  - Open the date jump list (Windows).
  - See where a message of an expanded conversation lives: a message from another folder (Sent, Archive, Deleted) shows that folder's name next to its time (all platforms).
  - See the state of a conversation at a glance: a conversation you answered, where your newest reply is newer than the other party's newest mail, shows a reply badge, and a message you forwarded from this device shows a forward badge. The forward badge stays on the device. With threading off, rows show their own forward badge and no answered badge. Windows shows the forward badge; its answered badge is not implemented yet.
- **Where:** All platforms: Mail.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailListPage.xaml`, `src/Wino.Mail.ViewModels/MailListPageViewModel.cs`, `src/Wino.Mail.ViewModels/Collections/MailRowPresentation.cs`

### Message list settings
- **What:** These are all on the Message List page:
  - Mail density ("Mail Spacing": Compact, Medium, Spacious).
  - "Show Sender Avatars", with "Gravatar" and "Domain icons (Favicons)", and "Clear cached avatars". Senders with a verified brand logo show it instead ([Brand logos (BIMI)](#brand-logos-bimi)).
  - "Show Preview Text" and "Clock format".
  - "Show account name in combined account groups".
  - "Hover Actions" (left, center, right).
  - "Swipe Actions" ("Left Swipe", "Right Swipe").
  - "Show group headers" and "Date grouping type". With group headers off, each message shows its date instead of only the time on Windows: the time for today, the weekday within the last week, then the date. macOS, iOS, Android and Linux always show it this way. With group headers on, a message of an expanded conversation from an earlier day than its header shows that date before the time (Windows).
  - "Enable conversation threading" and "Thread item sorting".
  - "Other inbox notice".
  - "Mark as read when moved to Trash".
  - "Configure for" sets quick actions per account; "Use All accounts actions" uses the shared set.
- **Where:**
  - All platforms: Settings > Mail > Message List.
  - Hover actions are on Windows, macOS and Linux only. Density is on every platform, including iPhone, iPad and Android, where a phone that never chose a density starts at Medium.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MessageListPage.xaml`, `src/Wino.Mail.ViewModels/MessageListPageViewModel.cs`

### Brand logos (BIMI)
- **What:** A sender that publishes a BIMI logo shows it as its picture in the message list, the reader header and new-mail notifications, in place of Gravatar or the favicon. An account or contact picture still comes first. The logo shows only for a message that passed DMARC: the provider's verdict for Gmail and Outlook accounts, otherwise Wino's own DKIM check of the message's MIME on the device. A row whose MIME is not on the device keeps Gravatar or the favicon. No mark certificate is required.
- **Where:** All platforms: follows "Show Sender Avatars" in Settings > Mail > Message List; "Clear cached avatars" also clears the logos and their checks.
- **Needs:** "Show Sender Avatars" on, and the domain enforcing DMARC (quarantine or reject) with a valid SVG Tiny PS logo. Domain checks are cached for a day.
- **Code:** `src/Wino.Services/BrandIndicators/BrandIndicatorService.cs`, `src/Wino.Mail.Rendering/EngineVectorLogoRasterizer.cs`, `controls/Wino.Mail.Controls.WinUI/ContactPicture/WinoContactPicture.cs`, `src/Wino.Mail.ViewModels/Data/SenderPictureMessages.cs`

### Mail actions (context menu)
- **What:** The right-click menu holds these actions:
  - "Retry upload" (local drafts only).
  - "Reply", "Reply all", "Forward".
  - "Archive" / "Unarchive", "Delete".
  - "Move".
  - "Create" > "Task" / "Event".
  - "Set flag" / "Clear flag", "Mark as read" / "Mark as unread".
  - "Snooze", "Ignore conversation", "Block sender".
  - "Remind me if no reply" / "Cancel reminder" (your own sent messages).
  - "Move to Junk" / "Mark as Not Junk".
  - "Move to Focused" / "Move to Other", "Always Move to Focused" / "Always Move to Other".
  - "Pin" / "Unpin", "Category".
  - Expand or collapse the thread.
- **Where:**
  - Windows, macOS, Linux: right-click a message, or use the toolbar.
  - Windows: Shift+F10 or the Menu key on the focused message.
  - iPhone, iPad: long-press enters edit mode. The toolbar has Archive, Delete, Move, Flag and Read; "More" holds the rest. Swipe "More" opens an action sheet.
  - Android: long-press starts multi-select, with a toolbar and a More menu.
  - Focused/Other moves are hidden on Linux.
  - Assigning a category from the list on Android is unverified.
- **Needs:** Focused/Other needs Outlook.
- **Code:** `src/Wino.Services/ContextMenuItemService.cs`, `src/Wino.Core.Domain/Enums/MailOperation.cs`

### Swipe and hover actions
- **What:** Swipe a message, or hover over it, to run the action you chose for that side.
- **Where:**
  - Swipe: all platforms. Android defaults to Archive on the leading side and Delete on the trailing side.
  - Hover: Windows, macOS, Linux.
  - Both are set in Settings > Mail > Message List.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Controls/WinoSwipeControlItems.cs`, `controls/Wino.Mail.Controls.Android/MailList/WinoMailSwipeHelper.cs`

### Snooze
- **What:** Hide a conversation until a time you choose ("Snooze until", e.g. "This weekend" or a custom date and time). It comes back at the top of the folder in a "Back from snooze" group. While waiting, snoozed conversations are in the Snoozed folder ("Nothing is snoozed" when empty). Use "Unsnooze" to bring one back early.
- **Where:**
  - Windows, macOS, Linux: context menu > "Snooze", or the open message's More menu.
  - iPhone, iPad, Android: the list's More actions and the reader's More menu.
- **Needs:** Snooze is stored on this device only. It is not synced to the server or to other devices.
- **Code:** `src/Wino.Services/MailSnoozeService.cs`, `src/Wino.Core.Domain/Entities/Mail/MailSnooze.cs`, `src/Wino.Mail.WinUI/Dialogs/SnoozeMailDialog.xaml`

### Follow-up reminder
- **What:** "Remind me if no reply" on a message you sent ("In 1 day", "In 3 days", "In 1 week" or a picked date and time). The row shows "Reminder if no reply by …". When someone else replies, the reminder goes away. If nobody replied by then, the conversation comes back at the top of the Inbox in the "Back from snooze" group with "No reply yet", and a "No reply yet" notification shows while Wino runs. A reminder fires only after the account synchronized since Wino started, so a reply that is not downloaded yet is not missed. "Cancel reminder" removes it; deleting the message or moving it to Junk does too. Setting one on a message someone already replied to says "No reminder needed".
- **Where:**
  - Windows, macOS: context menu or the open message's More menu > "Remind me if no reply"; in the composer, the "Remind me" option (works with "Send" and "Send later"). On macOS it is in the composer toolbar's Options tab.
  - iPhone, iPad, Android: the list's More actions and the reader's More menu > "Remind me if no reply"; in the composer, More > "Remind me".
  - Linux: context menu or the open message's More menu > "Remind me if no reply"; in the composer, "Remind me" in the toolbar's Options tab (works with "Send" and "Send later"). The "No reply yet" notification shows while Wino runs.
- **Needs:** Stored on this device only. Not synced to the server or to other devices. Auto-replies count as replies.
- **Code:** `src/Wino.Services/MailFollowUpService.cs`, `src/Wino.Core.Domain/Entities/Mail/MailFollowUpReminder.cs`, `src/Wino.Mail.ViewModels/ComposePageViewModel.FollowUp.cs`

### Ignore conversation
- **What:** Archives the conversation and keeps later replies out of the Inbox. "Stop ignoring" undoes it.
- **Where:** All platforms: context menu, or the open message's More menu > "Ignore conversation".
- **Needs:** The conversation must have a thread. Ignoring runs while Wino syncs (Outlook, Gmail, IMAP). Whether Exchange supports it is unverified.
- **Code:** `src/Wino.Services/ContextMenuItemService.cs`, `src/Wino.Core.Domain/Models/Accounts/MailProviderTraits.cs` (`RunsLocalMailRules`)

### Block sender
- **What:** "Block {sender}?" moves new mail from that sender to Junk when it arrives. You can also move their existing Inbox mail. "Unblock sender" reverses it, and blocks show as "Blocked sender: …" mail filters.
- **Where:** All platforms: context menu, or the open message's More menu > "Block sender". On Linux it is in the message menu.
- **Needs:** On Outlook and Exchange the block "Runs on your mail server, also when Wino is closed". Elsewhere it "Runs while Wino syncs this account".
- **Code:** `src/Wino.Mail.WinUI/Dialogs/BlockSenderDialog.xaml`, `src/Wino.Mail.Linux/Views/Dialogs/BlockSenderDialog.cs`

### Focused Inbox
- **What:** Splits the Inbox into Focused and Other. Messages can be moved between the two, and you can always move a sender's mail to one of them.
- **Where:**
  - Turn it on: (account) > Mail > "Focused Inbox" (Account details on mobile).
  - Switch views: the Focused/Other switch above the list.
- **Needs:** Outlook only.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

### Search
- **What:** Search mail. Options:
  - Scope: "Current folder", "Subfolders", "All folders".
  - "Filters": "From", "Subject", "Keywords", "Date", "Read status", "Has attachments", "Flagged".
  - Local search first, then online search on the server on request ("Try online search.").
- **Where:**
  - Windows: the search box above the message list.
  - macOS: the toolbar search (Opt+Cmd+F), with a filters popover.
  - iPhone, iPad: the list search, with a filter sheet.
  - Android: the docked search bar with chips.
  - Linux: the header search with a scope bar, a filter popover and search history.
- **Needs:** Online search depends on the provider.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailListPage.xaml`, `src/Wino.Mail.MacOS/Views/Mail/MailListSearchFilterPopover.cs`

### Full-content search
- **What:** Always on, with no setting. After an account's first synchronization, Wino downloads the full content of its synchronized mail in the background and indexes it on the device, so the local search finds the words of the whole message, the people in it and attachment names, in any language, and a name finds every address that person uses. Index results come first, best match first; the keyword search then adds what the index does not have. Chips under the search box show the people and words it searched for ("Burak", "invoice"); removing a chip searches again without that part. Gmail-style operators narrow the search, in any language: `from:`, `to:`, `cc:` and `bcc:` take a name or an address (`from:burak`, `to:"Burak Kaan"`, `cc:ayse@example.com`), `has:attachment` keeps mail with attached files, and `filename:` matches attachment names and types (`filename:pdf`). Each operator shows as its own chip ("From: Burak Kaan Köse", "Has attachment", "File: pdf"); the keyword search runs for the other words, with `from:` and `has:attachment` applied as its sender and attachment filters. Unknown keys are searched as plain words. No AI and nothing leaves the device.
  - The download takes one message at a time: Inbox first, then Sent, Archive, the other folders and shared mailboxes last, newest first in each. Junk, deleted mail, drafts and folders that are not synchronized are skipped, and so is mail older than the account's synchronization range or older than content the user deleted on the Storage page. It waits while the account synchronizes or while an opened message is downloading, while the device has no network, and while the account needs attention (for example a new sign-in); it stops when less than 2 GB is free, and slows down on its own when the provider limits it. Messages of every size are downloaded; one the server reports as larger than 10 MB waits until the smaller ones are done. A message that fails is tried again later (after 1 hour, 6 hours, then daily) behind the others. POP3 accounts are left out.
  - Once a day, while nothing downloads, the downloaded content of mail older than three months that was not opened for a week is removed from the device, if the message is already searchable. It stays in search results, and opening it downloads it again. Flagged, pinned and draft mail is kept.
  - There is no button to delete the search data. Deleting downloaded content on the Storage page removes it from the index too; removing an account removes its entries, and removing the last account deletes the search data.
- **Where:**
  - Windows: the mail list search box; the chips appear under it. There is no settings page.
  - macOS: the toolbar search field; the chips appear in the search bar under it. There is no settings page.
  - Linux: the header search; the chips are removable tokens in the search scope bar at the top of the mail list. There is no settings page.
  - Not on iPhone, iPad or Android.
- **Needs:** A finished first synchronization of the account, a network connection for the download, and an account that does not need attention. Online search is not changed.
- **Code:** `src/Wino.Mail.Search`, `src/Wino.Core/Services/MimeBackfillService.cs`, `src/Wino.Core/Services/MimeDownloadFailure.cs`, `src/Wino.Core/Services/MimeDownloadCoordinator.cs`, `src/Wino.Services/MimeBackfillStore.cs`, `src/Wino.Mail.ViewModels/MailListPageViewModel.AdvancedSearch.cs`, `src/Wino.Mail.Linux/Views/Mail/MailListView.AdvancedSearch.cs`, `src/Wino.Mail.MacOS/Views/Mail/MailListPageViewController.Search.cs`

### Desktop search
- **What:** GNOME Shell's overview search shows matching mail under Jaggermail: the subject, the sender and the date of up to five messages, from the full-content search of the device. Choosing one opens it in Jaggermail; the "more results" row opens the mail list with the same words searched in all folders. Junk, deleted mail and drafts are left out, and a query needs at least three characters.
  - On KDE Plasma, KRunner and the launcher's search show the same messages; there is no "more results" row.
- **Where:** Linux on GNOME: type in the Activities overview. GNOME Settings > Search turns Jaggermail's results off or changes their place. Linux on KDE Plasma: KRunner (Alt+Space) or the launcher's search; System Settings > Search > Plasma Search turns them off. Not on the other platforms or desktops.
- **Needs:** Jaggermail running (in a window or in the background), the installed package, and mail whose content is already downloaded (see Full-content search). Nothing is shown while the app is locked.
- **Code:** `src/Wino.Mail.Linux/Infrastructure/LinuxDesktopSearch.cs`, `src/Wino.Platform.Linux/Desktop/GnomeShellSearchProvider.cs`, `src/Wino.Platform.Linux/Desktop/KRunnerSearchProvider.cs`, `branding/jaggermail/linux/app.jaggermail.Mail.search-provider.ini`, `branding/jaggermail/linux/app.jaggermail.Mail.krunner.desktop`

### Reading pane and reader
- **What:** Shows the open message. It includes:
  - Sender and recipients ("You" for mail sent to any of your aliases). Clicking a name opens the person hub (see "Person hub").
  - Attachments, with "Show all attachments" and "Save all attachments". Forwarded messages show as `.eml` attachments; images used inside the message do not. "Save" and "Save all attachments" ask for a folder, or use the folder set in "Save attachments to" (Windows, macOS and Linux); then the attachment menu also has "Save as…" for another folder, and the saved info bar has "Open folder".
  - "Unsubscribe".
  - A Junk banner ("This message is in Junk.").
  - Light or dark message view ("Dark" / "Light").
  - Zoom. The message wraps again to the reading pane at the new size, so text, tables and images stay inside it instead of scrolling sideways. Windows and Linux: Ctrl+plus, Ctrl+minus, Ctrl+mouse wheel, and Ctrl+0 to reset. macOS, and iPad with a keyboard: Cmd+plus and Cmd+minus. A pinch zooms on every platform with a touch screen or trackpad.
  - Pop out into a window: Windows, macOS, Linux, and iPad (iPad unverified).
- **Where:** All platforms: open a message.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`, `src/Wino.Mail.ViewModels/MailRenderingPageViewModel.cs`

### Person hub
- **What:** Everything with one person, gathered when you open it, never while a message is shown. Three tabs:
  - "Overview": the person's addresses (and phones and postal addresses of a saved contact), each with copy, the latest messages and files, and "Meetings" ("Upcoming" and "Recent", with an "Organizer" badge). Actions: "Send mail", "Open in People" for a saved contact or "Add to People".
  - "Messages": the last 20 messages from the person, and the other messages in conversations they wrote in, from all accounts (the account shows when there are several).
  - "Files": the files the person sent, with "Open", "Save" and "Open message". Messages whose content is not on the device yet are downloaded, newest first, up to 30 at a time ("Checking mail for files (n of m)…"); "Look in older mail" continues. Closing the hub does not stop the search, and opening it again shows where it is.
- **Where:**
  - All platforms: click or tap a sender or recipient in an open message.
  - "Show person" in the mail list's item menu (iPhone, iPad and Android: the More menu), in a recipient's menu in the composer, and on an event's attendees and organizer.
  - People: Windows and Linux show the hub's tabs in the contact's details; macOS, iPhone, iPad and Android have a "Show person" button there.
  - Windows, macOS and Linux: a flyout or popover. iPad: a popover. iPhone: a sheet. Android: a bottom sheet.
- **Needs:** Nothing. Files come from messages from that person; downloading needs a connection.
- **Code:** `src/Wino.Core/Services/PersonHubService.cs`, `src/Wino.Mail.ViewModels/PersonHubViewModel.cs`, `src/Wino.Services/MailAttachmentIndexService.cs`, `src/Wino.Mail.WinUI/Controls/PersonHubPanel.xaml`, `src/Wino.Mail.MacOS/Views/Contacts/PersonHubViewController.cs`, `src/Wino.Mail.UIKit/Views/Mail/PersonHubViewController.cs`, `src/Wino.Mail.Android/Views/PersonHub/PersonHubBottomSheet.cs`, `src/Wino.Mail.Linux/Views/PersonHub/PersonHubView.cs`

### Reader actions
- **What:** Choose and reorder the buttons above an open message. Unchecked actions move to the More menu.
- **Where:** All platforms: Settings > Mail > Rendering > "Reader actions".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ReaderActionsPage.xaml`

### Find in message
- **What:** Find text in the open message ("Find in message", with "Previous match", "Next match" and "Close").
- **Where:**
  - Windows: Ctrl+F or "Find".
  - macOS: Cmd+F or the Find command.
  - iPhone, iPad: More > Find, or Cmd+F on iPad.
  - Android: More > Find, or Ctrl+F with a keyboard.
  - Linux: Ctrl+F.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`, `src/Wino.Mail.Linux/Views/Mail/MailReaderView.Find.cs`

### Print and save a message
- **What:** "Print" a message. "Save As" saves it as a PDF ("Export to PDF") or an .eml file. "View message source" shows the raw message.
- **Where:**
  - All platforms: the reader's actions or More menu.
  - Android has no PDF export; "Save As" saves an .eml file and Print uses the system print dialog.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.MacOS/Infrastructure/MacEngineMailPrintPresenter.cs`, `src/Wino.Mail.Android/Rendering/AndroidMailPrintPresenter.cs`, `src/Wino.Mail.Linux/Infrastructure/LinuxMailPrintPresenter.cs`

### Open .eml files and mail links
- **What:** Open saved .eml files in their own reader window. Wino handles `mailto:` links, which open a new message.
- **Where:**
  - Windows: file associations for .eml and .ics; protocols mailto, webcal and webcals.
  - macOS: opens .eml, .ics and .vcf from Finder, plus mailto and webcal links.
  - Linux: .eml reader window (other associations unverified).
  - iPhone, iPad: .eml reader sheet.
  - Android: unverified.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Package.appxmanifest`, `src/Wino.Mail.MacOS/AppDelegate.Activation.cs`

### Remote content and sender rules
- **What:** Remote images and content are blocked until you choose "Load once" or add a rule. Settings on this page:
  - "Remote content": "Load everything from people in my contacts", "Load everything from people I've written to".
  - "Sender rules": per-sender or per-domain rules that apply on every account on this device. "Edit rule" opens them from a message. On Android, "Add rule" is the top bar action and opens a dialog with the address and the policy.
  - "Links": "Remove tracking parameters from links", "Confirm before opening links", and "Open links in" (a browser per account).
  - "Always show the sender's address next to their name".
  - Junk always blocks all remote content.
  - In a message, the shield button shows how many trackers were blocked and lists the sites they came from, with the tracking service when it is known. "Load once" loads the images but keeps trackers blocked (unless the mode is "Load everything"); "Load them once" loads the trackers too.
- **Where:** All platforms: Settings > Mail > Privacy & security, and > "Sender rules".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/PrivacySecurityPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/RemoteContentRulesPage.xaml`

### Read receipts
- **What:** When a sender asks for a read receipt, a "Read receipt" card above the message offers "Send", "Don't send" and "Don't ask again". The "Read receipts" setting chooses "Ask every time", "Always send" or "Never send".
- **Where:**
  - The card: all platforms, in the open message.
  - The setting: Settings > Mail > Privacy & security > "Read receipts".
- **Needs:** Gmail and IMAP accounts. Not offered for Outlook, which delivers receipts back to your own Inbox. Exchange is unverified (its provider does not declare read-receipt support).
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`, `src/Wino.Core.Domain/Models/Accounts/MailProviderTraits.cs` (`SendsReadReceipts`)

### Smart content in messages
- **What:** In messages you get:
  - "Booking and order cards" with action buttons (for example Check in or Track package).
  - "Copy code" for verification codes: the Wino Intelligence header's Copy code button, shown when the local model is sure (90% or more) of a one-time code in the message, from the code stored with the mail's local labels or from the reader's own read of the message.
  - Underlined "Dates in messages", which you can add to Calendar or To Do. Dates come from the local model (see [Dates found in messages](#dates-found-in-messages)); without it, on iPhone, iPad and Android, no dates are underlined.
  - "Make web addresses clickable".
  - Copy menus for links, images and tables (tables also as CSV on Mac).
- **Where:**
  - In the open message on all platforms.
  - Settings > Mail > Rendering > "Smart content" (and "Ask before opening the sender's links").
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ReadComposePanePage.xaml`, `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`

### Rendering settings
- **What:** These are all on the Rendering page:
  - "Default font", "Font Family" and "Font Size".
  - "Dark mode for messages", with "How messages are darkened": "Adapt colors (recommended)" or "Invert everything".
  - "Hide earlier messages in replies" and "Fold each earlier message separately".
  - "Save attachments to" (Windows, macOS and Linux, under Reading): "Ask every time" or "This folder" with "Browse". The folder is kept on this device only: it is not synced or backed up. A folder that is gone (a removed drive) asks again.
  - Under "Writing": "Font for new messages", "Reply style", "Composer spellchecker", "Auto-correct", "Spellchecking language", "Suggest contacts when I type @" with "Add contact to", and "Keep formatting when pasting".
  - Windows, macOS and Linux: "Spellchecking languages" is a drop-down with a check box per language the system can check (Windows lists the languages added in Settings > Time & language > Language & region; macOS and Linux list their installed dictionaries), and the composer's spell check menu checks several too. A word is marked only when none of the checked languages knows it, so mail in two languages (Hebrew and English, Turkish and English) is checked in both; text in another alphabet is rejected by the other dictionaries, so each word is checked by its own language. Auto-correct uses the first checked language and leaves words another checked language knows. iPhone, iPad and Android pick one language; picking one there replaces the list.
  - "Check before sending".
- **Where:**
  - All platforms: Settings > Mail > Rendering.
  - Linux: the page has the sections "Reading", "Smart content", "Writing" and "Related", as on the other platforms; spell checking needs Enchant 2 and a dictionary.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ReadComposePanePage.xaml`, `src/Wino.Mail.Linux/Views/Settings/ReadComposePanePage.cs`, `src/Wino.Mail.ViewModels/ReadComposePanePageViewModel.cs`, `src/Wino.Core.Domain/Models/Settings/SpellCheckLanguageCodes.cs`, `src/Wino.Mail.Rendering/EngineSpellCheckLanguages.cs`, `src/Wino.Mail.ViewModels/Common/Attachments/MailAttachmentActions.cs`

### Mail preferences
- **What:** These are all on the Mail Preferences page:
  - "Startup Item".
  - "Email sync interval" (desktop only).
  - "Undo recent actions", "Undo sending drafts" and "Undo deleting mails".
  - "Mark item as read": "When selected", "When viewed in the reading pane" after a number of seconds, or "Don't automatically mark item as read".
  - "Auto select next item".
  - "Permanent Delete Protection".
  - "Show empty spam folder command".
- **Where:** All platforms: Settings > Mail > Preferences.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MailPreferencesPage.xaml`

### Compose
- **What:** Write a new message, reply or forward. The composer has:
  - "From" (aliases), "To", "Cc & Bcc", "Subject".
  - Formatting toolbar with links, pictures, tables and emoji.
  - Tables: the context menu inside a table (right-click; touch and hold on iPhone, iPad and Android) has "Add row", "Remove row", "Add column", "Remove column" and "Delete table"; Linux also has them in the Insert toolbar. A selection that covers the whole table deletes it with Backspace or Delete, and Backspace right after a table or Delete right before it selects the table first. Enter at the start of a message that begins with a table opens a line above it.
  - "Attach files", drag and drop on desktop.
  - "Importance".
  - "Request read receipt".
  - "Remind me" if nobody replies (see Follow-up reminder).
  - @mentions ("People to mention"): Windows, macOS and Linux.
  - Recipient suggestions ("Don't suggest this address").
  - Find and replace.
  - Spell check.
  - Drafts autosave; "Discard".
  - "Pop out" into its own window (Windows, macOS, Linux).
  - Light or dark editor.
- **Where:** All platforms: "New Mail" (Windows navigation pane, Mac File menu Cmd+N, the mobile floating button), or Reply / Forward.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/ComposePage.xaml`, `src/Wino.Mail.ViewModels/ComposePageViewModel.cs`, `src/Wino.Mail.Linux/Views/Mail/Compose/`

### Text direction
- **What:** Write a paragraph left to right or right to left, for example Arabic, Hebrew or Persian. Two toggle buttons, "Left-to-right text" and "Right-to-left text", set the direction of the paragraphs in the selection; the button that matches the paragraph at the caret is checked, like the alignment buttons. The direction goes out with the message. There is no default-direction setting.
- **Where:**
  - Windows: the composer's Format tab, right after the alignment buttons. Ctrl+Left Shift makes the paragraph left to right, Ctrl+Right Shift right to left; the tooltips show the shortcuts.
  - macOS: the format toolbar, right after the alignment buttons.
  - iPhone, iPad: the format bar above the keyboard, right after the alignment menu.
  - Android: the format bar above the keyboard, right after the alignment buttons.
  - Linux: the format toolbar, right after the alignment buttons, with the same Ctrl+Left Shift and Ctrl+Right Shift shortcuts as Windows.
  - Windows, macOS, iPhone, iPad and Linux: the signature, template and event notes editors share the toolbar and have the buttons too.
- **Needs:** The native mail renderer (Tuval) with paragraph direction support.
- **Code:** `controls/Wino.Editor.Abstractions/EditorCommanding.cs` (`EditorCommand.SetTextDirection`, `EditorState.TextDirection`), `src/Wino.Mail.Rendering/EngineMailEditorSession.Commands.cs`, `src/Wino.Mail.WinUI/Controls/EditorTabbedCommandBarControl.xaml`

### Drag recipients between fields
- **What:** Drag a recipient from "To", "Cc" or "Bcc" to another of these fields to move it there; hold the copy key while dropping to keep it in both. Dropping inside the same field reorders it. A field that already has the address does not get it twice (a move then only removes it from the first field). An address dragged in from another app (or text such as "Name <address>", several separated by commas, semicolons or lines) becomes recipients. To drop into "Cc" or "Bcc", open them first with "Cc & Bcc".
- **Where:**
  - Windows: drag a recipient token; hold Ctrl to copy. The field under the pointer is highlighted and the drag shows "Move here", "Copy here" or "Add as recipient". Several selected tokens move together.
  - macOS: click a token to select it, then drag it; hold Option to copy. The field shows its insertion point while dragging. Pasting addresses works the same way.
  - Linux: drag a recipient chip; hold Ctrl to copy. The field under the pointer is highlighted.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.ViewModels/ComposePageViewModel.RecipientDrag.cs` (`DropRecipient`, `DropRecipients`, `DropRecipientTextAsync`), `src/Wino.Mail.WinUI/Views/Mail/ComposePage.RecipientDrag.cs`, `src/Wino.Mail.MacOS/Views/Mail/ComposePageViewController.RecipientDrag.cs`, `controls/Wino.Mail.Controls.Linux/Compose/WinoRecipientTokenBox.cs`

### Draft upload retry
- **What:** If a draft can't reach the server, it stays local with "Draft upload failed". Use "Retry upload" or "Send to server".
- **Where:** All platforms: the composer, and the message context menu.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/ComposePage.xaml`

### Send later
- **What:** The composer's Send button has a menu with "Send later", which asks for a date and time. Outlook and Exchange (EWS and MAPI) accounts hand the message to the server, which sends it at that time even when Wino is closed. On Outlook accounts the message stays in Drafts with a "[Scheduled]" tag until then; opening it shows "Scheduled to send …" with "Cancel sending", which makes it an editable draft again, and no other actions; its row has no context menu, swipe or hover actions (all platforms). On Android a long press still selects it, but the selection toolbar's actions are disabled; on Linux the action bar's are. On Exchange (EWS and MAPI) it can't be cancelled from Wino. Other accounts keep the draft with "Scheduled for …" in the message list and "Scheduled to send …" with "Cancel schedule" in the composer; Wino sends it at that time, or at its next start if it was closed. A failed send leaves the draft with "Scheduled send failed". Signed or encrypted messages can't be scheduled on those accounts.
- **Where:**
  - Windows, macOS: the arrow beside "Send" in the composer.
  - iPhone, iPad: touch and hold "Send".
  - Android: touch and hold "Send", or the composer's More menu.
  - Linux: the arrow beside "Send" in the composer.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.ViewModels/ComposePageViewModel.SendLater.cs`, `src/Wino.Core/Services/ScheduledSendDispatcher.cs`, `src/Wino.Mail.WinUI/Views/Mail/ComposePage.xaml`

### Check before sending
- **What:** When you select Send, Wino points out "Pictures without a description", "Text colors that are hard to read" and "Messages too large for your account". You can always send anyway.
- **Where:** All platforms: Settings > Mail > Rendering > "Check before sending".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ReadComposePanePage.xaml`

### Reply style
- **What:** How the original message appears in replies: "Header block (Outlook style)" or "Quoted (On … wrote:)". Forwards always show the full header.
- **Where:** All platforms: Settings > Mail > Rendering > "Reply style".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ReadComposePanePage.xaml`

### Signatures
- **What:** Create signatures per account and choose which one new messages and replies use. The composer has a "Signature" picker with "Manage signatures".
- **Where:**
  - Windows, macOS, Linux: (account) > Mail > "Signature".
  - iPhone, iPad, Android: Account details > Mail > "Signature".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/SignatureManagementPage.xaml`, `src/Wino.Mail.MacOS/Views/Dialogs/SignatureEditorSheet.cs`

### Email templates
- **What:** Save reusable messages ("New template") and insert one from the composer's "Template" picker.
- **Where:**
  - All platforms: Settings > Mail > Email Templates.
  - The composer picker shows only when templates exist.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/EmailTemplatesPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/CreateEmailTemplatePage.xaml`

### Aliases
- **What:** Send from other addresses of the same mailbox. You can add, sync, copy, set a primary address and delete aliases. "Sender Display Name" is set per account.
- **Where:**
  - Windows, macOS, Linux: (account) > Mail > "Sending" > "Aliases".
  - iPhone, iPad, Android: Account details > Mail > "Aliases". On Android, "Sync aliases" is in the top bar for accounts that can sync aliases, and "Add alias" is the other bar action.
- **Needs:** Outlook, Gmail and Exchange read aliases from the server. For IMAP you add them yourself.
  - The address of each shared mailbox added to an Outlook account is listed as an alias. It can't be deleted or made primary here; removing the shared mailbox removes it.
  - Windows: an alias the server sends from your main address instead shows "Sent from your main address".
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AliasManagementPage.xaml`, `src/Wino.Mail.WinUI/Dialogs/CreateAccountAliasDialog.xaml`

### Shared mailboxes
- **What:** Read and send mail from mailboxes your organization shares with you, such as a team or support address. You add a mailbox by its email address, with an optional name; Wino checks access before adding it. Its folders appear under the account in the folder list, and mail moves only within the same mailbox. "Rename" changes the name shown in the folder list and as the sender name. "Remove" removes the mailbox, its folders and its mail from this device only. The mailbox's node in the folder list is pinned by default, below the pinned folders; "Unpin" moves it with its folders into "More", and "Pin" brings it back. Right-click the node for "Pin" / "Unpin", "Rename" (the local name only), "Create folder" (a top-level folder in that mailbox), "Mark all as read" (its Inbox) and "Shared mailbox settings".
- **Where:**
  - Windows: (account) > Mail > "Sending" > "Shared mailboxes". The node menu: right-click the shared mailbox in the navigation pane, or Shift+F10 or the Menu key on it.
  - macOS: (account) > Mail > "Sending" > "Shared mailboxes" in the Settings window, after "Aliases". The node menu: right-click the shared mailbox in the sidebar.
  - iPhone, iPad: Account details > Mail > "Shared mailboxes", after "Aliases"; "+" in the bar adds a mailbox, and each mailbox's "…" menu has "Rename…" and "Remove". The node menu: touch and hold the shared mailbox in the Mailboxes drawer.
  - Android: Account details > Mail > "Sending" > "Shared mailboxes", after "Aliases"; "+" in the top bar adds a mailbox, and each row's "…" menu has "Rename…" and "Remove". The node menu: touch and hold the shared mailbox in the navigation drawer (phone) or the folder pane (tablet).
  - Linux: (account) > Mail > "Sending" > "Shared mailboxes" in the Settings window, after "Aliases"; each mailbox row has "Rename" and "Remove". The node menu: right-click the shared mailbox in the sidebar, or Shift+F10 or the Menu key on it.
  - All of these: the address is in the composer's From list.
- **Needs:** An Outlook work or school account that has been given access to the mailbox. New mail in a shared mailbox arrives on the normal sync schedule, without instant notifications.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/SharedMailboxesPage.xaml`, `src/Wino.Mail.ViewModels/SharedMailboxesPageViewModel.cs`

### Append sent messages to Sent folder
- **What:** Saves a copy of each sent message in the Sent folder, for servers that don't do it themselves.
- **Where:** (account) > Mail > "Append messages to Sent folder" (Account details on mobile).
- **Needs:** IMAP (unverified which providers show it).
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

### Automatic replies
- **What:** "Send automatic replies" while you're away. You can set a time period ("Only send during a time period"), which turns them on and off by themselves. While they are on, the message list shows "Automatic replies are on" with "Turn off".
- **Where:**
  - Windows, macOS, Linux: (account) > Mail > "Automatic replies".
  - iPhone, iPad, Android: Account details > Mail.
  - Turning them off from the message list works on Windows, macOS, iPhone and iPad; on Android and Linux it is unverified.
- **Needs:**
  - Outlook: asks for an extra mailbox-settings permission the first time.
  - Exchange: EWS and MAPI connections.
  - Gmail: shows "Managed in Gmail" with "Open Gmail settings".
  - Other account types: "Automatic replies are not available for this account type."
- **Code:** `src/Wino.Core/Services/AutomaticReplyService.cs`, `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

### Mail filters (rules)
- **What:** Rules that act on incoming mail. Each rule runs either at the provider or in Wino. Blocked senders show up here too.
- **Where:**
  - Windows, macOS, Linux: (account) > Mail > "Mail filters".
  - iPhone, iPad, Android: Account details > Mail > "Mail filters".
- **Needs:** Server-side rules: Outlook and Exchange. Rules that run in Wino: Outlook, Gmail and IMAP, while Wino syncs.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MailFiltersPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/MailFilterEditorPage.xaml`

### Categories
- **What:** Colored categories on messages. Assign them from the context menu ("Category"), manage them per account (Add, Edit, Delete, favorite), and see favorites in the navigation pane.
- **Where:**
  - Assign: the context menu "Category".
  - Manage: (account) > Mail > "Categories" (Account details on mobile).
- **Needs:** Outlook and Exchange categories sync with the server. For other accounts they stay on this device (unverified for Gmail labels).
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MailCategoryManagementPage.xaml`, `src/Wino.Mail.ViewModels/MenuItems/MailCategoryMenuItem.cs`

### S/MIME signing and encryption
- **What:** Sign and encrypt messages with certificates. In the composer: "S/MIME Signature" and "S/MIME Encryption". In settings: "My certificates" (Import, Export, Remove) and "Recipient certificates". Received messages show signed and encrypted badges.
- **Where:**
  - Windows, macOS, Linux: Settings > Mail > Signature and Encryption.
  - iPhone, iPad, Android: not available.
- **Needs:** A certificate.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/SignatureAndEncryptionPage.xaml`, `src/Wino.Mail.Linux/Views/Mail/Compose/ComposeView.Smime.cs`

### Meeting invitations in mail
- **What:** Invitations show a card with "Accept", "Tentative" and "Decline" (with an optional message), "Open in calendar" and remove from calendar.
- **Where:** All platforms: the open message.
- **Needs:** Outlook and Gmail answer through their calendar. IMAP accounts answer by email when CalDAV is set up. On Linux, answers for IMAP+CalDAV accounts send no reply to the organizer (known gap).
- **Code:** `src/Wino.Mail.Linux/Views/Mail/MailInvitationCard.cs`, `src/Wino.Mail.Android/Views/Mail/MailReaderFragment.Invitation.cs`

### Create a task or event from a message
- **What:** Turn a message into a task or an event. The new item keeps a "Linked" reference back to the mail.
- **Where:** All platforms: context menu or the reader > "Create" > "Task" / "Event". Shortcut Ctrl+Shift+T (Cmd on Mac) for a task.
- **Needs:** The account has Calendar or To Do available.
- **Code:** `src/Wino.Services/ContextMenuItemService.cs`, `src/Wino.Mail.ViewModels/Links/ConnectedItemsCoordinator.Tasks.cs`

### Storage
- **What:** "Scan local data folder", then "Delete all MIME content" or "Delete old MIME content" (older than 1 month, 3 months, 6 months or 1 year).
- **Where:** All platforms: Settings > Mail > Storage.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/StoragePage.xaml`

### Unread badges
- **What:** Choose which accounts and folders count toward the app icon badge ("Include in app icon badge", "Configure"). "Open unread badge location on launch" opens the counted folder when you launch the app.
- **Where:**
  - All platforms: Settings > Mail > Unread badges.
  - Android: the account switches are under "Count on app icon", and each account has its own page for its counts.
  - Windows taskbar and Mac Dock: open-on-launch works there only.
  - Linux: the number is on the app's icon in the task bar or dock where the desktop shows it (Plasma, Ubuntu Dock, Dash to Dock; not GNOME Shell alone). Each account has a switch for its share and a page with "Taskbar badge" and, where the desktop has a tray, "Tray icon" (a red dot on the tray icon). Open-on-launch is not available.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/UnreadBadgeSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/AccountUnreadBadgePage.xaml`, `src/Wino.Platform.Linux/Notifications/LinuxUnreadBadge.cs`

### Agenda in the title bar
- **What:** A title bar button opens the "Agenda" over the page you are on: a "New event" button and your events for the next 7 days, with join links.
- **Where:**
  - Windows: the title bar in Mail, Calendar, People and Settings, grouped with Daily briefing.
  - macOS: the toolbar in Mail, Calendar, People and To Do, grouped with Daily briefing.
  - Linux: the header in Mail, Calendar, People and To Do, grouped with Daily briefing.
  - Turn it on or off: Settings > Calendar > Preferences > "Agenda in the title bar".
  - iPhone, iPad, Android: not available. Calendar has its own list view instead.
- **Needs:** An account with Calendar. It is offered by default when Calendar is available.
- **Code:** `src/Wino.Mail.ViewModels/Shell/ShellSidePaneKind.cs`, `src/Wino.Mail.WinUI/Views/Calendar/CalendarPreferenceSettingsPage.xaml`

### Jump List (Windows)
- **What:** Folders and actions in the taskbar Jump List.
- **Where:**
  - Windows only: (account) > Mail > "Jump List".
  - Mac has a similar Dock menu with New Mail, New Event and Quick folders.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`, `src/Wino.Mail.MacOS/AppDelegate.Dock.cs`

---

## Calendar

### Calendar views
- **What:** Day, Week / Work week, and Month views. There is a Today button, a mini month in the sidebar, and calendars with color toggles. A "Tasks due in these days" strip shows tasks with due dates.
- **Where:**
  - Windows, macOS, Linux: Calendar mode. Week and Work week share one toolbar button.
  - Year view: Windows, macOS and Linux, the Year button after Month (Linux: also Alt+5, and Year in the view drop-down of a narrow window); iPhone and iPad, Year in the view menu after Month. All 12 months of one year fitted to the window without scrolling, with today highlighted and no events; a date opens it in Day view and a month name opens it in Month view. Android: Year in the date sheet after Month (phones: tap the range title) and the Year segment after Month in the period header (tablets). On Windows, macOS and Linux the arrows change the year; on iPhone, iPad and Android a horizontal swipe does (also the date selector on iPhone and iPad, the header arrows on Android tablets), and "Show as list" / the agenda list is not offered in Year.
  - iPhone, iPad: the Calendar tab, with Day, Week, Month and Year, plus Work week on iPad, and "Show as list" (agenda).
  - Android: Day, Week, Month and Year with an agenda toggle on phones; tablets add Work week.
  - Week number: an option, "Week number" in Calendar Preferences, off by default. When on, Windows shows the calendar week ("CW 49") next to the date range in Day, Week and Work week; a range that crosses weeks shows "CW 52–1", and Month shows none. It follows the region's week rule and "First day of week". macOS shows "CW 49" after the date range in the calendar toolbar, iPad after the date in the calendar title, Android after the range title (phones) or in the period header (tablets), in Day, Week and Work week; Month and Year show none. Linux shows it after the date range in the calendar toolbar in Day, Week and Work week. iPhone shows "Week 49" in the date panel, whether or not the option is on.
- **Needs:** An account with Calendar.
- **Code:** `src/Wino.Mail.WinUI/Views/Calendar/CalendarPage.xaml`, `src/Wino.Core.Domain/Enums/CalendarDisplayType.cs`

### Create and edit events
- **What:** A quick event popup ("Event name", "All day", "Location", "More details") or the full editor. The full editor has:
  - Calendar, "Show as", "Reminder", "Private", "Time zone".
  - "Repeat" (recurrence), "Location", an online meeting link, "Notes".
  - "Attendees" ("Invite someone") and "Attachments".
- **Where:**
  - All platforms: Calendar > New event, or click an empty slot.
  - New event starts at the next half hour on the day shown: Day view uses its day; Week and Work week use today when the week shows it, otherwise the week's first day; Month and Year use today. The shared view model decides, so every platform's New event follows it.
  - Windows: clicking an empty spot of the all-day strip in Day, Week and Work week opens the quick event popup as an all-day event (the strip shows only while the days have all-day events), like a month day. Double-clicking a day header or all-day strip day in Week and Work week opens that day in Day view, like a month day. The event editor's date pickers start the week on Calendar settings > "First day of week", like the mini month.
  - Edit an existing event: event details > "Edit" ("Edit occurrence" for one occurrence of a series) or "Edit Series" on all platforms, for events you organize on a calendar you can write to. On iPhone and iPad they are in the action row at the top of the details; on Android in the details' top app bar (Edit Series moves to the overflow menu when the bar is full). The editor's title says "Edit event", "Edit occurrence" or "Edit series".
  - Drag to move or resize: Windows, macOS, Linux.
  - Android has no drag and no custom recurrence editor.
- **Needs:** The online meeting link depends on the provider (unverified which ones).
- **Code:** `src/Wino.Mail.WinUI/Views/Calendar/CalendarEventComposePage.xaml`, `src/Wino.Mail.WinUI/Controls/Calendar/CalendarPeriodControl.Input.cs`

### Fill a new event from a past one
- **What:** While you type the title of a new event, the full editor lists past events with a matching title, with their calendar, length and location. Picking one copies its title, length, time of day, all day, calendar, location, notes, reminders, "Show as", "Private" and attendees (not its repeat rule). It keeps what is already set:
  - The day never changes.
  - The start time stays when the editor was opened from a time slot, a mail or a task, or you changed it; the end still follows the past event's length unless you moved the end yourself.
  - The calendar stays when you picked it in the New event calendar picker or in the editor.
  - Location and notes are filled only while empty (or still holding an earlier pick); people you added stay.
  - Matches rank by how the title matches (whole title, start, start of a word, anywhere), then events from the selected calendar, then its account, then how often and how recently the title was used. Case, accents and width are ignored in the app's language.
  - The "Location" box suggests past event locations the same way.
- **Where:** Windows: Calendar > New event (or a time slot > "More details"), type at least two letters of the title or location. Not on editing an existing event.
- **Needs:** Events already synchronized on the device; nothing is sent anywhere.
- **Code:** `src/Wino.Core.Domain/Models/Calendar/CalendarEventSuggestionIndex.cs`, `src/Wino.Services/CalendarService.Suggestions.cs`, `src/Wino.Mail.ViewModels/Calendar/CalendarEventComposePageViewModel.Suggestions.cs`, `src/Wino.Mail.WinUI/Views/Calendar/CalendarEventComposePage.xaml`

### Event details and responses
- **What:** Event details show the title, date and time, location, repeat rule, description, people and attachments, with "Join Online", "Accept", "Tentative" and "Decline", "Show as", "Reminder" ("Customize reminders..."), "Edit", "Edit Series", "Add follow-up task", "Print" and "Delete".
- **Where:**
  - All platforms: open an event.
  - It opens in a separate window on Windows, macOS, Linux and iPad (iPad unverified).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Calendar/EventDetailsPage.xaml`

### Print the calendar
- **What:** "Print calendar":
  - "Layout": "Agenda list" or a month grid.
  - "Date range": "Current view", "This week", "This month" or "Custom".
  - "Include": "Description", "Declined events".
  - "Print in color", or "Save as PDF".
  - A single event can be printed from its details.
- **Where:**
  - Windows, macOS, Linux: the calendar toolbar's More menu > Print.
  - iPhone, iPad: Print calendar sheet.
  - Android: the app bar overflow.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Dialogs/CalendarPrintDialog.xaml`

### Calendar settings
- **What:** Three places:
  - Preferences: "Overlapping events", "Calendar sync interval", "Show tasks on the calendar" (off by default), "Agenda in the title bar", "Week number" (off by default), "Group calendar accounts", "Startup account", "New Event button behavior".
  - Rendering: "First day of week", "Working days", "Highlight working hours", "Hour height", "Current time line", "Clock format", day header format.
  - Per calendar ("Calendar Account Settings"): "Account Color", "Enable Synchronization", "Default Show As Status", "Default reminder", and the account's "Primary Calendar".
- **Where:**
  - All platforms: Settings > Calendar > Preferences / Rendering.
  - Per calendar: (account) > Calendar (Account details on mobile).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Calendar/CalendarPreferenceSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Calendar/CalendarRenderingSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/AccountCalendarSettingsPage.xaml`

### Calendar sources
- **What:** Calendars come from:
  - Outlook and Microsoft 365.
  - Google Calendar.
  - Exchange (experimental).
  - CalDAV, including iCloud, Yahoo, Fastmail and others.
  - Local calendars.
  - Subscribing to `webcal:` links and opening .ics files: Windows and macOS. Other platforms are unverified.
- **Where:** Add account, or (account) > "Apps" > Calendar.
- **Needs:** Nothing.
- **Code:** `src/Wino.Providers.Dav/`, `src/Wino.Providers.Outlook/`, `src/Wino.Providers.Gmail/`

---

## Contacts (People)

### Contacts
- **What:** A list of contacts with a detail view. From a contact you can "Send mail", "Edit contact", "Delete contact", mark a favorite, add it to a list or "Remove from this list", and set categories. Other features:
  - Address books, with "New address book" (on the server for CardDAV, or on this device).
  - Address lists.
  - Categories.
  - Favorites.
- **Where:**
  - Windows, macOS, Linux: People mode.
  - iPhone, iPad: the Contacts tab (Call, FaceTime and Send mail on the card).
  - Android: the Contacts tab (All and Favorites chips on phones; address books pane on tablets).
- **Needs:** An account with contacts (Outlook, Google, Exchange, CardDAV) or a local account.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ContactsPage.xaml`, `src/Wino.Mail.MacOS/Views/Contacts/`, `src/Wino.Mail.Android/Views/Contacts/`

### Edit a contact
- **What:** Full contact editor:
  - Photo, "Identity" (name fields, "Nickname", "File as").
  - "Email addresses", "Phone numbers".
  - "Work" (company, department, job title, office).
  - "Postal addresses".
  - "Personal details" (birthday, website).
  - "Instant messaging", "Relations".
  - "Lists", "Categories", "Notes".
  - "Save to" chooses the address book.
- **Where:** All platforms: "Add Contact" / "Edit contact". It is a full-screen sheet on iPhone.
- **Needs:** Writing a photo back works for Outlook, Google and Exchange.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ContactEditPage.xaml`

### People settings
- **What:** "Save new contacts to", "Display names as", "Sort contacts by", and "Suggested recipients" ("Clear").
- **Where:**
  - All platforms: Settings > People > Preferences.
  - Per account: (account) > People ("Address books", "Categories").
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ContactsPreferenceSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/AccountPeopleSettingsPage.xaml`

### vCard files
- **What:** Opening .vcf files.
- **Where:**
  - macOS: from Finder.
  - Linux: opens .vcf files.
  - Windows: no .vcf association.
  - There is no vCard import or export command on any platform (unverified).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.MacOS/AppDelegate.Activation.cs`

---

## To Do

### Tasks and lists
- **What:**
  - Smart views: "My Day", "Important", Tasks, and "Flagged mail".
  - Your own lists and groups.
  - "Add task".
  - Filters ("Active", "Completed", "All") and "Sort by" (Importance, Due date, Added to My Day, Alphabetically, Creation date, Manual). Each list and smart view remembers its filter and sort on this device.
  - "Suggestions" for My Day.
  - Multi-select actions ("Mark completed", "Mark important", "Delete selected tasks").
- **Where:**
  - Windows, macOS, Linux: To Do mode.
  - iPhone, iPad: the To Do tab with a quick-add bar.
  - Android: chips on phones; a pane on tablets.
- **Needs:** An account with To Do (Microsoft To Do, Google Tasks, Exchange, CalDAV) or a local account.
- **Code:** `src/Wino.Mail.WinUI/Views/ToDo/ToDoPage.xaml`, `src/Wino.Mail.ViewModels/ToDoPageViewModel.cs`

### Task details
- **What:**
  - "Steps" ("Add step").
  - "My Day".
  - "Due date" (Today, Tomorrow, Next week).
  - Reminder (Later today, Tomorrow morning, Next week, "Pick a date and time").
  - Repeat: Daily, Weekdays, Weekly, Monthly, Yearly, Custom.
  - Priority, "Categories", "Notes", and "Linked" items.
  - "Move task to...".
  - "Delete task".
- **Where:**
  - All platforms: select a task.
  - Android: full screen on phones, a pane on tablets. Android has steps, My Day, due date and notes; whether it has repeat and reminder is unverified.
- **Needs:** Steps need a provider with checklist steps (Microsoft To Do, Google Tasks, CalDAV).
- **Code:** `src/Wino.Mail.WinUI/Views/ToDo/ToDoPage.xaml`, `src/Wino.Core.Domain/Models/Tasks/TaskFields.cs`

### Flagged mail view
- **What:** Flagged messages appear as tasks. "Complete and clear the flag" clears the flag in Mail.
- **Where:**
  - Windows, macOS, Linux: To Do > "Flagged mail".
  - iPhone, iPad, Android: not available.
- **Needs:** Nothing.
- **Code:** `src/Wino.Core.Domain/Interfaces/IPlatformCapabilities.cs` (`FlaggedMailTaskView`)

### List options
- **What:** "Rename list", "Copy list to", "Export tasks" ("Export as iCalendar (.ics)", "Export as CSV (.csv)"), "Import tasks", "Print list", "Email list", "Delete list".
- **Where:**
  - Windows, macOS, Linux: list "Options" / "List options".
  - iPhone, iPad: list options with rename, delete, Print list and Email list; import and export are unverified.
  - Android: unverified.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/ToDo/ToDoPage.xaml`

### To Do settings
- **What:** "New task goes to", "Start view", "Completed tasks", "Play completion sound", "Confirm before deleting".
- **Where:**
  - All platforms: Settings > To Do > Preferences.
  - Per account: (account) > To Do ("Task lists").
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/ToDoPreferenceSettingsPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/AccountToDoSettingsPage.xaml`

---

## App modes

### Switching apps
- **What:** Wino has four apps in one window: Mail, Calendar, People (Contacts) and To Do.
- **Where:**
  - Windows, Linux: the app switcher at the bottom of the navigation pane.
  - macOS: the app switcher, or View > Mail / Calendar / Contacts / To Do (Cmd+1 to Cmd+4).
  - iPhone, iPad: the tab bar.
  - Android: the bottom navigation, the rail, or the mode card.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Controls/AppModeSwitcherControl.xaml`, `src/Wino.Mail.ViewModels/Shell/ShellModeActivator.cs`

### Show or hide app modes
- **What:** Choose which modes appear in the app switcher. Modes that none of your accounts provide are hidden automatically. The last visible mode can't be hidden.
- **Where:** Settings > General > Personalization > "App modes" (presence on iPhone, iPad and Android is unverified).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/PersonalizationPage.xaml`

### Separate taskbar entries per mode (Windows)
- **What:** Each mode can have its own taskbar icon. "Keep taskbar icon when switching modes" turns this off.
- **Where:** Windows only: Settings > General > General.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AppPreferencesPage.xaml`

---

## Wino Intelligence

### Wino Intelligence overview
- **What:** The hub for the AI features: smart labels and priority, the daily briefing, summaries, translations, rewrites and Wino Assistant. Each feature works through an AI provider of the user's own (see [AI providers](#ai-providers)); until one is set up the page says "No AI provider is set up yet." and the features, their settings pages and their buttons are hidden, except [translation on this device](#translation-on-this-device) and [key sentences](#key-sentences), which need no provider. Today a provider brings summary and rewrite, and translation when it is chosen under "Translation"; smart labels and the daily briefing come with [automatic sorting](#automatic-sorting), once a provider is chosen for it and agreed to; Wino Assistant works once a provider is chosen for it in its own block and agreed to (see [Wino Assistant](#wino-assistant)). The page also holds "Default translation language" and "Summary language". Jaggermail shows "Wino Intelligence" and "Wino Assistant" as "Jagger Intelligence" and "Jagger Assistant" (`ForkBranding`).
- **Where:** Windows and Linux: Settings > Wino Intelligence.
- **Needs:** An AI provider.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/WinoIntelligencePage.xaml`, `src/Wino.Mail.Linux/Views/Settings/Intelligence/WinoIntelligencePage.cs`, `src/Wino.Mail.ViewModels/Common/IntelligenceSettingsPageViewModel.cs`, `src/Wino.Services/Intelligence/IntelligenceAccessService.cs`

### AI providers
- **What:** The AI services the user brings. Three kinds:
  - "Model on this computer or network": Ollama, LM Studio, llama.cpp, vLLM, OpenRouter or another server compatible with the OpenAI API. "Server address" (default `http://localhost:11434/v1`; an address without `/v1` works too), an optional "API key", and "Model".
  - "Claude": Anthropic's models with the user's own API key, model `claude-opus-5-5` by default. The page explains that the text of the mails you summarize, translate or rewrite is sent to Anthropic and billed to your API account, separate from a claude.ai subscription, and links to the Claude Console ("Open the Claude Console to create a key").
  - "ChatGPT with my subscription": the user's own ChatGPT plan, no API key. "Continue with ChatGPT" (a text-only button, no ChatGPT logo) opens the system browser on OpenAI's sign-in; the app waits for the answer on this computer, with "Cancel". The page then shows "Connected" and the account, "What is sent to OpenAI" with "I agree" (nothing is sent before), "Use your ChatGPT plan" with "Learn more", "Using ChatGPT plan" with "Manage usage" (ChatGPT settings, Usage), the model chosen from the account's own list, and "Disconnect", which deletes the sign-in from this device and asks OpenAI to end it (if OpenAI does not confirm, the page says so); the account stays saved, so "Continue with ChatGPT" signs in to it again, and "Forget this account" deletes it too (needed to use another ChatGPT account). Removing the last ChatGPT provider forgets the account. The first time the plan is used a "You're using your ChatGPT plan" notice opens with "Got it"; "Usage limit reached" opens with "Manage usage" when the plan's limit is hit. When the plan may not be used, the page offers "Use an OpenAI API key instead". One ChatGPT account per device; leaving a new ChatGPT page without saving signs out again and says so in an info bar. Summaries, translations and rewrites are only made when the user asks; nothing runs in the background with this account unless it is chosen for [automatic sorting](#automatic-sorting) and the user agrees there.
  - Well-known services by key, listed under "Add a provider": OpenAI, Mistral, Gemini, Grok, DeepSeek and OpenRouter, then Ollama, LM Studio and llama.cpp on this computer. Each one fills the name and address of a "Model on this computer or network" provider, which stays editable; a cloud service needs its key, has a link to the page where that service creates keys ("Open the {company} page to create a key") and says who receives the mail text. Mistral and Gemini also say that their API terms reserve the API to professional use.
  - The provider page has "Name", "Server address" (first kind only), "API key" (a password box that never shows the stored key; it says "A key is stored. Type a new one to replace it." and offers "Remove the key"), "Model" (editable, with "Load models"), "Test" (one very short request without any mail content), "Stop", "Save" and "Remove this provider" (with a confirmation). An `http://` address that is neither this computer nor HTTPS shows a warning that the mail text travels unencrypted.
  - The hub lists the providers ("Providers": name, model or address, "Used for the writing tools", "Setup not finished"), adds one ("Add a provider"), and chooses the "Provider for the writing tools", including "None". The first provider added becomes that provider; removing it leaves none, never another one.
  - Errors say what to do, for example "The server at {address} does not answer. Check that it is running and that the address is correct."
  - The list and the choice are kept in the app preferences; each API key is kept in the device's secure storage only (never in the preferences, the logs or a backup) and is deleted with its provider.
- **Where:** Windows and Linux: Settings > Wino Intelligence > "Providers" (a provider row, or "Add a provider").
- **Needs:** For Claude, an Anthropic API key. For a cloud service by key, that service's API key. For ChatGPT, a ChatGPT plan that allows its use in other apps and a browser on this computer. For the other kind, a running server.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AiProviderPage.xaml`, `src/Wino.Mail.Linux/Views/Settings/Intelligence/AiProviderPage.cs`, `src/Wino.Mail.ViewModels/Common/AiProviderPageViewModel.cs` (ChatGPT: `AiProviderPageViewModel.ChatGpt.cs`), `src/Wino.Core.Domain/Models/Ai/AiProviderPreset.cs`, `src/Wino.Services/Intelligence/AiProviderService.cs` (connectors: `OpenAiCompatibleConnector.cs`, `ClaudeConnector.cs`, `ChatGpt/ChatGptConnector.cs`; ChatGPT sign-in: `ChatGpt/ChatGptAccountService.cs`; prompts: `MailTextPrompts.cs`; writing tools: `MailTextGenerator.cs`)

### Automatic sorting
- **What:** New mail gets smart labels, a priority and, when it matters, a daily briefing entry (headline, summary and ready actions such as a code to copy, a payment or a parcel), made by a provider the user chooses for it.
  - The "Automatic sorting" block of the Wino Intelligence page has "Provider for sorting" (separate from the writing tools; "None (sorting off)" by default), a status sentence, "Monthly ceiling" (1,000 messages a month by default; "No limit" is offered except for ChatGPT) with this month's count, and "Resume" when sorting is paused.
  - Choosing a provider shows the agreement "Sort new mail automatically with {provider}?": what is sent (sender, subject, date and the beginning of the text, no attachment), to which address, for which accounts and folders, the ceiling, that older mail goes only on request, and how to stop; for ChatGPT also OpenAI's express-agreement sentence. Nothing is sent before "Agree and sort new mail". "Withdraw agreement" stops it; choosing None, another provider, or changing the provider's address withdraws it too, and choosing again asks again.
  - Only mail that arrives after the agreement is sent by itself. Older mail is sent when the user starts it from an account's Smart Labels page, after a confirmation ("Sort older mail?") with the count, what was already sorted and what the month has left.
  - At the ceiling, or when the provider fails, refuses the key, has no credit or keeps answering unreadable text, sorting pauses and the status says why; a server that fails is tried again by itself a few times, then waits for "Resume". Mail that waited is sent when sorting goes on.
  - Sorting is offered for Outlook, Gmail and IMAP accounts; POP3 and Exchange accounts say "Sorting is not available for this kind of account." When no account sorts new mail, the status says so.
  - Labels, priorities, links and amounts the model invents are not kept; links from the model are never kept. A mail that gives the model orders is sorted alone and never put in the briefing.
- **Where:** Windows and Linux: Settings > Wino Intelligence > "Automatic sorting"; per account: (account) > Mail > "Smart Labels".
- **Needs:** An AI provider (see [AI providers](#ai-providers)) and the user's agreement. Tried only against a local imitation of an OpenAI-compatible server, not yet against a real model.
- **Code:** `src/Wino.Services/Intelligence/MailSortingService.cs`, `src/Wino.Services/Intelligence/ProviderMailClassifier.cs`, `src/Wino.Services/Intelligence/MailSortingPrompts.cs`, `src/Wino.Services/Intelligence/MailSortingAnswers.cs`, `src/Wino.Services/MailIntelligenceCoordinator.Automatic.cs`, `src/Wino.Mail.ViewModels/Common/IntelligenceSettingsPageViewModel.Sorting.cs`, `src/Wino.Mail.Linux/Views/Settings/Intelligence/WinoIntelligencePage.Sorting.cs`; details in [mail-intelligence.md](mail-intelligence.md#automatic-sorting)

### Smart Labels
- **What:** Labels and priority on incoming mail ("Labels in the mail list", "Needs reply").
- **Where:**
  - Per mailbox: "Index this account's mail", "What gets indexed" ("Pick folders", "Choose what to index"), "New mail" ("Automatic" or "On-demand"), "Cancel indexing", "Include in daily briefing", and "Indexed data on this device" ("Delete").
  - Path: Settings > Wino Intelligence > "Smart Labels and Daily Briefing" > (account), or (account) > Mail > "Smart Labels".
  - A single message can be indexed from the reader ("Index message").
- **Needs:** [Automatic sorting](#automatic-sorting) set up and agreed to; Outlook, Gmail and IMAP accounts. With AI Features, mail the on-device model reads that Intelligence will classify automatically keeps no local labels (see [Smart labels on this device](#smart-labels-on-this-device)); the two work together, Intelligence adding better labels and priority on top.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/MailClassificationPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/WinoIntelligenceManagementPage.xaml`, `src/Wino.Mail.WinUI/Views/Account/IntelligenceCoveragePage.xaml`

### Daily briefing
- **What:** Every day Wino picks the messages that matter and sums each one up, with the next step ready (for example Pay invoice or Track shipment).
- **Where:**
  - Windows: the title bar button, in Mail, Calendar, People and Settings.
  - macOS: the toolbar, in Mail, Calendar, People and To Do.
  - iPhone, iPad: the button with the sun icon at the top of the side menu, in Mail, Calendar, People and To Do.
  - Android: the app bar action in Mail, Calendar, People and To Do; a bottom sheet on phones, a side sheet on tablets.
  - Linux: the header button, in Mail, Calendar, People and To Do.
  - All platforms: also from Settings > Wino Intelligence > "Smart Labels and Daily Briefing" > "Open daily briefing".
- **Needs:** [Automatic sorting](#automatic-sorting) set up and agreed to, and Smart Labels indexing on.
- **Code:** `src/Wino.Mail.MacOS/Views/Extras/DailyBriefingPanelViewController.cs`, `src/Wino.Mail.Linux/Views/Extras/DailyBriefingPanel.cs`, `src/Wino.Mail.Android/Views/Extras/AndroidDailyBriefingPresenter.cs`

### Summaries and translations
- **What:** "Summarize" and "Translate" in the open message's Wino Intelligence header. Translate has "Source language", "Target language" and "Show original". "Default translation language" and "Summary language" are set on the Wino Intelligence page.
- **Where:**
  - Windows, macOS, iPhone, iPad, Linux: the reader.
  - Android: summarize is in the reader; the reader's intelligence card is not built.
- **Needs:** Summarize: an AI provider chosen for the writing tools (see [AI providers](#ai-providers)). Translate: the engine chosen under "Translation" on the Wino Intelligence page, "On this device" by default (see [Translation on this device](#translation-on-this-device)) or a provider. If the chosen provider was removed, the reader and the page say "The provider chosen for translation is no longer set up. Choose another one in Intelligence settings."; Wino never switches engines by itself. A message already in the target language gives "This message is already in {language}." and nothing is sent.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.Insights.cs`, `src/Wino.Mail.ViewModels/Intelligence/WinoIntelligenceHeaderPresenter.cs`, `src/Wino.Services/WinoIntelligenceCoordinator.cs`

### Rewrite
- **What:** "Rewrite" a draft for tone and clarity, then "Keep" or "Regenerate".
- **Where:** The composer on Windows, macOS, iPhone, iPad and Linux. Android is unverified.
- **Needs:** An AI provider chosen for the writing tools (see [AI providers](#ai-providers)).
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/ComposePage.xaml`, `src/Wino.Mail.Linux/Views/Mail/Compose/ComposeView.Rewrite.cs`

### Translation on this device
- **What:** "Translate" in the reader works with no AI provider, with Mozilla's Firefox Translations models run by the app on the processor. The mail never leaves the device.
  - The first time a language pair is used, the reader header asks "Translate on this device?" with the languages, the size in MB and Mozilla as the source, then "Download and translate" or "Not now". A pair with no direct model goes through English; when both of its sets of files are missing the text says so and gives the total. Nothing is downloaded before the user agrees.
  - While downloading: "Downloading language files: {done} of {total} MB" with a progress bar and "Cancel download". "Cancel download" gives "Download canceled. Nothing was installed."; leaving the message also cancels the download. Either way nothing is installed, also for a pair through English whose first set of files had finished.
  - After a translation the status line says "Translated on this device" (Windows also shows it with a laptop icon under the header). A paragraph in another language whose files are not installed stays as it is, and the line says how many paragraphs could not be translated.
  - Errors say what happened: a pair that is not offered ("Translating from {0} to {1} is not available on this device."), a language that could not be recognized, a damaged file (deleted, "Translate again to download it again."), a failed download, a full disk.
  - Settings > Wino Intelligence > "Translation" chooses "On this device" or a provider. "Installed languages" lists each direction with its size and version, a "Remove" button and the total, or "No language files downloaded yet.".
- **Where:** Windows and Linux: the reader's Wino Intelligence header (Translate), and Settings > Wino Intelligence > "Translation" and "Installed languages". macOS, iPhone, iPad and Android have no screen for the download question, so translation there needs a provider (`LocalTranslationService.IsSupported` is false).
- **Needs:** About 35 MB per direction (about 71 MB through English), downloaded once from Mozilla's servers (`firefox-settings-attachments.cdn.mozilla.net`) into the app's local data folder.
- **Code:** `src/Wino.Mail.Translation/` (engine), `src/Wino.Services/LocalAi/Translation/` (catalogue, download, model folder), `src/Wino.Services/WinoIntelligenceCoordinator.cs` (router), `src/Wino.Mail.ViewModels/Intelligence/WinoIntelligenceHeaderPresenter.cs`, `src/Wino.Mail.ViewModels/Common/IntelligenceSettingsPageViewModel.cs`, `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`, `src/Wino.Mail.Linux/Views/Mail/ReaderIntelligenceExtras.cs`; the catalogue is regenerated with `scripts/maintenance/translation/generate-firefox-catalog.cs` (see [mail intelligence](mail-intelligence.md#on-device-translation)).

### Key sentences
- **What:** A "Key sentences" card under the reader's Wino Intelligence header with up to three sentences of the open message, "Copied word for word from the message.". They are found on the device, with no AI provider and no download, from the current message only (not the quoted history or the signature). No card for a short message, when nothing stands out, or for a message the local model marked as a newsletter or junk. A summary from the provider replaces the card. Jaggermail's French title is "L'essentiel".
- **Where:** Windows and Linux: the reader. The switch is Settings > Wino Intelligence > "Key sentences" (on by default).
- **Needs:** Nothing.
- **Code:** `src/Wino.Services/LocalAi/KeySentences/`, `src/Wino.Mail.ViewModels/Intelligence/WinoIntelligenceHeaderPresenter.cs`, `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.xaml`, `src/Wino.Mail.Linux/Views/Mail/ReaderIntelligenceExtras.cs`

### Wino Assistant
- **What:** Type a request ("show the mails from Paul", "move the invoices to Factures", "write to Marie Dupont") in a floating bubble; Wino shows the steps it will take and runs them only after "Yes". Steps that only show something (a search, a page) run at once.
  - Windows and Linux (Jaggermail): the request goes to an AI provider the user chooses in the "Wino Assistant" block of the Wino Intelligence page ("Provider for Wino Assistant", "None" by default). Choosing one shows what is sent and to which address; nothing is sent before the user agrees. Choosing None or another provider, changing its address or removing it, and signing out of ChatGPT withdraw the agreement; after a new ChatGPT sign-in it is asked again.
  - What is sent: the typed words, the names of the mail accounts and of the user's own folders (a folder name that looks like an order is left out), today's date with the last seven days and the week and month starts, the app language and how many mails are selected (not which ones). Never mails, senders, subjects, contacts or addresses.
  - The answer only says what to do; people, folders and mails are found on the device. An answer is refused whole when it names a person, address, folder or well-known folder (inbox, trash, junk, drafts, sent, archive, in English or French) the user did not type, an action the app does not support, or more than 5 commands. The model can say a request is out of scope (replies, events, tasks).
  - Limits: at most 2000 mails per step; at most 10 drafts sent at once (each listed with its subject and recipients); emptying a folder is refused above 2000 mails, and refused when the folder received mail after the steps were shown. A delete of mail already in the trash, or of drafts, is shown as deleted for good, with the count.
  - Searching: words are found with or without their accents and capitals, in the subject, the preview and the sender's name or address ("reunion" finds "Réunion" and "RÉUNION"). The steps keep the words as typed; the mail list's search opens with the words as the mails write them, with "_" for a letter they write in different ways ("R_union").
  - Confirmation: steps that send, delete for good or empty a folder ask a second time; Yes and Continue do nothing for 600 ms after they appear. The focus starts on No on Windows and on the bubble on Linux. "Cancel" stays visible while the request is read.
  - After the steps ran, "Remember that “Paul” means Paul Martin?" can follow: the result stays above the question, Enter answers neither Yes nor No, and a new request closes the question unanswered.
  - Settings: "Provider for Wino Assistant", "Typing shortcut", "Bubble position" (not on Linux: Wayland lets the compositor place the bubble), "How Wino answers". "Voice shortcut" and "Microphone" show only once dictation exists (not yet). "Run requests without asking" is gone on Windows and Linux.
  - Windows: the bubble exists for the app's whole life, with or without the tray icon; it opens beside the tray icon when there is one.
- **Where:**
  - Windows: Settings > Wino Intelligence > "Wino Assistant", plus the global shortcut.
  - macOS: the settings page exists, but no screen chooses the assistant's provider or shows the agreement, so the assistant stays off.
  - Linux: Settings > Wino Intelligence > "Wino Assistant". The desktop owns the keys (GlobalShortcuts portal): Wino proposes Ctrl+Alt+A to type, the page shows the key the desktop assigned, a switch and "Change in system settings"; the voice key is bound only once dictation exists. Without the portal the same key works while Wino Mail is in front.
  - iPhone, iPad, Android: not available.
- **Needs:** An AI provider (see [AI providers](#ai-providers)) chosen for the assistant and agreed to. Tried only against a local imitation of an OpenAI-compatible server, not yet against a real model; screens not seen running.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/VoiceControlSettingsPage.xaml`, `src/Wino.Mail.WinUI/Services/Voice/AssistantBubbleOwner.cs`, `src/Wino.Mail.MacOS/AppDelegate.Voice.cs`, `src/Wino.Mail.Linux/Infrastructure/Voice/`, `src/Wino.Mail.Linux/Views/Settings/Intelligence/VoiceControlSettingsPage.cs`, `src/Wino.Services/Intelligence/AssistantProviderService.cs`, `src/Wino.Services/Intelligence/ProviderReadingClient.cs`, `src/Wino.Services/Intelligence/AssistantReadingPrompts.cs`, `src/Wino.Services/Intelligence/AssistantReadingAnswers.cs`, `src/Wino.Agent.Runtime/Session/AgentSession.cs`; details in [mail-intelligence.md](mail-intelligence.md#wino-assistant)

### What Wino remembers
- **What:** The assistant's memory of people, accounts, folders and defaults. You can review it, "Forget" items, and "Delete everything". The memory stays on this device.
- **Where:** Windows, macOS and Linux: Settings > Wino Intelligence > Wino Assistant > "What Wino remembers".
- **Needs:** An AI provider with the assistant.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/VoiceBrainPage.xaml`, `src/Wino.Mail.Linux/Views/Settings/Intelligence/VoiceBrainPage.cs`

---

## Local AI

### AI Features
- **What:** One switch, "AI Features" ("Wino's own small language model ran on your machine to provide better user experience across the app"), on by default. It turns Wino's on-device models on or off; today it covers the attachment content check, the dates found in messages and the checks when you send. The text model is built into the app and reads all seven supported languages (English, Turkish, German, Russian, Spanish, French and Italian) at once, so there is no language choice and nothing is downloaded. Nothing is sent to a server and there is no consent dialog. When the device cannot run the models the card shows "AI Features aren't supported on this device." (warning) or "AI Features couldn't start on this device." (error), and the switch is disabled.
- **Where:**
  - Windows: Settings > General > General > "AI Features".
  - Linux (x64): Settings > General > "AI Features".
  - macOS (Apple silicon): Settings > General > "AI Features". Intel Macs have no card.
  - iPhone and iPad: no switch; the device runs the attachment content check.
  - Android: no.
- **Needs:** A device that can run ONNX Runtime: Windows x64 or ARM64, macOS on Apple silicon, Linux x64, iPhone and iPad. The models ship inside the app (`Models/Nlu` for the text model, about 37 MB, and `Models/Magika`); Android ships neither. Opening the page starts the runtime once, so a device that cannot run it shows the message right away. Turning the switch off unloads the models; Windows also unloads them when it reports high memory use, and macOS when the system reports memory pressure.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AppPreferencesPage.xaml`, `src/Wino.Mail.MacOS/Views/Settings/AppPreferencesPageViewController.cs`, `src/Wino.Mail.Linux/Views/Settings/AppPreferencesPage.cs`, `src/Wino.Mail.Rendering.Apple/MailEngineMemoryPressure.cs`, `src/Wino.Mail.ViewModels/AppPreferencesPageViewModel.cs`, `src/Wino.Services/LocalAi/WinoAiServices.cs`, `src/Wino.Services/LocalAi/LocalAiAvailability.cs`, `src/Wino.Services/LocalAi/WinoAiRuntimeState.cs`, `src/Wino.Services/LocalAi/LocalAiService.cs`, `src/Wino.Mail.WinUI/App.LocalAi.cs`, the Wino.AI packages (repository Wino-AI)

### Smart labels on this device
- **What:** Wino's local model reads every mail whose content is downloaded, once, and stores what it found: the smart labels Finance, Newsletter, Receipt, Security, Shipping, Social and Travel, and the dates, times, people and places in the current message. The mail list shows the labels as the same chips Wino Intelligence uses; when Intelligence later processes a message, its labels replace the local ones. Mail Wino Intelligence is going to classify gets no local labels, only its dates, people and places: that is mail in a folder under "What gets indexed" of an account with Smart Labels indexing on and "New mail" set to "Automatic", while the subscription is active and its monthly allowance is not used up. On-demand accounts, other folders and users without Intelligence keep local labels; when indexing is turned off, a folder leaves the selection or the subscription or allowance ends, the next catch-up pass gives that mail its local labels. Mail already on the device is read by a catch-up pass a few minutes after the app starts (and once more after an app update brings a new model); new mail is read about 10 seconds after it is downloaded, in batches. The model is loaded only while a batch runs and is dropped when the batch ends; opening a mail that was read never loads it again. Important, priority and the daily briefing stay with Wino Intelligence. With a model that has the action heads (after pack-v13), mail the model says needs action (required, or required under a condition) gets the Action label, shown as a chip with the action as a short verb ("Sign", "Reply", "Verify"…; "Action required" when the model is unsure of the type and for pay, update details and approve, which misled on real mail; tooltip "Action required: Sign"), in warning colours when the action is required. A mail with a one-time code the model is sure of shows a "Copy code" chip (copy glyph) in place of the action chip, or first among its labels when it has no action; the chip only shows that there is a code (list chips cannot be clicked) and the reader header's Copy code button copies it. Mail the model thinks is spam, a scam or phishing shows only a "Potential junk" chip (shield glyph, warning colours) and no other chip. Both apply only to mail with local labels; Intelligence's labels show as before. Settings > (account) > Mail classification has a "Potential junk" switch beside the other indicators (on by default); turning it off hides the junk chip, and junk mail then shows no chips.
- **Where:**
  - Windows: the mail list rows.
  - macOS (Apple silicon) and Linux: the mail list rows (pending check).
  - iPhone and iPad: only mail that is opened; pending check.
  - Android: no.
- **Needs:** AI Features on and the local model on the device; no Wino Intelligence. IMAP, Gmail and Outlook accounts (Exchange and POP3 mail has no message identity for the store). Turning AI Features off hides the local chips without deleting them.
- **Code:** `src/Wino.Services/LocalAi/LocalMailAnalysisService.cs`, `src/Wino.Services/MailIntelligenceStore.cs`, `src/Wino.Services/MailService.cs` (`HydrateIntelligenceMetadataAsync`), `src/Wino.Services/LocalAi/LocalMailLabels.cs` (`LocalMailAction`), `src/Wino.Mail.ViewModels/Data/MailIntelligenceTileFactory.cs`, `src/Wino.Mail.ViewModels/Intelligence/WinoIntelligenceHeaderPresenter.cs` (`VerificationCode`), `src/Wino.Mail.ViewModels/MailListPageViewModel.cs`, `src/Wino.Mail.ViewModels/Helpers/StoredInsightPlacement.cs`, `src/Wino.Mail.Rendering/EngineMailMessageReader.Insights.cs`

### Dates found in messages
- **What:** After a message is drawn, Wino shows the dates its local model found in the message, with the time the message was sent as "now" ("Friday" is the Friday after it was sent). A downloaded mail is read once and its dates are stored (see [Smart labels on this device](#smart-labels-on-this-device)); only the current message is read, so dates in quoted history are not underlined. A message opened from a file is read when it is shown. Dates, times and ranges it is fairly sure of (50% or more) are underlined (Settings > Mail > Rendering > "Dates in messages"). A time written next to a day belongs to it and is underlined with it as one date ("Friday at 3pm"); a time written alone falls on the day the message was sent; "in 10 minutes" is not underlined. Clicking or right-clicking one shows the date ("Friday, December 11, 2026, 3:00 PM", a range "… – …") with "Add to calendar", "Create task" and "Copy". Add to calendar opens a new event: the whole days of a date or range, or the time with the written end, else one hour.
- **Where:**
  - Windows: the reading pane and pop-out reader.
  - macOS (Apple silicon): the reading pane and pop-out reader.
  - Linux: the reading pane and pop-out reader.
  - iPhone, iPad and Android: no (no local model; there is no rule-based fallback).
- **Needs:** AI Features on, the local model on the device, and "Dates in messages" on.
- **Code:** `src/Wino.Mail.Rendering/EngineMailMessageReader.Insights.cs`, `src/Wino.Mail.ViewModels/Helpers/DetectedDateMapping.cs`, `src/Wino.Mail.ViewModels/MailRenderingPageViewModel.ActionCards.cs`, `src/Wino.Mail.WinUI/Views/Mail/MailRenderingPage.Insights.cs`, `src/Wino.Mail.MacOS/Views/Mail/MailRenderingPageViewController.ContextMenu.cs`, `src/Wino.Mail.Linux/Views/Mail/MailReaderView.ContextMenu.cs`

### Suggestion pills
- **What:** While you type, the local model reads the text and shows what it found as pills, about half a second after you stop typing. The model loads when the box gets focus (Windows) and is dropped 30 seconds after the last use. A pill is off until you click it; nothing changes on its own. A pill that is on shows a checkmark and a filled accent background; one that is off is an outline. New pills pop in as they appear; pills still found after more typing stay put.
  - To Do quick add: the due date and time, the repeat, and Important. The pills that are on set the new task's due date (with its time as the reminder), repeat and priority, and their words leave the title ("Call the bank tomorrow at 8 PM every week important" becomes "Call the bank every week", Important, due tomorrow at 8:00 PM).
  - Quick event popup: "When" (the day and time, a range or a length) and "Location". Clicking fills the popup's date, start and end time or Location; clicking again puts the earlier values back. The pill's words leave the title when you save or choose More details.
- **Where:**
  - Windows: To Do > above the "Add a task" box; Calendar > quick event popup, above "Event name". The pill colours come from the selected theme.
  - macOS (Apple silicon): the same two places, in the accent colour.
  - Linux: the same two places, in the accent colour.
  - iPhone, iPad and Android: no.
- **Needs:** AI Features on and the local model on the device.
- **Code:** `src/Wino.Mail.ViewModels/Suggestions/SuggestionPillSet.cs`, `src/Wino.Mail.ViewModels/ToDoPageViewModel.QuickAddPills.cs`, `src/Wino.Mail.ViewModels/Calendar/CalendarPageViewModel.QuickEventPills.cs`, `src/Wino.Mail.WinUI/Controls/SuggestionPillBar.xaml`, `src/Wino.Mail.WinUI/Styles/WinoPill.xaml`

### Suggestion chips
- **What:** One strip of chips above the body of a message or a draft, for what the local model found. The whole chip is the click target and the icon at its end says what a click does. Nothing is created, filled or set until you click.
  - Reader: "Meeting" (a meeting request with a day and a time or place), "Deadline" (a deadline, or a day with by, before or until), "Follow up" (a request with a day and nothing to attend, such as "let me know in a week"), "Payment" (an amount with a day; the task is "Pay 49.00 EUR") and "Flight" (a flight number with a day) end in a chevron and open a menu with "Add to calendar" and "Create task" (Flight: "Add to calendar" only), then "Dismiss". "Add to calendar" opens the new event filled in; "Create task" opens the task dialog with the lists of the message's account. "Code", "Tracking" and "Order" end in a copy icon; a click copies the value and the icon is a check for two seconds.
  - Composer: read from your own text, one sentence at a time, about a second after you stop typing. "Meeting" ("Add to calendar after sending") and "You promised" ("Create task after sending") end in a chevron; picking an item only chooses it (the chip shows a check, picking it again clears it). When the server has taken the message, Wino creates the event in the default calendar and the task in the default list of the sending account, with the subject, the day and time and a place it found, no attendees, and no message. With Send later the event and the task are created when you schedule the message. A failed or undone send creates nothing. "Remind me if no reply by" ends in a bell: one click turns on the follow-up reminder for that day, a second click turns it off. "Attachment" ("Nothing is attached yet") opens the file picker.
  - Only the account of the message or the draft counts: without a task list in that account there is no "Create task", without a calendar it can write to no "Add to calendar", and a chip with nothing left is not shown.
  - At most three chips. Messages with an unsubscribe header get codes, numbers and flights only; a message with an invitation gets no meeting chip; days in the past offer nothing. "Dismiss" is the last menu item, and a right-click (or Shift+F10) on a chip without a menu; "Dismiss all" is at the end of the strip. A dismissed chip stays away for that message.
- **Where:**
  - Windows: the reading pane and pop-out reader, and the composer.
  - macOS (Apple silicon): the reader, under the sender block, and the composer, above the body. The chip menus are pop-up menus; a right-click or Control-click on any chip shows its menu with "Dismiss".
  - Linux: the reader, under the sender block, and the composer, above the body. A right-click, a long press, the Menu key or Shift+F10 on a chip shows its menu with "Dismiss".
  - iPhone, iPad and Android: no.
- **Needs:** AI Features on and available, and the local model on the device. Task items need To Do on with a list, and calendar items need Calendar on with a writable calendar, in the account of the message.
- **Code:** `src/Wino.Mail.ViewModels/Suggestions/MailSuggestion.cs`, `src/Wino.Mail.ViewModels/Suggestions/MailSuggestionBuilder.cs`, `src/Wino.Mail.ViewModels/Suggestions/SuggestionDismissals.cs`, `src/Wino.Mail.ViewModels/Suggestions/AfterSendSuggestionActions.cs`, `src/Wino.Mail.ViewModels/Links/ConnectedItemsCoordinator.Suggestions.cs`, `src/Wino.Mail.ViewModels/MailRenderingPageViewModel.Suggestions.cs`, `src/Wino.Mail.ViewModels/ComposePageViewModel.Suggestions.cs`, `src/Wino.Mail.WinUI/Controls/MailSuggestionPresenter.xaml`, `src/Wino.Mail.MacOS/Views/Mail/MailSuggestionStrip.cs`, `src/Wino.Mail.Linux/Views/Mail/MailSuggestionStrip.cs`

### Checks when you send
- **What:** In the mail composer the local model reads your own text (not the quoted message or the signature).
  - Dates and times you write get a dotted underline about half a second after you stop typing. Right-clicking one shows the date with "Add to calendar" (a new event with the subject; the draft is saved first) and "Create task".
  - At Send, when the text mentions an attachment and nothing is attached (pictures in the text do not count), "Check before sending" lists "No attachment" ("The message mentions an attachment, but nothing is attached.") with "Attach files"; "Send anyway" sends.
- **Where:** Windows, macOS (Apple silicon) and Linux: the composer. iPhone, iPad and Android: no.
- **Needs:** AI Features on, and the local model on the device. The attachment check also needs Settings > Mail > Rendering > "Check before sending".
- **Code:** `src/Wino.Mail.Rendering/EngineMailEditorSession.Analysis.cs`, `src/Wino.Mail.ViewModels/ComposePageViewModel.LocalAi.cs`, `src/Wino.Mail.ViewModels/ComposePageViewModel.DraftChecks.cs`, `src/Wino.Mail.WinUI/Rendering/EngineMailEditorView.ContextMenu.cs`, `src/Wino.Mail.WinUI/Dialogs/DraftCheckDialog.xaml`, `src/Wino.Mail.WinUI/ShellWindow.xaml.cs` (keyed info bar), `src/Wino.Mail.MacOS/Views/Mail/Compose/MacEngineEditor.ContextMenu.cs`, `src/Wino.Mail.MacOS/Infrastructure/AppKitDialogService.Rendering.cs`, `src/Wino.Mail.MacOS/Infrastructure/MacInfoBarMessageRelay.cs`, `src/Wino.Mail.MacOS/Infrastructure/InlineInfoBarPresenter.cs`

---

## Notifications

### Mail, calendar and To Do notifications
- **What:** Alerts for new mail, calendar reminders and to-do reminders. Options:
  - "Notify for", "Show in the notification".
  - "Include shared mailboxes", under "Notify for" (on by default): new mail in an Outlook shared mailbox or in an IMAP folder another user shares follows "Notify for" like your own folders (its Inbox counts as an Inbox). When off, shared mail raises no notification.
  - "First quick action", "Second quick action".
  - "Play notification sound".
  - "Default reminder", "Default snooze duration".
  - Per-account overrides ("Use defaults" / "Customise").
  - "Reset notification settings".
  - Each folder chooses on its own, over "Notify for": its context menu in the folder list offers "Notify on new mail" or "Stop notifying". While the folder's choice differs from "Notify for", "Follow account notification settings" brings it back to the account. Junk and Trash folders stay silent under "Notify for" unless the folder opts in; a folder that opts in notifies for all its new mail, even outside the Focused inbox.
- **Where:**
  - All platforms: Settings > General > Notifications.
  - Per account: (account) > Mail > "Notifications".
  - All platforms: the folder's context menu in the folder list.
  - Android uses one notification channel per account, plus calendar and alert channels.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/NotificationSettingsPage.xaml`, `src/Wino.Mail.ViewModels/Common/NotificationSettingsPageViewModel.cs`, `src/Wino.Core.Domain/Models/Notifications/NotificationContentRules.cs`

### Snooze notifications and quiet hours
- **What:** "Snooze all notifications" for 30 minutes, 1 hour, 2 hours, "Rest of the day", "Until tomorrow, 8:00" or "Until I turn it back on". "Quiet hours" set a daily window ("Quiet from", "to", "Repeat on"). "Snooze automatically while presenting" waits while you share your screen (Windows and macOS).
- **Where:**
  - All platforms: Settings > General > Notifications.
  - macOS: also the menu bar companion > "Snooze notifications".
  - Android: "Snooze" is one menu under Pause (Off, then the presets). "Quiet hours" opens its own page, where the switch turns the window on and off.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/NotificationSettingsPage.xaml`

### Hide notification content
- **What:** Notifications for an account show only how many new messages arrived. Sender, subject, preview and event details stay hidden.
- **Where:** (account) > Mail > "Hide notification content" (Account details on mobile).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountMailSettingsPage.xaml`

---

## Desktop integration

### Companion (system tray / menu bar)
- **What:** A small "Wino at a glance" window. It shows calendar events, unread messages (with Mark read and Archive), tasks ("My Day" or "Based on due date") and favorite contacts, and has a "Global companion shortcut".
- **Where:**
  - Windows: Settings > General > Companion; open it from the tray icon.
  - macOS: same page; open it from the menu bar icon. Right-click the icon to open Wino Mail or Wino Calendar.
  - Other platforms: not available.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/CompanionSettingsPage.xaml`, `src/Wino.Mail.MacOS/Infrastructure/MacStatusItemController.cs`

### Widgets and Live Tiles (Windows)
- **What:** Four Windows widgets ("Wino Mail", "Wino Calendar", "Wino To Do", "Wino People") on the Widgets Board, and Live Tiles on the Wino Mail, Wino Calendar and Wino To Do Start entries, each showing its own mode ("Show on the tile": Mail, Calendar, To Do; "Pin to Start" pins Wino Mail). The Mail tile shows the unread count when small or medium, the newest unread mail when wide, and the newest three with sender, subject and preview when large. The "Privacy" setting hides details for accounts that hide notification content.
- **Where:** Windows only: Settings > General > Widgets / Live Tiles.
- **Needs:** The Widgets Board needs Windows 11. Live Tiles show only on Windows 10's Start menu.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/WidgetsLiveTilesSettingsPage.xaml`, `src/Wino.WidgetHost/WinoWidgetProvider.cs`

### Startup and close behavior
- **What:** "Start minimized when you sign in" (launch at sign-in), "App close behavior" (keep running in the tray or menu bar) and "Display Language".
- **Where:**
  - Settings > General > General on every platform.
  - Launch at sign-in: Windows, macOS, Linux.
  - Close behavior: Windows, macOS, Linux. On Linux the tray option appears only where the desktop has a tray (Plasma, GNOME Shell with the AppIndicator extension); the tray icon opens the window on a click and has a menu with "Open", "New Mail" and "Exit".
  - Android's General page has display language only.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AppPreferencesPage.xaml`, `src/Wino.Core.Domain/Models/Settings/SettingAvailability.cs`, `src/Wino.Mail.Linux/Infrastructure/LinuxTray.cs`

### Dock, Services and quick actions
- **What:**
  - macOS: Dock badge and Dock menu (New Mail, New Event, Quick folders). Files dropped on the Dock icon or sent from the Services menu become attachments.
  - iPhone, iPad: home-screen quick actions "New Mail", "New Event", "New Task".
- **Where:** As above.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.MacOS/AppDelegate.Dock.cs`, `src/Wino.Mail.UIKit/Infrastructure/UIKitQuickActionItems.cs`

### Updates and What's New
- **What:** "What's New" shows the highlights of each version. Windows, macOS and Linux show each highlight with a picture of their own app and leave out a highlight their platform does not have; iPhone, iPad and Android show every highlight with the Windows picture. Update options:
  - Windows: none in the app.
  - macOS: "Check for Updates…" (DMG).
  - Linux: none in the app.
- **Where:**
  - Settings > General > About > "What's New", on all platforms.
  - Linux: also the header "More" menu.
- **Needs:** Nothing.
- **Code:** `src/Wino.Services/WhatsNewService.cs` (platform filter and picture lookup), `src/Wino.Mail.WinUI/Assets/WhatsNew` (notes, Windows pictures, `macos/` and `linux/` pictures), `src/Wino.Mail.WinUI/Views/Misc/WhatsNewPage.xaml`, `src/Wino.Mail.MacOS/AppDelegate.Updates.cs`

---

## Personalization

### Themes and appearance
- **What:**
  - "Element Theme" (light, dark, system).
  - "Accent Color" ("Use my system accent color").
  - "Application themes": a gallery, plus "Create custom theme" with a wallpaper and colors.
  - "Icon style" (colorful or monochrome). On Windows and Linux, Colorful shows the folders and the Settings entries on raised colored tiles and the app marks in the mode switcher.
  - "App switcher style".
  - "Window Backdrop" (Windows).
  - "Follow the Plasma colors" (Linux on KDE Plasma): the app takes the accent of Plasma's color scheme, and its colors while the Default theme is selected, and follows their changes.
  - "Folder navigation": "One account at a time" (the default) or "All accounts as a tree". Windows and macOS (an expandable card holding the choice and "Compact account menu"), Linux (two choice cards above "Compact account menu"), Android (a "Folder navigation" row opening the two choices and "Compact account menu"), iPhone and iPad (a choice row directly above it).
  - "Compact account menu": account rows show only the name, in both folder navigation layouts. It sits with the Folder navigation choice on every platform.
- **Where:** All platforms: Settings > General > Personalization. Backdrop is Windows only; "Follow the Plasma colors" shows on KDE Plasma only.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/PersonalizationPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/ApplicationThemeGalleryPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/ApplicationThemeEditorPage.xaml`, `src/Wino.Mail.Linux/Infrastructure/GtkThemeService.Desktop.cs`

### Settings search
- **What:** Search all settings pages by name and keyword.
- **Where:** The Settings search box on Windows, macOS, Android and Linux. iPhone and iPad are unverified.
- **Needs:** Nothing.
- **Code:** `src/Wino.Core.Domain/Models/Settings/SettingsSearchEntry.cs` (`Search`)

---

## Privacy & security

### App lock
- **What:** Wino asks you to unlock each time its window opens, also from the system tray. "Unlock with" offers Windows Hello or a "Wino Mail PIN" (4 to 12 digits). If you forget the PIN, the only way back in is to reset Wino Mail's data. "Read-only notifications" can keep arriving while Wino is locked.
- **Where:**
  - Windows: Settings > General > App lock (Windows Hello or PIN).
  - Linux: Settings > General > App lock (PIN only).
  - macOS, iPhone, iPad, Android: not available.
- **Needs:** Working secure storage on the device.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AppLockPage.xaml`, `src/Wino.Mail.WinUI/Views/AppLockScreenPage.xaml`, `src/Wino.Mail.Linux/Views/AppLock/`

### Attachment safety (Windows)
- **What:** "Check attachments with Windows Security before opening" and "Warn before opening files that can run programs".
- **Where:** Windows only: Settings > Mail > Privacy & security > "Attachments".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/PrivacySecurityPage.xaml`

### Attachment content check
- **What:** Wino checks what an attachment really contains (Magika, on the device). When the content does not match the file's extension, the attachment shows a warning and opening it asks first ("File type doesn't match"). When the check is not available nothing is shown.
- **Where:**
  - Windows: the reading pane, compose, and calendar event details and compose.
  - macOS: compose only, on Apple silicon.
  - iPhone and iPad: compose only.
  - Android and Linux: no.
- **Needs:** AI Features on where the switch exists (Settings > General > General on Windows).
- **Code:** `src/Wino.Services/ContentTypeDetectionService.cs` (Magika from the Wino.AI package), `src/Wino.Services/AttachmentFileService.cs`, `src/Wino.Mail.ViewModels/Common/Attachments/AttachmentViewModelBase.cs`

### Privacy & security page
- **What:** Remote content, sender rules, links, sender address display, read receipts and attachments in one place. There are also links to "Notification content", "Signatures & encryption" and Wino Intelligence privacy.
- **Where:** All platforms: Settings > Mail > Privacy & security.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/PrivacySecurityPage.xaml`

### Credential storage
- **What:** Account passwords and tokens are stored in the system's secure storage:
  - Windows: DPAPI.
  - macOS, iPhone, iPad: Keychain.
  - Linux: the Secret Service (libsecret). If no keyring is running, Wino shows a "keyring unavailable" alert.
  - Android: unverified.
- **Where:** Not a setting.
- **Needs:** Linux needs a Secret Service keyring.
- **Code:** `src/Wino.Platform.Linux/` (`LibsecretSecureItemStore.cs`), `src/Wino.Platform.Apple/`

---

## Keyboard shortcuts

### Keyboard shortcuts
- **What:** Configurable shortcuts per mode. You can add, edit, turn off or delete them, and "Reset to Defaults". Ctrl is Cmd on the Mac.
  - **Mail defaults:**
    - Ctrl+N new mail
    - Ctrl+Shift+A archive
    - Ctrl+U read/unread
    - Ctrl+Shift+G flag
    - Ctrl+Shift+V move
    - Ctrl+R reply
    - Ctrl+Shift+R reply all
    - Ctrl+Enter send
    - Ctrl+Shift+T create task from mail
    - Delete deletes
  - **Calendar, People, To Do defaults:** Ctrl+N new event / contact / task, Delete deletes.
  - **Fixed shortcuts:**
    - Ctrl+F find in the open message.
    - Ctrl+Shift+V pastes plain text in the composer (Windows).
    - Right and Left expand and collapse a conversation in the message list; Right on an expanded conversation moves to its first message, and Left on a message moves back to its conversation (Windows).
    - Cmd+, opens Settings on macOS; Ctrl+comma on Linux.
    - Cmd+1 to Cmd+4 switch modes on macOS.
    - Opt+Cmd+F searches on macOS.
  - **Global shortcuts** (Windows, macOS): the companion shortcut and the Wino Assistant typing shortcut; the voice shortcut only once dictation exists. On Linux the typing shortcut (Ctrl+Alt+A) goes through the desktop's GlobalShortcuts portal and also works as a fixed key while Wino Mail is in front.
- **Where:**
  - Windows, macOS, Linux, iPad: Settings > General > Keyboard Shortcuts.
  - iPhone, Android: not available.
- **Needs:** A hardware keyboard.
- **Code:** `src/Wino.Services/KeyboardShortcutService.cs`, `src/Wino.Mail.WinUI/Views/Settings/KeyboardShortcutsPage.xaml`, `src/Wino.Mail.Linux/Infrastructure/LinuxKeymap.cs`

### Command palette
- **What:** A search box over the app, opened with Ctrl+Shift+O (Cmd+Shift+O on the Mac) while Wino Mail is in front. The same shortcut or a click outside closes it.
  - **Empty box:** "Pinned" (up to 8, in your order), "Recent" (the 3 last used), then "Suggested": each account with up to 3 folders (Inbox, then your most used and pinned folders, in folder pane order), then "Go to", "Quick actions", "Create" and "Settings". 20 items at most.
  - **Typing:** every match. Folders are grouped under their account; typing an account's name lists its special and pinned folders first. Letters in order also match from three letters ("inbx"). Pinned and often used items rank higher.
  - **Dates:** "today", "tomorrow", a weekday, "next friday", "dec 25", "25 dec" or 2026-12-25 adds "Open …", which shows that day in Calendar.
  - **Wino Assistant:** from three letters, "Ask Wino Assistant: “…”" opens the assistant with the text, when the assistant has a provider agreed to and its switch is on.
  - **Prefixes:** `>` quick actions, modes and create items; `@` folders; `#` settings pages and settings.
  - **Quick actions:** dark or light theme, element theme, conversation threading, preview text, mail spacing, mark as read, calendar view, display language, pause notifications for 1 hour, synchronize all accounts, lock Wino now, show today in Calendar, What's new, open the logs folder. Switches flip in place and the palette stays open; a choice opens an inline list that applies at once.
  - **Keys:** Up and Down move, Enter runs, Esc clears the text and then closes, Tab on a folder limits the search to its account, Ctrl+P (Cmd+P) pins or unpins, Alt+Up and Alt+Down (Option on the Mac) reorder pins.
  - Items that cannot run now stay listed and the footer says why (the theme switch under a theme that sets its own mode, Lock Wino now without an app lock).
- **Where:**
  - Windows, macOS, Linux: Settings > General > Command palette ("Command palette" switch, "Shortcut", "Reset to default", "Clear history"). Clearing the history keeps pins.
  - iPhone, iPad, Android: not available.
- **Needs:** A hardware keyboard.
- **Code:** `src/Wino.Mail.ViewModels/CommandPalette/`, `src/Wino.Services/CommandPaletteUsageService.cs`, `src/Wino.Core.Domain/Models/Settings/SettingsSearchEntry.cs` (`GetSearchEntries`)

---

## Troubleshooting

### Logs and diagnostics
- **What:** "Enable Logs", then "Share" to send them to support with your "Diagnostic ID". The About page also has a link to the GitHub repository; Windows and Linux no longer show the Discord link.
- **Where:** All platforms: Settings > General > About > "Diagnostics".
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Settings/AboutPage.xaml`

### Per-account protocol logs
- **What:** See "Protocol diagnostics" under Accounts.
- **Where:** (account) > Troubleshooting (Account details on mobile).
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Account/AccountTroubleshootingPage.xaml`

### Sign-in problems and app passwords
- **What:**
  - An account that needs attention shows "Fix sign-in".
  - Providers that block normal passwords need an app password: iCloud, Yahoo Mail, AOL, AT&T Mail, Fastmail, Mail.ru, Yandex, Zoho.
  - Some need a setting changed at the provider first: GMX, Mail.com and WEB.DE need IMAP turned on; Comcast needs third-party access allowed.
  - NetEase 163 and QQ Mail need an authorization code; T-Online needs a separate email password; Proton Mail needs Proton Mail Bridge.
  - Setup shows the hint and a help link for the provider.
  - A server with an untrusted certificate shows a certificate trust prompt.
- **Where:** Add account and "Sign-in and servers".
- **Needs:** Nothing.
- **Code:** `src/Wino.Services/Configuration/known-imap-providers.json` (`setupHint`, `appPasswordHelpUrl`), `src/Wino.Mail.WinUI/Views/SpecialImapCredentialsPage.xaml`

### Sync problems
- **What:**
  - A folder that doesn't sync shows "Disabled Folder: This folder is disabled for synchronization."; turn it back on in "Customize folder list" / "Synchronize".
  - "Can't find what you are looking for? Try online search." searches the server.
  - After three failed synchronizations in a row, the account's row in the folder list says "Not synchronizing since …" in place of its address (Linux, iPad and Android; on Linux the tooltip gives the reason). The account page shows the state with "Last synchronized: …", or "New mail arrives live" while the server reports mail as it comes in (Windows, macOS and Linux).
- **Where:** The message list, the folder list, the account page, Settings > General > Notifications, and the account's Mail page.
- **Needs:** Nothing.
- **Code:** `src/Wino.Mail.WinUI/Views/Mail/MailListPage.xaml`, `src/Wino.Mail.WinUI/Views/Settings/NotificationSettingsPage.xaml`, `src/Wino.Core.Domain/Models/Synchronization/MailSyncHealth.cs`, `src/Wino.Mail.ViewModels/Data/MailSyncHealthText.cs`
