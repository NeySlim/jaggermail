#nullable enable
using System;

namespace Wino.Mail.ViewModels.Common.Data;

/// <summary>An entry of a provider choice. <see cref="Id"/> is null for "None" (writing tools) or "On this device" (translation).</summary>
public sealed record AiProviderChoice(Guid? Id, string Name)
{
    public override string ToString() => Name;
}
