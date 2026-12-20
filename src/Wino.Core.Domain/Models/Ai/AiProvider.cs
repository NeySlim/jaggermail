#nullable enable
using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>
/// A configured AI provider. Never holds the API key, only whether one is stored. For a kind that signs in instead
/// (<see cref="AiProviderDefaults.RequiresSignIn"/>), <see cref="HasApiKey"/> says whether the account is ready on this device.
/// </summary>
public sealed record AiProvider(Guid Id, AiProviderKind Kind, string Name, string Endpoint, string Model, bool HasApiKey);
