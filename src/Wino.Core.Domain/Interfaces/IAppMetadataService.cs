namespace Wino.Core.Domain.Interfaces;

public interface IAppMetadataService
{
    string AppVersion { get; }

    /// <summary>User-facing platform name, such as "Windows" or "Mac", used in text like the default signature.</summary>
    string PlatformDisplayName { get; }
}
