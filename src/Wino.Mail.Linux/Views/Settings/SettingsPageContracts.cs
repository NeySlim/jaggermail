namespace Wino.Mail.Linux.Views.Settings;

/// <summary>A Settings page whose title follows its content (an account name). <see cref="PageTitleChanged"/> may arrive on any thread.</summary>
internal interface ISettingsPageTitleSource
{
    string? PageTitle { get; }
    string? PageDescription => null;
    event EventHandler? PageTitleChanged;
}
