using Wino.Platform.Linux.Native;

namespace Wino.Platform.Linux.Desktop;

public sealed record DesktopSearchResult(string Id, string Name, string Description, string IconName);

/// <summary>What a desktop's search shows from the app. The head implements it; every member may be called on the main thread.</summary>
public interface IDesktopSearchSource
{
    Task<IReadOnlyList<string>> SearchAsync(IReadOnlyList<string> terms, CancellationToken cancellationToken);

    Task<IReadOnlyList<DesktopSearchResult>> DescribeAsync(IReadOnlyList<string> ids);

    /// <summary>The token is the desktop's XDG activation token for the click, when it gives one.</summary>
    void Activate(string id, string? activationToken);

    void OpenSearch(IReadOnlyList<string> terms);
}

/// <summary>
/// <c>org.gnome.Shell.SearchProvider2</c> on the application's own bus name: GNOME Shell's overview search asks it while
/// the app runs. The provider file sets <c>AutoStart=false</c>, so a search never starts the app.
/// </summary>
public sealed class GnomeShellSearchProvider
{
    private const string Interface = "org.gnome.Shell.SearchProvider2";

    private const string Description = """
        <node>
          <interface name="org.gnome.Shell.SearchProvider2">
            <method name="GetInitialResultSet">
              <arg type="as" name="terms" direction="in"/>
              <arg type="as" name="results" direction="out"/>
            </method>
            <method name="GetSubsearchResultSet">
              <arg type="as" name="previous_results" direction="in"/>
              <arg type="as" name="terms" direction="in"/>
              <arg type="as" name="results" direction="out"/>
            </method>
            <method name="GetResultMetas">
              <arg type="as" name="identifiers" direction="in"/>
              <arg type="aa{sv}" name="metas" direction="out"/>
            </method>
            <method name="ActivateResult">
              <arg type="s" name="identifier" direction="in"/>
              <arg type="as" name="terms" direction="in"/>
              <arg type="u" name="timestamp" direction="in"/>
            </method>
            <method name="LaunchSearch">
              <arg type="as" name="terms" direction="in"/>
              <arg type="u" name="timestamp" direction="in"/>
            </method>
          </interface>
        </node>
        """;

    private Gio.DBusConnection? _connection;
    private uint _registration;

    public static string ObjectPath => "/" + LinuxAppIdentity.ApplicationId.Replace('.', '/') + "/SearchProvider";

    public bool IsExported => _registration != 0;

    public void Start(IDesktopSearchSource source)
    {
        if (_registration != 0) return;
        try
        {
            _connection = SessionBus.Connection();
            _registration = DBusObjects.Register(_connection, ObjectPath, Interface, Description, new Provider(source));
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The GNOME Shell search provider could not be exported.");
        }
    }

    public void Stop()
    {
        if (_connection is not null) DBusObjects.Unregister(_connection, _registration);
        _registration = 0;
    }

    private sealed class Provider(IDesktopSearchSource source) : IDBusDeferredObject
    {
        private CancellationTokenSource? _search;

        public void Call(string method, GLib.Variant parameters, DBusReply reply)
        {
            switch (method)
            {
                case "GetInitialResultSet":
                    _ = SearchAsync(Strings(parameters.GetChildValue(0)), reply);
                    break;
                case "GetSubsearchResultSet":
                    _ = SearchAsync(Strings(parameters.GetChildValue(1)), reply);
                    break;
                case "GetResultMetas":
                    _ = DescribeAsync(Strings(parameters.GetChildValue(0)), reply);
                    break;
                case "ActivateResult":
                    source.Activate(parameters.GetChildValue(0).GetString(out _), null);
                    reply.Return(null);
                    break;
                case "LaunchSearch":
                    source.OpenSearch(Strings(parameters.GetChildValue(0)));
                    reply.Return(null);
                    break;
                default:
                    throw new InvalidOperationException($"{Interface} has no method {method}.");
            }
        }

        // The shell asks again with every key; only the newest question is worth the index.
        private async Task SearchAsync(string[] terms, DBusReply reply)
        {
            var search = new CancellationTokenSource();
            var previous = Interlocked.Exchange(ref _search, search);
            if (previous is not null) await previous.CancelAsync();
            IReadOnlyList<string> ids = [];
            try
            {
                ids = await source.SearchAsync(terms, search.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Serilog.Log.Warning(exception, "The desktop search failed.");
            }
            finally
            {
                Interlocked.CompareExchange(ref _search, null, search);
            }
            reply.Return(GLib.Variant.NewTuple([GLib.Variant.NewStrv([.. ids])]));
        }

        private async Task DescribeAsync(string[] ids, DBusReply reply)
        {
            IReadOnlyList<DesktopSearchResult> results = [];
            try
            {
                results = await source.DescribeAsync(ids);
            }
            catch (Exception exception)
            {
                Serilog.Log.Warning(exception, "The desktop search results could not be described.");
            }
            reply.Return(GLib.Variant.NewTuple([GLib.Variant.NewArray(GLib.VariantType.New("a{sv}"), [.. results.Select(Meta)])]));
        }

        private static GLib.Variant Meta(DesktopSearchResult result)
            => GLib.Variant.NewArray(GLib.VariantType.New("{sv}"),
            [
                Entry("id", result.Id),
                Entry("name", result.Name),
                Entry("description", result.Description),
                Entry("gicon", result.IconName),
            ]);

        private static GLib.Variant Entry(string key, string value)
            => GLib.Variant.NewDictEntry(GLib.Variant.NewString(key), GLib.Variant.NewVariant(GLib.Variant.NewString(value)));

        private static string[] Strings(GLib.Variant array) => array.GetStrv(out _);
    }
}
