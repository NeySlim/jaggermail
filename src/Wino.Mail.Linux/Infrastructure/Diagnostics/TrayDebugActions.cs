#if DEBUG
using Microsoft.Extensions.DependencyInjection;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Badges;
using Wino.Platform.Linux.Desktop;
using Wino.Platform.Linux.Notifications;

namespace Wino.Mail.Linux.Infrastructure.Diagnostics;

/// <summary>
/// <c>debug-tray</c> <c>as</c>: state (the tray host, the icon and its description, the task bar number, the close
/// behaviour), badge &lt;n&gt; (shows n unread from one made-up account in the task bar and the tray until the next real
/// update), refresh (the real totals), mode tray|background|quit (the close behaviour preference). One log line
/// <c>Debug action debug-tray &lt;verb&gt;: &lt;result&gt;</c>; a last argument ending in .txt also receives it.
/// </summary>
internal static class TrayDebugActions
{
    public static void Register(Adw.Application application, Func<IServiceProvider?> services)
    {
        var action = Gio.SimpleAction.New("debug-tray", GLib.VariantType.New("as"));
        action.OnActivate += (sender, args) => _ = RunAsync(services, args.Parameter?.GetStrv(out _) ?? []);
        application.AddAction(action);
    }

    private static async Task RunAsync(Func<IServiceProvider?> services, string[] arguments)
    {
        var verb = arguments.Length > 0 ? arguments[0] : string.Empty;
        string? path = arguments.Length > 1 && arguments[^1].EndsWith(".txt", StringComparison.Ordinal) ? arguments[^1] : null;
        var rest = arguments.Length > 1 ? arguments[1..(path is null ? arguments.Length : arguments.Length - 1)] : [];
        string result;
        try
        {
            var provider = services() ?? throw new InvalidOperationException("no services");
            var badge = provider.GetRequiredService<LinuxUnreadBadge>();
            var preferences = provider.GetRequiredService<IPreferencesService>();
            switch (verb)
            {
                case "badge":
                    var count = rest.Length > 0 && int.TryParse(rest[0], out var parsed) ? parsed : 0;
                    badge.Show(new UnreadBadgeSnapshot([new AccountUnreadBadge(Guid.Empty, count, true, true, true, [])]));
                    break;
                case "refresh":
                    await provider.GetRequiredService<INotificationBuilder>().UpdateTaskbarIconBadgeAsync();
                    break;
                case "mode":
                    preferences.AppCloseBehavior = (rest.Length > 0 ? rest[0] : string.Empty) switch
                    {
                        "tray" => AppCloseBehavior.RunInBackgroundWithTrayIcon,
                        "background" => AppCloseBehavior.RunInBackgroundWithoutTrayIcon,
                        "quit" => AppCloseBehavior.Terminate,
                        _ => throw new ArgumentException("mode tray|background|quit"),
                    };
                    // The tray follows the preference on the next main loop turn.
                    await Task.Delay(100);
                    break;
                case "state":
                    break;
                default:
                    throw new ArgumentException("verbs: state, badge <n>, refresh, mode tray|background|quit");
            }
            var item = provider.GetRequiredService<LinuxStatusNotifierItem>();
            result = $"host={item.IsHostAvailable} visible={item.IsVisible} icon={item.IconName} description='{item.Description}' "
                + $"launcher={badge.LauncherCount} close={preferences.AppCloseBehavior}";
        }
        catch (Exception exception)
        {
            result = "error: " + exception.Message;
            Serilog.Log.Error(exception, "Debug action debug-tray {Verb} failed.", verb);
        }
        Serilog.Log.Information("Debug action debug-tray {Verb}: {Result}", verb, result);
        if (path is not null) DebugActions.WriteText(path, result);
    }
}
#endif
