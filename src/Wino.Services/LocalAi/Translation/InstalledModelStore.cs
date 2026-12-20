#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Services.LocalAi.Translation;

/// <summary>An installed direction as its manifest describes it.</summary>
internal sealed record InstalledModel(LocalTranslationPair Pair, string Version, IReadOnlyList<FirefoxModelFile> Files, string Directory)
{
    public long Size => Files.Sum(static f => f.Size);
}

/// <summary>
/// The models folder in the per-user local application data (never a roaming folder):
/// <c>TranslationModels/models/{from}-{to}/</c> holds the files of one direction, named as the engine expects, plus
/// <see cref="ManifestName"/> written last. <c>staging/</c> receives downloads; a direction is moved into
/// <c>models/</c> only when every file passed its checks, so <c>models/</c> never holds half a model. <c>removed/</c>
/// takes a folder before it is deleted, so a deletion that stops halfway never leaves a broken model in place.
/// Not thread-safe: <see cref="LocalTranslationService"/> serializes every change.
/// </summary>
internal sealed class InstalledModelStore
{
    public const string ManifestName = "jaggermail-model.txt";
    private const string ManifestHeader = "jaggermail-translation-model 1";

    public InstalledModelStore(string root)
    {
        Root = root;
        ModelsDirectory = Path.Combine(root, "models");
        StagingDirectory = Path.Combine(root, "staging");
        RemovedDirectory = Path.Combine(root, "removed");
    }

    public string Root { get; }

    /// <summary>The folder given to the engine: one sub-folder per installed direction and nothing else.</summary>
    public string ModelsDirectory { get; }

    public string StagingDirectory { get; }

    public string RemovedDirectory { get; }

    public string GetModelDirectory(LocalTranslationPair pair) => Path.Combine(ModelsDirectory, $"{pair.From}-{pair.To}");

    /// <summary>The installed directions with a readable manifest; folders without one are deleted.</summary>
    public List<InstalledModel> List()
    {
        var models = new List<InstalledModel>();
        if (!System.IO.Directory.Exists(ModelsDirectory))
            return models;

        foreach (var directory in System.IO.Directory.EnumerateDirectories(ModelsDirectory))
        {
            if (Read(directory) is { } model)
                models.Add(model);
            else
                TryDelete(directory);
        }

        return models;
    }

    /// <summary>The installed model of <paramref name="pair"/> when its manifest is readable (its files are checked when it is used).</summary>
    public InstalledModel? Find(LocalTranslationPair pair)
    {
        var directory = GetModelDirectory(pair);
        return System.IO.Directory.Exists(directory) && Read(directory) is { } model && model.Pair == pair ? model : null;
    }

    public static bool HasFilesOfExpectedSize(InstalledModel model)
        => model.Files.All(file => new FileInfo(Path.Combine(model.Directory, file.Name)) is { Exists: true } info && info.Length == file.Size);

    /// <summary>Hashes every file again; false when one is missing, has another size or another SHA-256.</summary>
    public static async Task<bool> VerifyAsync(InstalledModel model, CancellationToken cancellationToken)
    {
        foreach (var file in model.Files)
        {
            var path = Path.Combine(model.Directory, file.Name);
            if (new FileInfo(path) is not { Exists: true } info || info.Length != file.Size)
                return false;

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    /// <summary>A new empty folder under <see cref="StagingDirectory"/> for one download.</summary>
    public string CreateStagingDirectory(LocalTranslationPair pair)
    {
        var directory = Path.Combine(StagingDirectory, $"{pair.From}-{pair.To}.{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// Writes the manifest into <paramref name="stagingDirectory"/> and moves the folder into place, replacing an older
    /// folder of the same direction. The move is a rename on the same volume.
    /// </summary>
    public InstalledModel Commit(FirefoxModel model, string stagingDirectory)
    {
        var builder = new StringBuilder();
        builder.Append(ManifestHeader).Append('\n');
        builder.Append("pair ").Append(model.From).Append('-').Append(model.To).Append('\n');
        builder.Append("version ").Append(model.Version).Append('\n');
        foreach (var file in model.Files)
            builder.Append("file ").Append(file.Name).Append(' ').Append(file.Size.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(file.Sha256).Append('\n');

        var manifest = Path.Combine(stagingDirectory, ManifestName);
        using (var stream = new FileStream(manifest, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(builder.ToString()));
            stream.Flush(flushToDisk: true);
        }

        System.IO.Directory.CreateDirectory(ModelsDirectory);
        var target = GetModelDirectory(model.Pair);
        if (System.IO.Directory.Exists(target))
            Delete(target);
        System.IO.Directory.Move(stagingDirectory, target);
        return new InstalledModel(model.Pair, model.Version, model.Files, target);
    }

    /// <summary>Moves <paramref name="directory"/> out of the way, then deletes it. A folder that cannot be moved is deleted in place.</summary>
    public void Delete(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
            return;

        var doomed = directory;
        try
        {
            System.IO.Directory.CreateDirectory(RemovedDirectory);
            doomed = Path.Combine(RemovedDirectory, Guid.NewGuid().ToString("N"));
            System.IO.Directory.Move(directory, doomed);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            doomed = directory;
        }

        System.IO.Directory.Delete(doomed, recursive: true);
        DeleteIfEmpty(RemovedDirectory);
    }

    /// <summary>Like <see cref="Delete"/>, for a folder that is only in the way: a folder that cannot be deleted now (an antivirus
    /// holding a file) is left for the next look instead of failing the caller.</summary>
    public void TryDelete(string directory)
    {
        try
        {
            Delete(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes <see cref="StagingDirectory"/> once no download uses it.</summary>
    public void DeleteStagingIfEmpty() => DeleteIfEmpty(StagingDirectory);

    private static void DeleteIfEmpty(string directory)
    {
        try
        {
            if (System.IO.Directory.Exists(directory) && !System.IO.Directory.EnumerateFileSystemEntries(directory).Any())
                System.IO.Directory.Delete(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Removes what an interrupted download or deletion left behind.</summary>
    public void CleanLeftovers()
    {
        foreach (var directory in new[] { StagingDirectory, RemovedDirectory })
        {
            try
            {
                if (System.IO.Directory.Exists(directory))
                    System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static InstalledModel? Read(string directory)
    {
        try
        {
            var path = Path.Combine(directory, ManifestName);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 4096)
                return null;

            var lines = File.ReadAllText(path, Encoding.UTF8).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length is < 6 or > 7 || lines[0] != ManifestHeader)
                return null;

            var pairText = Value(lines[1], "pair");
            var version = Value(lines[2], "version");
            if (pairText is null || version is null || pairText != Path.GetFileName(directory))
                return null;
            var parts = pairText.Split('-');
            if (parts.Length != 2 || !FirefoxModelCatalog.IsLanguage(parts[0]) || !FirefoxModelCatalog.IsLanguage(parts[1]))
                return null;

            var pair = new LocalTranslationPair(parts[0], parts[1]);
            var files = new List<FirefoxModelFile>();
            foreach (var line in lines.Skip(3))
            {
                var fields = line.Split(' ');
                if (fields.Length != 4 || fields[0] != "file" || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                    return null;
                files.Add(new FirefoxModelFile(fields[1], size, fields[3], string.Empty));
            }

            // The same checks as the catalogue: names the engine reads, bounded sizes, real hashes.
            var candidate = new FirefoxModel(pair.From, pair.To, version, files);
            return FirefoxModelCatalog.IsValidInstalled(candidate) ? new InstalledModel(pair, version, files, directory) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Value(string line, string key)
        => line.StartsWith(key + " ", StringComparison.Ordinal) ? line[(key.Length + 1)..] : null;
}
