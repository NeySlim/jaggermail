namespace Wino.Core.Domain.Enums;

/// <summary>Why a translation on this device could not be done.</summary>
public enum LocalTranslationError
{
    /// <summary>The catalogue has no model, direct or through English, for these languages.</summary>
    NotOffered,

    /// <summary>A model the pair needs is not installed; ask the user, then install it.</summary>
    NotInstalled,

    /// <summary>The source language could not be recognized.</summary>
    LanguageNotDetected,

    /// <summary>A download failed (network, size, checksum or host). Nothing was put in place.</summary>
    DownloadFailed,

    /// <summary>A download stopped because the disk is full. Nothing was put in place.</summary>
    NotEnoughSpace,

    /// <summary>An installed model could not be read. It was deleted.</summary>
    ModelDamaged,

    /// <summary>Any other failure of the engine.</summary>
    Failed,
}
