using Wino.Platform.Linux.Native;

namespace Wino.Platform.Linux.Desktop;

/// <summary>
/// <c>org.kde.krunner1</c> on the application's own bus name: KRunner and Plasma's launcher search ask it while the app
/// runs. No D-Bus service file names the application, so a search never starts it.
/// </summary>
public sealed class KRunnerSearchProvider
{
    private const string Interface = "org.kde.krunner1";

    // KRunner::QueryMatch::CategoryRelevance::Moderate: mail ranks below applications and settings.
    private const int CategoryRelevance = 50;

    private const string Description = """
        <node>
          <interface name="org.kde.krunner1">
            <method name="Teardown"/>
            <method name="Actions">
              <arg type="a(sss)" name="matches" direction="out"/>
            </method>
            <method name="SetActivationToken">
              <arg type="s" name="token" direction="in"/>
            </method>
            <method name="Run">
              <arg type="s" name="matchId" direction="in"/>
              <arg type="s" name="actionId" direction="in"/>
            </method>
            <method name="Match">
              <arg type="s" name="query" direction="in"/>
              <arg type="a(sssida{sv})" name="matches" direction="out"/>
            </method>
          </interface>
        </node>
        """;

    private Gio.DBusConnection? _connection;
    private uint _registration;

    public static string ObjectPath => "/" + LinuxAppIdentity.ApplicationId.Replace('.', '/') + "/KRunner";

    public bool IsExported => _registration != 0;

    public void Start(IDesktopSearchSource source)
    {
        if (_registration != 0) return;
        try
        {
            _connection = SessionBus.Connection();
            _registration = DBusObjects.Register(_connection, ObjectPath, Interface, Description, new Runner(source));
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The KRunner search provider could not be exported.");
        }
    }

    public void Stop()
    {
        if (_connection is not null) DBusObjects.Unregister(_connection, _registration);
        _registration = 0;
    }

    private sealed class Runner(IDesktopSearchSource source) : IDBusDeferredObject
    {
        private CancellationTokenSource? _search;
        private string? _activationToken;

        public void Call(string method, GLib.Variant parameters, DBusReply reply)
        {
            switch (method)
            {
                case "Match":
                    _ = MatchAsync(parameters.GetChildValue(0).GetString(out _), reply);
                    break;
                case "Actions":
                    reply.Return(GLib.Variant.NewTuple([GLib.Variant.NewArray(GLib.VariantType.New("(sss)"), [])]));
                    break;
                case "SetActivationToken":
                    _activationToken = parameters.GetChildValue(0).GetString(out _);
                    reply.Return(null);
                    break;
                case "Run":
                    var token = _activationToken;
                    _activationToken = null;
                    source.Activate(parameters.GetChildValue(0).GetString(out _), string.IsNullOrEmpty(token) ? null : token);
                    reply.Return(null);
                    break;
                case "Teardown":
                    Interlocked.Exchange(ref _search, null)?.Cancel();
                    reply.Return(null);
                    break;
                default:
                    throw new InvalidOperationException($"{Interface} has no method {method}.");
            }
        }

        // KRunner asks again with every key; only the newest question is worth the index.
        private async Task MatchAsync(string query, DBusReply reply)
        {
            var search = new CancellationTokenSource();
            var previous = Interlocked.Exchange(ref _search, search);
            if (previous is not null) await previous.CancelAsync();
            IReadOnlyList<DesktopSearchResult> results = [];
            try
            {
                var ids = await source.SearchAsync(query.Split(' ', StringSplitOptions.RemoveEmptyEntries), search.Token);
                if (ids.Count > 0) results = await source.DescribeAsync(ids);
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
            reply.Return(GLib.Variant.NewTuple([GLib.Variant.NewArray(GLib.VariantType.New("(sssida{sv})"),
                [.. results.Select((result, index) => Match(result, index, results.Count))])]));
        }

        // The source's order is the index's ranking; the relevance keeps it.
        private static GLib.Variant Match(DesktopSearchResult result, int index, int count)
            => GLib.Variant.NewTuple(
            [
                GLib.Variant.NewString(result.Id),
                GLib.Variant.NewString(result.Name),
                GLib.Variant.NewString(result.IconName),
                GLib.Variant.NewInt32(CategoryRelevance),
                GLib.Variant.NewDouble(0.9 - 0.5 * index / Math.Max(count, 1)),
                GLib.Variant.NewArray(GLib.VariantType.New("{sv}"),
                [
                    GLib.Variant.NewDictEntry(GLib.Variant.NewString("subtext"), GLib.Variant.NewVariant(GLib.Variant.NewString(result.Description))),
                ]),
            ]);
    }
}
