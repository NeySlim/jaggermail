namespace Wino.Core.Domain.Models.Accounts;

/// <summary>
/// Argon2id inputs written into the backup header. The same parameters and passphrase derive the same key.
/// </summary>
public sealed record BackupKeyParameters(int MemoryKiB, int Iterations, int Parallelism, byte[] Salt);

/// <summary>
/// A derived backup key together with the parameters that produced it.
/// </summary>
public sealed record BackupKey(BackupKeyParameters Parameters, byte[] Key);
