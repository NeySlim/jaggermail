namespace Wino.Platform.Linux;

/// <summary>
/// Whether the app runs in a Flatpak sandbox. There the XDG variables name the app's own folders and Flatpak keeps
/// the user's in <c>HOST_XDG_*</c>; a folder of the host is readable only when the package grants it.
/// </summary>
public static class LinuxSandbox
{
    public static bool IsFlatpak { get; } = File.Exists("/.flatpak-info");

    /// <summary>
    /// The user's own XDG folder, never the sandbox's: <paramref name="variable"/> (<c>XDG_CONFIG_HOME</c>) outside a
    /// sandbox and its <c>HOST_</c> twin inside one, else <paramref name="fallback"/> below the home folder.
    /// </summary>
    public static string UserFolder(string variable, params string[] fallback)
    {
        var value = Environment.GetEnvironmentVariable(IsFlatpak ? "HOST_" + variable : variable);
        // The specification ignores a relative path in these variables.
        if (!string.IsNullOrEmpty(value) && Path.IsPathRooted(value)) return value;
        return Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. fallback]);
    }
}
