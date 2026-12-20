using Wino.Core.Domain.Interfaces;

namespace Wino.Services.Platform;

/// <summary>Metadata supplied by the application head, without assuming an MSIX identity (macOS, iOS, Android, Linux).</summary>
/// <remarks><paramref name="platformDisplayName"/> is the head's platform name ("Mac", "iPhone", "Android").</remarks>
public sealed class HostAppMetadataService(string appVersion, string platformDisplayName) : IAppMetadataService
{
    public string AppVersion { get; } = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion.Trim();
    public string PlatformDisplayName => platformDisplayName;
}
