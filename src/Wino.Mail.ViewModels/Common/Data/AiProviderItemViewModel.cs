#nullable enable
using System;
using System.Windows.Input;
using Wino.Core.Domain.Enums;

namespace Wino.Mail.ViewModels.Common.Data;

/// <summary>One AI provider in the list of the Intelligence settings page.</summary>
public sealed record AiProviderItemViewModel(Guid Id,
                                             AiProviderKind Kind,
                                             string Name,
                                             string Detail,
                                             string KindName,
                                             bool IsWritingToolsProvider,
                                             bool IsIncomplete,
                                             ICommand OpenCommand)
{
    public string AutomationId => $"AiProvider_{Id:N}";
}
