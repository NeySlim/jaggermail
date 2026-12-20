using Wino.Mail.WinUI.Views.Abstract;

namespace Wino.Mail.WinUI.Views.Settings;

public sealed partial class WinoIntelligencePage : WinoIntelligencePageAbstract
{
    public WinoIntelligencePage() => InitializeComponent();

    // Every installed language has a Remove button: screen readers hear which language it removes.
    public static string GetRemoveAutomationName(string removeText, string title) => $"{removeText}, {title}";

    public static string GetRemoveAutomationId(string itemAutomationId) => $"{itemAutomationId}_Remove";
}
