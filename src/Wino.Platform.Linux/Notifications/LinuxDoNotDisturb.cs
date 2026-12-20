namespace Wino.Platform.Linux.Notifications;

/// <summary>
/// Whether the notification server is in Do Not Disturb, from the <c>Inhibited</c> property that Plasma's server has on
/// <c>org.freedesktop.Notifications</c>. The server already holds the banners back then; the app asks so that it does
/// not play its own sound over it. A server without the property (GNOME Shell) reads as not disturbed. Any thread.
/// </summary>
public static class LinuxDoNotDisturb
{
    private const string Notifications = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";

    public static bool IsActive()
    {
        try
        {
            var reply = Native.SessionBus.Connection().CallSync(Notifications, ObjectPath, "org.freedesktop.DBus.Properties", "Get",
                GLib.Variant.NewTuple([GLib.Variant.NewString(Notifications), GLib.Variant.NewString("Inhibited")]),
                GLib.VariantType.New("(v)"), Gio.DBusCallFlags.None, 500, null);
            var value = reply.GetChildValue(0).GetVariant();
            return value.GetTypeString() == "b" && value.GetBoolean();
        }
        catch (GLib.GException)
        {
            return false;
        }
    }
}
