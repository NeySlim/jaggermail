using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Infrastructure;

/// <summary>
/// Watches one file and calls back 250 ms after its last change, also when the file is replaced by a new one (KConfig
/// saves that way) or does not exist yet. Main thread only.
/// </summary>
internal sealed class FileChangeWatcher : IDisposable
{
    private const uint SettleMilliseconds = 250;

    private readonly MainLoop.Throttle _settle;
    private Gio.FileMonitor? _monitor;
    private IDisposable? _subscription;
    private bool _disposed;

    public FileChangeWatcher(string path, Action changed)
    {
        Path = path;
        _settle = new MainLoop.Throttle(SettleMilliseconds, () =>
        {
            if (!_disposed) changed();
        });
        try
        {
            var monitor = _monitor = Gio.FileHelper.NewForPath(path).MonitorFile(Gio.FileMonitorFlags.None, null);
            _subscription = GtkSignals.Connect<Gio.FileMonitor, Gio.FileMonitor.ChangedSignalArgs>(
                h => monitor.OnChanged += h, h => monitor.OnChanged -= h, (_, _) => _settle.Request());
        }
        catch (GLib.GException exception)
        {
            Serilog.Log.Warning("The file {Path} cannot be watched: {Message}", path, exception.Message);
        }
    }

    public string Path { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settle.Dispose();
        _subscription?.Dispose();
        _monitor?.Cancel();
        _monitor = null;
    }
}
