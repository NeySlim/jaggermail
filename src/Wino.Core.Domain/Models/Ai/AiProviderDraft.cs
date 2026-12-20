#nullable enable
using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>A provider as the settings page edits it. <see cref="ApiKey"/> null keeps the stored key, empty removes it.</summary>
public sealed record AiProviderDraft(Guid Id, AiProviderKind Kind, string Name, string Endpoint, string Model, string? ApiKey);
