using System;

namespace Wino.Core.Domain.Exceptions;

/// <summary>
/// The backup could not be opened with this passphrase.
/// </summary>
public sealed class BackupDecryptionException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// The bytes are not a Wino backup, or use a format this build does not understand.
/// </summary>
public sealed class BackupInvalidFileException(string message, Exception? innerException = null) : Exception(message, innerException);
