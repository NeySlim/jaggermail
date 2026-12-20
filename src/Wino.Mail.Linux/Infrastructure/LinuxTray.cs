using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Platform.Linux.Desktop;
using Wino.Platform.Linux.Notifications;

namespace Wino.Mail.Linux.Infrastructure;

/// <summary>
/// The tray icon of the running app: shown while the close behaviour is "run in the background with tray icon" and the
/// desktop has a tray, with the unread total as its description and a red dot while an account that feeds the tray has
/// unread mail. A click opens the window; the menu opens it, starts a new mail or quits.
/// </summary>
internal sealed class LinuxTray
{
    public const string IconName = Program.IconName + "-symbolic";
    public const string UnreadIconName = Program.IconName + "-unread-symbolic";

    private readonly LinuxStatusNotifierItem _item;
    private readonly LinuxUnreadBadge _badge;
    private readonly IPreferencesService _preferences;
    private readonly IDispatcher _dispatcher;

    private LinuxTray(IServiceProvider services, Action<string?> open, Action compose, Action quit)
    {
        _item = services.GetRequiredService<LinuxStatusNotifierItem>();
        _badge = services.GetRequiredService<LinuxUnreadBadge>();
        _preferences = services.GetRequiredService<IPreferencesService>();
        _dispatcher = services.GetRequiredService<IDispatcher>();

        _item.Activated += open;
        _item.HostChanged += Sync;
        _badge.Changed += Sync;
        _preferences.PropertyChanged += OnPreferenceChanged;
        _item.SetMenu(
        [
            new LinuxTrayMenuItem(Translator.SystemTrayMenu_ShowWino, () => open(null), Program.IconName),
            new LinuxTrayMenuItem(Translator.MenuNewMail, compose, "mail-message-new"),
            LinuxTrayMenuItem.Separator,
            new LinuxTrayMenuItem(Translator.SystemTrayMenu_ExitWino, quit, "application-exit"),
        ]);
        _item.Start();
        Sync();
    }

    public static LinuxTray Start(IServiceProvider services, Action<string?> open, Action compose, Action quit) => new(services, open, compose, quit);

    private void OnPreferenceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(IPreferencesService.AppCloseBehavior)) _ = _dispatcher.ExecuteOnUIThread(Sync);
    }

    private void Sync()
    {
        var count = _badge.LauncherCount;
        _item.SetState(ForkBranding.Mail,
            count > 0 ? string.Format(CultureInfo.CurrentCulture, Translator.UnreadBadges_Account_UnreadFormat, count) : null,
            _badge.Snapshot.IsTrayIconIndicatorVisible ? UnreadIconName : IconName);
        if (_preferences.AppCloseBehavior == AppCloseBehavior.RunInBackgroundWithTrayIcon && _item.IsHostAvailable) _item.Show();
        else _item.Hide();
    }
}
