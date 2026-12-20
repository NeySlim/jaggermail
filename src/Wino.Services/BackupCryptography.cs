#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Konscious.Security.Cryptography;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Accounts;

namespace Wino.Services;

/// <summary>
/// The backup file format: a 48-byte header (authenticated data) followed by AES-256-GCM
/// ciphertext and tag. The key is Argon2id over the backup passphrase with the parameters written
/// into the header, so any device with the passphrase can open it. The layout is fixed by
/// <see cref="BackupFormat"/>. Neither the passphrase nor the derived key is stored.
/// </summary>
public static class BackupCryptography
{
    public const int KeyLength = 32;

    // RFC 9106 second recommended profile. Written into every backup header, so they can change
    // later without a format change.
    private const int DefaultMemoryKiB = 65536;
    private const int DefaultIterations = 3;
    private const int DefaultParallelism = 4;

    public sealed record Header(
        int FormatVersion,
        byte KdfId,
        int MemoryKiB,
        int Iterations,
        int Parallelism,
        byte Flags,
        byte[] Salt,
        byte[] Nonce)
    {
        public bool IsCompressed => (Flags & BackupFormat.FlagGzip) != 0;

        public BackupKeyParameters ToKeyParameters() => new(MemoryKiB, Iterations, Parallelism, Salt);
    }

    public static bool IsBackup(ReadOnlySpan<byte> content)
        => content.Length >= BackupFormat.MagicLength && content[..BackupFormat.MagicLength].SequenceEqual(BackupFormat.Magic);

    /// <summary>The parameters for a new backup, with a fresh random salt.</summary>
    public static BackupKeyParameters CreateKeyParameters()
    {
        var salt = new byte[BackupFormat.SaltLength];
        RandomNumberGenerator.Fill(salt);
        return new BackupKeyParameters(DefaultMemoryKiB, DefaultIterations, DefaultParallelism, salt);
    }

    public static async Task<BackupKey> DeriveKeyAsync(string secret, BackupKeyParameters parameters, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        var secretBytes = Encoding.UTF8.GetBytes(secret.Normalize(NormalizationForm.FormC));
        try
        {
            using var argon2 = new Argon2id(secretBytes)
            {
                Salt = parameters.Salt,
                MemorySize = parameters.MemoryKiB,
                Iterations = parameters.Iterations,
                DegreeOfParallelism = parameters.Parallelism,
            };

            cancellationToken.ThrowIfCancellationRequested();
            return new BackupKey(parameters, await argon2.GetBytesAsync(KeyLength).ConfigureAwait(false));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, BackupKey key, bool compress = true)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Key.Length != KeyLength) throw new ArgumentException("Backup keys are 32 bytes.", nameof(key));
        if (key.Parameters.Salt.Length != BackupFormat.SaltLength) throw new ArgumentException("Backup salts are 16 bytes.", nameof(key));

        var body = compress ? Compress(plaintext) : plaintext.ToArray();
        var nonce = new byte[BackupFormat.NonceLength];
        RandomNumberGenerator.Fill(nonce);

        var payload = new byte[BackupFormat.HeaderLength + body.Length + BackupFormat.TagLength];
        var header = payload.AsSpan(0, BackupFormat.HeaderLength);
        BackupFormat.Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[BackupFormat.FormatVersionOffset..], BackupFormat.CurrentFormatVersion);
        header[BackupFormat.KeySourceOffset] = BackupFormat.KeySourcePassphrase;
        header[BackupFormat.KdfIdOffset] = BackupFormat.KdfArgon2id;
        BinaryPrimitives.WriteUInt32LittleEndian(header[BackupFormat.MemoryKiBOffset..], (uint)key.Parameters.MemoryKiB);
        BinaryPrimitives.WriteUInt32LittleEndian(header[BackupFormat.IterationsOffset..], (uint)key.Parameters.Iterations);
        header[BackupFormat.ParallelismOffset] = (byte)key.Parameters.Parallelism;
        header[BackupFormat.FlagsOffset] = compress ? BackupFormat.FlagGzip : (byte)0;
        key.Parameters.Salt.CopyTo(header[BackupFormat.SaltOffset..]);
        nonce.CopyTo(header[BackupFormat.NonceOffset..]);

        using var aes = new AesGcm(key.Key, BackupFormat.TagLength);
        aes.Encrypt(
            nonce,
            body,
            payload.AsSpan(BackupFormat.HeaderLength, body.Length),
            payload.AsSpan(BackupFormat.HeaderLength + body.Length, BackupFormat.TagLength),
            header);

        return payload;
    }

    public static Header ReadHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < BackupFormat.MinPayloadLength || !IsBackup(payload))
        {
            throw new BackupInvalidFileException("The content is not a Wino backup.");
        }

        var formatVersion = BinaryPrimitives.ReadUInt16LittleEndian(payload[BackupFormat.FormatVersionOffset..]);
        if (formatVersion is 0 or > BackupFormat.CurrentFormatVersion)
        {
            throw new BackupInvalidFileException($"Backup format {formatVersion} needs a newer Wino Mail.");
        }

        var kdfId = payload[BackupFormat.KdfIdOffset];
        if (kdfId != BackupFormat.KdfArgon2id)
        {
            throw new BackupInvalidFileException($"Backup key derivation {kdfId} is not supported.");
        }

        var keySource = payload[BackupFormat.KeySourceOffset];
        if (keySource != BackupFormat.KeySourcePassphrase)
        {
            throw new BackupInvalidFileException($"Backup key source {keySource} is not supported.");
        }

        var memoryKiB = BinaryPrimitives.ReadUInt32LittleEndian(payload[BackupFormat.MemoryKiBOffset..]);
        var iterations = BinaryPrimitives.ReadUInt32LittleEndian(payload[BackupFormat.IterationsOffset..]);
        var parallelism = payload[BackupFormat.ParallelismOffset];
        if (memoryKiB is 0 or > int.MaxValue || iterations is 0 or > int.MaxValue || parallelism == 0)
        {
            throw new BackupInvalidFileException("Backup key derivation parameters are invalid.");
        }

        return new Header(
            formatVersion,
            kdfId,
            (int)memoryKiB,
            (int)iterations,
            parallelism,
            payload[BackupFormat.FlagsOffset],
            payload.Slice(BackupFormat.SaltOffset, BackupFormat.SaltLength).ToArray(),
            payload.Slice(BackupFormat.NonceOffset, BackupFormat.NonceLength).ToArray());
    }

    /// <summary>
    /// Opens the backup with a key derived for its header. A tag mismatch means the wrong
    /// passphrase or a damaged file.
    /// </summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> key)
    {
        var header = ReadHeader(payload);
        var bodyLength = payload.Length - BackupFormat.HeaderLength - BackupFormat.TagLength;
        var body = new byte[bodyLength];

        try
        {
            using var aes = new AesGcm(key, BackupFormat.TagLength);
            aes.Decrypt(
                header.Nonce,
                payload.Slice(BackupFormat.HeaderLength, bodyLength),
                payload.Slice(BackupFormat.HeaderLength + bodyLength, BackupFormat.TagLength),
                body,
                payload[..BackupFormat.HeaderLength]);
        }
        catch (CryptographicException ex)
        {
            throw new BackupDecryptionException("The backup could not be unlocked.", ex);
        }

        return header.IsCompressed ? Decompress(body) : body;
    }

    private static byte[] Compress(ReadOnlySpan<byte> plaintext)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(plaintext);
        }

        return output.ToArray();
    }

    private static byte[] Decompress(byte[] body)
    {
        try
        {
            using var input = new MemoryStream(body);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new BackupInvalidFileException("The backup content is damaged.", ex);
        }
    }
}
