using Wino.Core.Domain.Models.Badges;
using Wino.Platform.Linux.Native;

namespace Wino.Platform.Linux.Notifications;

/// <summary>
/// The unread totals that leave the window: the number on the app's icon in a task bar or dock, and the state the tray
/// icon reads. The number goes out as the <c>com.canonical.Unity.LauncherEntry</c> signal, which Plasma's task manager,
/// Ubuntu Dock and Dash to Dock read; no desktop answers it, so a desktop that ignores it shows nothing. Main thread only.
/// </summary>
public sealed class LinuxUnreadBadge
{
    private const string Interface = "com.canonical.Unity.LauncherEntry";
    private const string ListenerName = "com.canonical.Unity";
    private const string ObjectPath = "/app/jaggermail/Mail/LauncherEntry";

    private bool _watching;

    public UnreadBadgeSnapshot Snapshot { get; private set; } = UnreadBadgeSnapshot.Empty;

    /// <summary>The last number sent, for diagnostics.</summary>
    public int LauncherCount { get; private set; }

    public event Action? Changed;

    public void Show(UnreadBadgeSnapshot snapshot)
    {
        Snapshot = snapshot;
        LauncherCount = Math.Max(0, snapshot.TaskbarUnreadCount);
        Send();
        Changed?.Invoke();
    }

    private void Send()
    {
        try
        {
            var connection = SessionBus.Connection();
            if (!_watching)
            {
                _watching = true;
                // Plasma's shell owns this name; a shell that restarts has forgotten the number.
                SessionBus.WatchOwner(connection, ListenerName, owner =>
                {
                    if (owner.Length > 0) Send();
                });
            }
            var properties = GLib.Variant.NewArray(GLib.VariantType.New("{sv}"),
            [
                Entry("count", GLib.Variant.NewInt64(LauncherCount)),
                Entry("count-visible", GLib.Variant.NewBoolean(LauncherCount > 0)),
            ]);
            connection.EmitSignal(null, ObjectPath, Interface, "Update",
                GLib.Variant.NewTuple([GLib.Variant.NewString("application://" + LinuxAppIdentity.DesktopEntryName), properties]));
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The unread number could not be sent to the task bar.");
        }
    }

    private static GLib.Variant Entry(string key, GLib.Variant value) => GLib.Variant.NewDictEntry(GLib.Variant.NewString(key), GLib.Variant.NewVariant(value));
}
