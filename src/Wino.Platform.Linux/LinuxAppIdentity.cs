namespace Wino.Platform.Linux;

/// <summary>
/// The names that keep one profile's instance and data apart: the application id (GApplication, the desktop entry and
/// the application attribute of Secret Service items) and the name of the XDG folders and certificate stores. The
/// development profile (<c>--devel</c>) has its own, so a development run starts beside the installed app and never
/// opens its data. The icon is the same in both.
/// </summary>
public static class LinuxAppIdentity
{
    public const string DevelOption = "--devel";

    public const string IconName = ForkBranding.LinuxApplicationId;

    public static bool IsDevel { get; private set; }

    public static string ApplicationId => IsDevel ? ForkBranding.LinuxApplicationId + ".Devel" : ForkBranding.LinuxApplicationId;

    public static string FolderName => IsDevel ? ForkBranding.LinuxCommand + "-devel" : ForkBranding.LinuxCommand;

    public static string DesktopEntryName => ApplicationId + ".desktop";

    /// <summary>Call before anything reads a name: the paths and the application id are read once at start.</summary>
    public static void UseDevelProfile() => IsDevel = true;
}
