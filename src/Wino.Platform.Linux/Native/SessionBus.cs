namespace Wino.Platform.Linux.Native;

/// <summary>The shared session bus connection, which is also GApplication's, and the bus's own name methods.</summary>
internal static class SessionBus
{
    private const string Bus = "org.freedesktop.DBus";
    private const string BusPath = "/org/freedesktop/DBus";
    private const int TimeoutMilliseconds = 3000;

    public static Gio.DBusConnection Connection() => Gio.Functions.BusGetSync(Gio.BusType.Session, null);

    public static bool HasOwner(Gio.DBusConnection connection, string name)
        => connection.CallSync(Bus, BusPath, Bus, "NameHasOwner", GLib.Variant.NewTuple([GLib.Variant.NewString(name)]),
            GLib.VariantType.New("(b)"), Gio.DBusCallFlags.None, TimeoutMilliseconds, null).GetChildValue(0).GetBoolean();

    /// <summary>True when this connection now owns the name (flag 4: do not queue for it).</summary>
    public static bool RequestName(Gio.DBusConnection connection, string name)
        => connection.CallSync(Bus, BusPath, Bus, "RequestName", GLib.Variant.NewTuple([GLib.Variant.NewString(name), GLib.Variant.NewUint32(4)]),
            GLib.VariantType.New("(u)"), Gio.DBusCallFlags.None, TimeoutMilliseconds, null).GetChildValue(0).GetUint32() is 1 or 4;

    public static void ReleaseName(Gio.DBusConnection connection, string name)
        => connection.CallSync(Bus, BusPath, Bus, "ReleaseName", GLib.Variant.NewTuple([GLib.Variant.NewString(name)]),
            GLib.VariantType.New("(u)"), Gio.DBusCallFlags.None, TimeoutMilliseconds, null);

    /// <summary>Calls back with the new owner of the name, empty when it left the bus.</summary>
    public static uint WatchOwner(Gio.DBusConnection connection, string name, Action<string> ownerChanged)
        => DBusSignals.Subscribe(connection, Bus, Bus, "NameOwnerChanged", BusPath,
            parameters => ownerChanged(parameters.GetChildValue(2).GetString(out _)), name);
}
