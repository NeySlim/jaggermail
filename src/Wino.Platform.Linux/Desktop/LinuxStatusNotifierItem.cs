using Wino.Platform.Linux.Native;

namespace Wino.Platform.Linux.Desktop;

/// <summary>One entry of the tray menu; <see cref="Separator"/> is the line between two groups.</summary>
public sealed record LinuxTrayMenuItem(string? Label, Action? Activated, string? IconName = null)
{
    public static LinuxTrayMenuItem Separator { get; } = new(null, null);
}

/// <summary>
/// The tray icon: an <c>org.kde.StatusNotifierItem</c> with its menu as <c>com.canonical.dbusmenu</c>, the pair that
/// Plasma, the AppIndicator extension of GNOME Shell, Cinnamon, Xfce and the bars of wlroots compositors read. Stock
/// GNOME Shell has no host, so <see cref="IsHostAvailable"/> is false there and nothing is shown. The item owns the bus
/// name <c>org.kde.StatusNotifierItem-&lt;pid&gt;-1</c>, because the watcher removes an item only when its name leaves
/// the bus and the application's own connection stays. A Flatpak sandbox lets the app own only names below its
/// application id, so the name is <c>&lt;application id&gt;.StatusNotifierItem</c> there. Main thread only.
/// </summary>
public sealed class LinuxStatusNotifierItem
{
    private const string WatcherName = "org.kde.StatusNotifierWatcher";
    private const string WatcherPath = "/StatusNotifierWatcher";
    private const string ItemInterface = "org.kde.StatusNotifierItem";
    private const string ItemPath = "/StatusNotifierItem";
    private const string MenuInterface = "com.canonical.dbusmenu";
    private const string MenuPath = "/StatusNotifierItem/Menu";

    private const string ItemXml = """
        <node><interface name="org.kde.StatusNotifierItem">
          <property name="Category" type="s" access="read"/>
          <property name="Id" type="s" access="read"/>
          <property name="Title" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="WindowId" type="i" access="read"/>
          <property name="IconThemePath" type="s" access="read"/>
          <property name="IconName" type="s" access="read"/>
          <property name="OverlayIconName" type="s" access="read"/>
          <property name="AttentionIconName" type="s" access="read"/>
          <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
          <property name="ItemIsMenu" type="b" access="read"/>
          <property name="Menu" type="o" access="read"/>
          <method name="ProvideXdgActivationToken"><arg name="token" type="s" direction="in"/></method>
          <method name="ContextMenu"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="Activate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="SecondaryActivate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="Scroll"><arg name="delta" type="i" direction="in"/><arg name="orientation" type="s" direction="in"/></method>
          <signal name="NewTitle"/>
          <signal name="NewIcon"/>
          <signal name="NewAttentionIcon"/>
          <signal name="NewOverlayIcon"/>
          <signal name="NewToolTip"/>
          <signal name="NewStatus"><arg name="status" type="s"/></signal>
        </interface></node>
        """;

    private const string MenuXml = """
        <node><interface name="com.canonical.dbusmenu">
          <property name="Version" type="u" access="read"/>
          <property name="TextDirection" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="IconThemePath" type="as" access="read"/>
          <method name="GetLayout">
            <arg name="parentId" type="i" direction="in"/><arg name="recursionDepth" type="i" direction="in"/>
            <arg name="propertyNames" type="as" direction="in"/>
            <arg name="revision" type="u" direction="out"/><arg name="layout" type="(ia{sv}av)" direction="out"/>
          </method>
          <method name="GetGroupProperties">
            <arg name="ids" type="ai" direction="in"/><arg name="propertyNames" type="as" direction="in"/>
            <arg name="properties" type="a(ia{sv})" direction="out"/>
          </method>
          <method name="GetProperty">
            <arg name="id" type="i" direction="in"/><arg name="name" type="s" direction="in"/><arg name="value" type="v" direction="out"/>
          </method>
          <method name="Event">
            <arg name="id" type="i" direction="in"/><arg name="eventId" type="s" direction="in"/>
            <arg name="data" type="v" direction="in"/><arg name="timestamp" type="u" direction="in"/>
          </method>
          <method name="EventGroup">
            <arg name="events" type="a(isvu)" direction="in"/><arg name="idErrors" type="ai" direction="out"/>
          </method>
          <method name="AboutToShow"><arg name="id" type="i" direction="in"/><arg name="needUpdate" type="b" direction="out"/></method>
          <method name="AboutToShowGroup">
            <arg name="ids" type="ai" direction="in"/>
            <arg name="updatesNeeded" type="ai" direction="out"/><arg name="idErrors" type="ai" direction="out"/>
          </method>
          <signal name="ItemsPropertiesUpdated">
            <arg name="updatedProps" type="a(ia{sv})"/><arg name="removedProps" type="a(ias)"/>
          </signal>
          <signal name="LayoutUpdated"><arg name="revision" type="u"/><arg name="parent" type="i"/></signal>
          <signal name="ItemActivationRequested"><arg name="id" type="i"/><arg name="timestamp" type="u"/></signal>
        </interface></node>
        """;

    private readonly string _busName = LinuxSandbox.IsFlatpak
        ? LinuxAppIdentity.ApplicationId + ".StatusNotifierItem"
        : $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
    private readonly string _iconThemePath;
    private Gio.DBusConnection? _connection;
    private IReadOnlyList<LinuxTrayMenuItem> _menu = [];
    private uint _menuRevision = 1;
    private uint _itemRegistration;
    private uint _menuRegistration;
    private bool _started;
    private string _title = ForkBranding.Mail;
    private string _description = string.Empty;
    private string _iconName = LinuxAppIdentity.IconName;
    private string? _activationToken;

    public LinuxStatusNotifierItem()
    {
        // A build that is not installed has its icons beside the executable only. The tray cannot read a sandbox's path.
        var icons = Path.Combine(AppContext.BaseDirectory, "icons");
        _iconThemePath = !LinuxSandbox.IsFlatpak && Directory.Exists(icons) ? icons : string.Empty;
    }

    /// <summary>A StatusNotifierWatcher is on the session bus, so some tray can show the icon.</summary>
    public bool IsHostAvailable { get; private set; }

    public bool IsVisible => _itemRegistration != 0;

    public string IconName => _iconName;

    public string Description => _description;

    public event Action? HostChanged;

    /// <summary>The icon was clicked. The argument is the activation token of the click when the tray sent one.</summary>
    public event Action<string?>? Activated;

    /// <summary>Starts following the watcher. Without a session bus the tray stays unavailable.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        try
        {
            _connection = SessionBus.Connection();
            SessionBus.WatchOwner(_connection, WatcherName, owner =>
            {
                IsHostAvailable = owner.Length > 0;
                // A watcher that restarted has forgotten every item.
                if (IsHostAvailable && IsVisible) RegisterWithWatcher();
                HostChanged?.Invoke();
            });
            IsHostAvailable = SessionBus.HasOwner(_connection, WatcherName);
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The tray could not be reached.");
        }
    }

    public void Show()
    {
        if (IsVisible || _connection is null || !IsHostAvailable) return;
        try
        {
            _itemRegistration = DBusObjects.Register(_connection, ItemPath, ItemInterface, ItemXml, new Item(this));
            _menuRegistration = DBusObjects.Register(_connection, MenuPath, MenuInterface, MenuXml, new Menu(this));
            if (!SessionBus.RequestName(_connection, _busName)) throw new InvalidOperationException($"The bus name {_busName} is taken.");
            RegisterWithWatcher();
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The tray icon could not be shown.");
            Hide();
        }
    }

    public void Hide()
    {
        if (_connection is null || (_itemRegistration == 0 && _menuRegistration == 0)) return;
        try { SessionBus.ReleaseName(_connection, _busName); }
        catch (Exception exception) { Serilog.Log.Warning(exception, "The tray icon's bus name could not be released."); }
        DBusObjects.Unregister(_connection, _itemRegistration);
        DBusObjects.Unregister(_connection, _menuRegistration);
        _itemRegistration = 0;
        _menuRegistration = 0;
    }

    public void SetMenu(IReadOnlyList<LinuxTrayMenuItem> items)
    {
        _menu = items;
        _menuRevision++;
        if (IsVisible) Emit(MenuPath, MenuInterface, "LayoutUpdated", GLib.Variant.NewTuple([GLib.Variant.NewUint32(_menuRevision), GLib.Variant.NewInt32(0)]));
    }

    public void SetState(string title, string? description, string iconName)
    {
        var titleChanged = title != _title;
        var iconChanged = iconName != _iconName;
        var toolTipChanged = titleChanged || (description ?? string.Empty) != _description;
        _title = title;
        _description = description ?? string.Empty;
        _iconName = iconName;
        if (!IsVisible) return;
        if (titleChanged) Emit(ItemPath, ItemInterface, "NewTitle", null);
        if (iconChanged) Emit(ItemPath, ItemInterface, "NewIcon", null);
        if (toolTipChanged) Emit(ItemPath, ItemInterface, "NewToolTip", null);
    }

    private void RegisterWithWatcher()
    {
        try
        {
            _connection?.CallSync(WatcherName, WatcherPath, WatcherName, "RegisterStatusNotifierItem",
                GLib.Variant.NewTuple([GLib.Variant.NewString(_busName)]), GLib.VariantType.New("()"), Gio.DBusCallFlags.None, 3000, null);
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The tray icon could not be registered.");
        }
    }

    private void Emit(string path, string interfaceName, string signal, GLib.Variant? parameters)
    {
        try { _connection?.EmitSignal(null, path, interfaceName, signal, parameters); }
        catch (Exception exception) { Serilog.Log.Warning(exception, "The tray signal {Signal} could not be sent.", signal); }
    }

    private static GLib.Variant Entry(string key, GLib.Variant value) => GLib.Variant.NewDictEntry(GLib.Variant.NewString(key), GLib.Variant.NewVariant(value));

    private static GLib.Variant Integers() => GLib.Variant.NewArray(GLib.VariantType.New("i"), []);

    private sealed class Item(LinuxStatusNotifierItem owner) : IDBusObject
    {
        public GLib.Variant? Call(string method, GLib.Variant parameters)
        {
            switch (method)
            {
                case "ProvideXdgActivationToken":
                    owner._activationToken = parameters.GetChildValue(0).GetString(out _);
                    break;
                case "Activate" or "SecondaryActivate":
                    var token = owner._activationToken;
                    owner._activationToken = null;
                    owner.Activated?.Invoke(string.IsNullOrEmpty(token) ? null : token);
                    break;
            }
            return null;
        }

        public GLib.Variant? Get(string property) => property switch
        {
            "Category" => GLib.Variant.NewString("Communications"),
            "Id" => GLib.Variant.NewString(LinuxAppIdentity.ApplicationId),
            "Title" => GLib.Variant.NewString(owner._title),
            "Status" => GLib.Variant.NewString("Active"),
            "WindowId" => GLib.Variant.NewInt32(0),
            "IconThemePath" => GLib.Variant.NewString(owner._iconThemePath),
            "IconName" => GLib.Variant.NewString(owner._iconName),
            "OverlayIconName" or "AttentionIconName" => GLib.Variant.NewString(string.Empty),
            "ToolTip" => GLib.Variant.NewTuple(
            [
                GLib.Variant.NewString(string.Empty),
                GLib.Variant.NewArray(GLib.VariantType.New("(iiay)"), []),
                GLib.Variant.NewString(owner._title),
                GLib.Variant.NewString(owner._description),
            ]),
            "ItemIsMenu" => GLib.Variant.NewBoolean(false),
            "Menu" => GLib.Variant.NewObjectPath(MenuPath),
            _ => null,
        };
    }

    // Entry ids are the 1-based positions in the menu; 0 is the root.
    private sealed class Menu(LinuxStatusNotifierItem owner) : IDBusObject
    {
        public GLib.Variant? Call(string method, GLib.Variant parameters)
        {
            switch (method)
            {
                case "GetLayout":
                    return GLib.Variant.NewTuple([GLib.Variant.NewUint32(owner._menuRevision),
                        Layout(parameters.GetChildValue(0).GetInt32(), parameters.GetChildValue(1).GetInt32())]);
                case "GetGroupProperties":
                    var requested = parameters.GetChildValue(0);
                    List<int> ids = [];
                    for (nuint index = 0; index < requested.NChildren(); index++) ids.Add(requested.GetChildValue(index).GetInt32());
                    if (ids.Count == 0) ids.AddRange(Enumerable.Range(0, owner._menu.Count + 1));
                    return GLib.Variant.NewTuple([GLib.Variant.NewArray(GLib.VariantType.New("(ia{sv})"),
                        [.. ids.Where(Exists).Select(id => GLib.Variant.NewTuple([GLib.Variant.NewInt32(id), Properties(id)]))])]);
                case "GetProperty":
                    var wanted = parameters.GetChildValue(1).GetString(out _);
                    var value = PropertyList(parameters.GetChildValue(0).GetInt32()).FirstOrDefault(pair => pair.Key == wanted).Value
                        ?? throw new InvalidOperationException($"The menu entry has no property {wanted}.");
                    return GLib.Variant.NewTuple([GLib.Variant.NewVariant(value)]);
                case "Event":
                    Handle(parameters.GetChildValue(0).GetInt32(), parameters.GetChildValue(1).GetString(out _));
                    return null;
                case "EventGroup":
                    var events = parameters.GetChildValue(0);
                    for (nuint index = 0; index < events.NChildren(); index++)
                    {
                        var entry = events.GetChildValue(index);
                        Handle(entry.GetChildValue(0).GetInt32(), entry.GetChildValue(1).GetString(out _));
                    }
                    return GLib.Variant.NewTuple([Integers()]);
                case "AboutToShow":
                    return GLib.Variant.NewTuple([GLib.Variant.NewBoolean(false)]);
                case "AboutToShowGroup":
                    return GLib.Variant.NewTuple([Integers(), Integers()]);
                default:
                    return null;
            }
        }

        public GLib.Variant? Get(string property) => property switch
        {
            "Version" => GLib.Variant.NewUint32(3),
            "TextDirection" => GLib.Variant.NewString(Gtk.Widget.GetDefaultDirection() == Gtk.TextDirection.Rtl ? "rtl" : "ltr"),
            "Status" => GLib.Variant.NewString("normal"),
            "IconThemePath" => GLib.Variant.NewStrv(owner._iconThemePath.Length > 0 ? [owner._iconThemePath] : []),
            _ => null,
        };

        private bool Exists(int id) => id >= 0 && id <= owner._menu.Count;

        private void Handle(int id, string eventId)
        {
            if (eventId != "clicked" || id < 1 || id > owner._menu.Count) return;
            owner._menu[id - 1].Activated?.Invoke();
        }

        private GLib.Variant Layout(int id, int depth)
        {
            if (!Exists(id)) throw new InvalidOperationException($"The menu has no entry {id}.");
            GLib.Variant[] children = id == 0 && depth != 0
                ? [.. Enumerable.Range(1, owner._menu.Count).Select(child => GLib.Variant.NewVariant(Layout(child, 0)))]
                : [];
            return GLib.Variant.NewTuple([GLib.Variant.NewInt32(id), Properties(id), GLib.Variant.NewArray(GLib.VariantType.New("v"), children)]);
        }

        private GLib.Variant Properties(int id)
            => GLib.Variant.NewArray(GLib.VariantType.New("{sv}"), [.. PropertyList(id).Select(pair => Entry(pair.Key, pair.Value))]);

        private List<KeyValuePair<string, GLib.Variant>> PropertyList(int id)
        {
            if (!Exists(id)) throw new InvalidOperationException($"The menu has no entry {id}.");
            if (id == 0) return [new("children-display", GLib.Variant.NewString("submenu"))];
            var item = owner._menu[id - 1];
            if (item.Label is null) return [new("type", GLib.Variant.NewString("separator"))];
            // An underscore marks the access key in a dbusmenu label.
            List<KeyValuePair<string, GLib.Variant>> properties =
            [
                new("label", GLib.Variant.NewString(item.Label.Replace("_", "__", StringComparison.Ordinal))),
                new("enabled", GLib.Variant.NewBoolean(true)),
                new("visible", GLib.Variant.NewBoolean(true)),
            ];
            if (item.IconName is { Length: > 0 } icon) properties.Add(new("icon-name", GLib.Variant.NewString(icon)));
            return properties;
        }
    }
}
