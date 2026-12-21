using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Translations;

namespace Wino.Hosting;

/// <summary>
/// The folders of one host, all below its data root.
/// </summary>
internal sealed class HostApplicationConfiguration : IApplicationConfiguration
{
    public required string ApplicationDataFolderPath { get; set; }
    public required string PublisherSharedFolderPath { get; set; }
    public required string ApplicationTempFolderPath { get; set; }
    public string ApplicationDisplayName => ForkBranding.Mail;
    public bool AllowLegacyDataMigration => false;
}
