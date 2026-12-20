using Wino.Core.Domain.Interfaces;

namespace Wino.Platform.Linux;

/// <summary>
/// The app's folders.
/// </summary>
public sealed class LinuxApplicationConfiguration : IApplicationConfiguration
{
    public required string ApplicationDataFolderPath { get; set; }
    public required string PublisherSharedFolderPath { get; set; }
    public required string ApplicationTempFolderPath { get; set; }
}
