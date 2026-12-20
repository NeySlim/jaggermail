using System;

namespace Wino.Core.Domain.Models.Accounts;

/// <summary>
/// The backup file layout: a 48-byte header (magic, format version, key source, KDF and its parameters, flags, salt,
/// nonce) followed by the AES-256-GCM ciphertext and its tag.
/// </summary>
public static class BackupFormat
{
    public const int MagicLength = 6;
    public const ushort CurrentFormatVersion = 1;
    public const byte KeySourcePassphrase = 2;
    public const byte KdfArgon2id = 1;
    public const byte FlagGzip = 1;

    public const int FormatVersionOffset = 6;
    public const int KeySourceOffset = 8;
    public const int KdfIdOffset = 9;
    public const int MemoryKiBOffset = 10;
    public const int IterationsOffset = 14;
    public const int ParallelismOffset = 18;
    public const int FlagsOffset = 19;
    public const int SaltOffset = 20;
    public const int SaltLength = 16;
    public const int NonceOffset = 36;
    public const int NonceLength = 12;
    public const int HeaderLength = 48;
    public const int TagLength = 16;
    public const int MinPayloadLength = HeaderLength + TagLength + 1;

    public const string FileExtension = ".winosnap";

    public static ReadOnlySpan<byte> Magic => "WSNAP1"u8;
}
