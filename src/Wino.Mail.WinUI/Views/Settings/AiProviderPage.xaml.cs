using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wino.Mail.WinUI.Views.Abstract;

namespace Wino.Mail.WinUI.Views.Settings;

public sealed partial class AiProviderPage : AiProviderPageAbstract
{
    public AiProviderPage() => InitializeComponent();

    public Visibility GetProviderRequestVisibility(bool isChatGpt, bool isChatGptReady)
        => !isChatGpt || isChatGptReady ? Visibility.Visible : Visibility.Collapsed;

    public InfoBarSeverity GetChatGptMessageSeverity(bool isError)
        => isError ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
}
