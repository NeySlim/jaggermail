#nullable enable
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Wino.Core.Domain;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Mail.ViewModels.Common.Data;

/// <summary>One translation direction installed on this device, in the Intelligence settings.</summary>
public sealed partial class LocalTranslationModelItemViewModel : ObservableObject
{
    public LocalTranslationModelItemViewModel(LocalTranslationPair pair, string title, string detail, long sizeInBytes, ICommand removeCommand)
    {
        Pair = pair;
        Title = title;
        Detail = detail;
        SizeInBytes = sizeInBytes;
        RemoveCommand = removeCommand;
    }

    public LocalTranslationPair Pair { get; }

    /// <summary>"French to English".</summary>
    public string Title { get; }

    /// <summary>"37 MB, version 2.0".</summary>
    public string Detail { get; }

    public long SizeInBytes { get; }

    /// <summary>Takes this item as its parameter.</summary>
    public ICommand RemoveCommand { get; }

    public string RemoveText => Translator.LocalTranslation_Remove;

    public string AutomationId => $"LocalTranslationModel_{Pair}";

    /// <summary>True while its files are being removed; the Remove button is disabled meanwhile.</summary>
    [ObservableProperty]
    public partial bool IsRemoving { get; set; }

    public bool HasSameContent(LocalTranslationModelItemViewModel other)
        => Pair == other.Pair && Title == other.Title && Detail == other.Detail && SizeInBytes == other.SizeInBytes;
}
