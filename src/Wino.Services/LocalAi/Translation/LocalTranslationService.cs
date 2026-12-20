#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Mail.Translation;

namespace Wino.Services.LocalAi.Translation;

/// <summary>
/// Translation on this device with Mozilla's Firefox Translations models (<see cref="TranslationEngine"/>). Models come
/// from the embedded <see cref="FirefoxModelCatalog"/>, are downloaded only by <see cref="InstallAsync"/> (after the user
/// agreed) into the per-user local application data, are loaded on first use and unloaded when idle. Every file is
/// hashed again on its first use in a process; a damaged model is deleted and reported as
/// <see cref="LocalTranslationError.ModelDamaged"/>. Mail text never reaches the network or the log.
/// </summary>
public sealed partial class LocalTranslationService : ILocalTranslationService, IDisposable
{
    public const string EngineName = "firefox";
    private const string FolderName = "TranslationModels";

    private readonly ILogger _logger = Log.ForContext<LocalTranslationService>();
    private readonly IMessenger _messenger;
    private readonly IWinoLogger _winoLogger;
    private readonly InstalledModelStore _store;
    private readonly Func<HttpMessageHandler> _handlerFactory;
    private readonly Lazy<TranslationEngine> _engine;
    private readonly LanguageDetector _detector = new();

    // Changes to the models folder (install, remove, delete a damaged model) and translations never overlap: a model in
    // use is never deleted, and a model being moved into place is never loaded.
    private readonly SemaphoreSlim _folderGate = new(1, 1);

    // One install at a time, so two requests for the same direction never download it twice side by side.
    private readonly SemaphoreSlim _installGate = new(1, 1);

    // Models whose files were hashed in this process (pair and version).
    private readonly ConcurrentDictionary<string, bool> _verified = new(StringComparer.Ordinal);
    private int _leftoversCleaned;
    private bool _disposed;

    public LocalTranslationService(IApplicationConfiguration configuration, IMessenger messenger, IWinoLogger winoLogger)
        : this(configuration, messenger, winoLogger, FirefoxModelDownloader.CreateDefaultHandler)
    {
    }

    /// <summary>
    /// Verification seam: a scratch program passes a handler that answers from a local stub. Internal on purpose, so no
    /// configuration, preference or registration can point the shipped app at another server.
    /// </summary>
    internal LocalTranslationService(IApplicationConfiguration configuration, IMessenger messenger, IWinoLogger winoLogger, Func<HttpMessageHandler> handlerFactory)
    {
        _messenger = messenger;
        _winoLogger = winoLogger;
        _handlerFactory = handlerFactory;
        _store = new InstalledModelStore(Path.Combine(configuration.ApplicationDataFolderPath, FolderName));
        _engine = new Lazy<TranslationEngine>(() => new TranslationEngine(new TranslationEngineOptions
        {
            ModelsDirectory = _store.ModelsDirectory,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            IdleUnload = TimeSpan.FromMinutes(2),
            MaxLoadedModels = 2,
        }), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    // Only the Windows and Linux readers can ask for the download and show its progress; elsewhere on-device
    // translation stays unavailable rather than offering a Translate button that cannot finish.
    public bool IsSupported => (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && FirefoxModelCatalog.Models.Count > 0;

    public IReadOnlyList<LocalTranslationPair> GetOfferedPairs()
        => [.. FirefoxModelCatalog.Models.Select(static m => m.Pair).OrderBy(static p => p.From, StringComparer.Ordinal).ThenBy(static p => p.To, StringComparer.Ordinal)];

    public async Task<IReadOnlyList<LocalTranslationModelInfo>> GetInstalledModelsAsync(CancellationToken cancellationToken = default)
    {
        await _folderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => (IReadOnlyList<LocalTranslationModelInfo>)[.. _store.List()
                .OrderBy(static m => m.Pair.From, StringComparer.Ordinal).ThenBy(static m => m.Pair.To, StringComparer.Ordinal)
                .Select(static m => new LocalTranslationModelInfo(m.Pair, m.Version, m.Size))], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _folderGate.Release();
        }
    }

    public async Task<LocalTranslationRequirement> GetRequirementAsync(string sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default)
    {
        var source = LocalTranslationLanguages.Normalize(sourceLanguage);
        var target = LocalTranslationLanguages.Normalize(targetLanguage);
        if (source is null || target is null)
            return LocalTranslationRequirement.NotOffered(sourceLanguage ?? string.Empty, targetLanguage ?? string.Empty);
        if (source == target)
            return new LocalTranslationRequirement(source, target, true, [], []);
        if (FirefoxModelCatalog.Route(source, target) is not { } route)
            return LocalTranslationRequirement.NotOffered(source, target);

        // A model with a file of the wrong size is downloaded again by InstallAsync, so the consent must name it too.
        var usable = await Task.Run(() => route.Select(pair => _store.Find(pair) is { } model && InstalledModelStore.HasFilesOfExpectedSize(model)).ToArray(), cancellationToken).ConfigureAwait(false);
        var missing = new List<LocalTranslationModelDownload>();
        for (var i = 0; i < route.Count; i++)
        {
            if (!usable[i] && FirefoxModelCatalog.Find(route[i]) is { } model)
                missing.Add(new LocalTranslationModelDownload(model.Pair, model.Version, model.Size));
        }

        return new LocalTranslationRequirement(source, target, true, route, missing);
    }

    public string? DetectLanguage(string text)
        => string.IsNullOrWhiteSpace(text) ? null : _detector.Detect(ProtectedMarker().Replace(text, " "))?.Language;

    public async Task InstallAsync(LocalTranslationRequirement requirement, IProgress<LocalTranslationInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requirement);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The requirement comes from a caller: only what the embedded catalogue says is downloaded, never its sizes or versions.
        var models = new List<FirefoxModel>();
        foreach (var pair in requirement.Missing.Select(static m => m.Pair).Concat(requirement.Route).Distinct())
            models.Add(FirefoxModelCatalog.Find(pair) ?? throw new LocalTranslationException(LocalTranslationError.NotOffered, pair));

        await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _leftoversCleaned, 1) == 0)
                await RunOnFolderAsync(_store.CleanLeftovers, cancellationToken).ConfigureAwait(false);

            var toInstall = new List<FirefoxModel>();
            foreach (var model in models)
            {
                if (await Task.Run(() => _store.Find(model.Pair) is not { } installed || !InstalledModelStore.HasFilesOfExpectedSize(installed), cancellationToken).ConfigureAwait(false))
                    toInstall.Add(model);
            }

            if (toInstall.Count == 0)
                return;

            var total = toInstall.Sum(static m => m.Size);
            long done = 0;
            var staged = new List<(FirefoxModel Model, string Directory)>();
            var current = toInstall[0];
            var committed = 0;
            try
            {
                for (var index = 0; index < toInstall.Count; index++)
                {
                    current = toInstall[index];
                    var report = new ProgressReporter(progress, current.Pair, index + 1, toInstall.Count, total);
                    report.Report(done);
                    var directory = _store.CreateStagingDirectory(current.Pair);
                    staged.Add((current, directory));
                    await DownloadOneAsync(current, directory, bytes => report.Report(done += bytes), cancellationToken).ConfigureAwait(false);
                    report.Report(done, force: true);
                }

                // Every model of the request is put in place only once all of them passed their checks, so a cancel or a
                // failure on the second model of a route through English leaves nothing installed, as the screen says.
                await RunOnFolderAsync(() =>
                {
                    // A folder being replaced may still be loaded with its older version.
                    if (_engine.IsValueCreated)
                        _engine.Value.UnloadAll();
                    foreach (var (model, directory) in staged.ToArray())
                    {
                        current = model;
                        _store.Commit(model, directory);
                        staged.Remove((model, directory));
                        committed++;
                        _verified[VerifiedKey(model.Pair, model.Version)] = true;
                        _logger.Information("Translation model {Pair} {Version} installed ({Bytes} bytes)", model.Pair.ToString(), model.Version, model.Size);
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.Information("Translation model {Pair} download canceled", current.Pair.ToString());
                throw;
            }
            catch (Exception exception) when (exception is OperationCanceledException or ModelDownloadException or HttpRequestException or IOException or UnauthorizedAccessException)
            {
                // An OperationCanceledException nobody asked for is a connect timeout of the handler.
                var error = IsDiskFull(exception) ? LocalTranslationError.NotEnoughSpace : LocalTranslationError.DownloadFailed;
                _logger.Warning("Translation model {Pair} download failed ({Error}): {Type} {Reason}", current.Pair.ToString(), error, exception.GetType().Name, exception.Message);
                throw new LocalTranslationException(error, current.Pair, exception);
            }
            finally
            {
                foreach (var (_, directory) in staged)
                    TryDeleteStaging(directory);
                if (committed > 0)
                    _messenger.Send(new LocalTranslationModelsChanged());
            }
        }
        finally
        {
            _store.DeleteStagingIfEmpty();
            _installGate.Release();
        }
    }

    private async Task DownloadOneAsync(FirefoxModel model, string staging, Action<long> received, CancellationToken cancellationToken)
    {
        using var downloader = new FirefoxModelDownloader(_handlerFactory());
        foreach (var file in model.Files)
        {
            // The catalogue name was checked against the names the engine reads; resolve it once more so it cannot leave the folder.
            var destination = Path.GetFullPath(Path.Combine(staging, file.Name));
            if (!string.Equals(Path.GetDirectoryName(destination), Path.GetFullPath(staging), StringComparison.Ordinal))
                throw new ModelDownloadException($"{model.Pair}: a file name leaves the model folder.");
            await downloader.DownloadAsync(file, destination, received, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A local write failed for lack of space (Windows ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL, ENOSPC elsewhere).</summary>
    private static bool IsDiskFull(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is IOException and not HttpIOException &&
                current.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28)
                return true;
        }

        return false;
    }

    public async Task RemoveAsync(LocalTranslationPair pair, CancellationToken cancellationToken = default)
    {
        var removed = false;
        await RunOnFolderAsync(() =>
        {
            var directory = _store.GetModelDirectory(new LocalTranslationPair(pair.From, pair.To));
            if (!FirefoxModelCatalog.IsLanguage(pair.From) || !FirefoxModelCatalog.IsLanguage(pair.To) || !Directory.Exists(directory))
                return;

            if (_engine.IsValueCreated)
                _engine.Value.UnloadAll();
            _store.Delete(directory);
            removed = true;
        }, cancellationToken).ConfigureAwait(false);

        if (removed)
        {
            _logger.Information("Translation model {Pair} removed", pair.ToString());
            _messenger.Send(new LocalTranslationModelsChanged());
        }
    }

    public async Task<LocalTranslationResult> TranslateAsync(IReadOnlyList<string> texts, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var target = LocalTranslationLanguages.Normalize(targetLanguage) ?? throw new ArgumentException("A target language is required.", nameof(targetLanguage));
        var named = LocalTranslationLanguages.Normalize(sourceLanguage);
        var source = named
                     ?? DetectLanguage(string.Join('\n', texts))
                     ?? throw new LocalTranslationException(LocalTranslationError.LanguageNotDetected);

        // A language the user named is used for every paragraph; a detected one lets a paragraph clearly in another
        // language (a quoted reply) be translated from that language with another installed model.
        var otherLanguages = named is null;

        if (source == target)
            return new LocalTranslationResult(texts, source, $"{EngineName}:");

        var route = FirefoxModelCatalog.Route(source, target) ?? throw new LocalTranslationException(LocalTranslationError.NotOffered, new LocalTranslationPair(source, target));

        await _folderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Every model the engine may load for this request is checked before it runs: the route, and with
            // otherLanguages the other installed models that lead to the target, which a paragraph in a third language
            // uses. Their versions name the cache entry, since they can change the text.
            var installed = await Task.Run(_store.List, cancellationToken).ConfigureAwait(false);
            var models = new List<InstalledModel>();
            foreach (var pair in PairsThatMayTranslate(route, installed.Select(static m => m.Pair), target, otherLanguages))
            {
                var isRoute = route.Contains(pair);
                if (installed.Find(m => m.Pair == pair) is not { } model)
                    throw new LocalTranslationException(LocalTranslationError.NotInstalled, pair);
                if (!await EnsureVerifiedAsync(model, throwWhenDamaged: isRoute, cancellationToken).ConfigureAwait(false))
                    continue;
                models.Add(model);
            }

            TranslationOutput output;
            try
            {
                output = await _engine.Value.TranslateAsync(texts, source, target, otherLanguages, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // The files passed their hash; look again at every installed model, delete what fails and report it. A
                // model whose files are intact but cannot be read is reported as a failure and kept: downloading it
                // again would not help.
                await DeleteDamagedAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }

            return new LocalTranslationResult(output.Texts, source, CreateModelKey(models.Select(static m => (m.Pair, m.Version))), output.UntranslatedTexts);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or LocalTranslationException or ObjectDisposedException))
        {
            _winoLogger.CaptureException(exception, "LocalTranslation");
            throw new LocalTranslationException(exception is DamagedModelException damaged ? LocalTranslationError.ModelDamaged : LocalTranslationError.Failed,
                exception is DamagedModelException d ? d.Pair : null, exception);
        }
        finally
        {
            _folderGate.Release();
        }
    }

    /// <summary>"firefox:fr-en@2.0" or "firefox:fr-en@2.0+en-de@2.1": the engine and every model version, for the cache key.</summary>
    public static string CreateModelKey(IEnumerable<(LocalTranslationPair Pair, string Version)> models)
        => $"{EngineName}:{string.Join('+', models.Select(static m => $"{m.Pair}@{m.Version}"))}";

    /// <summary>
    /// The key of <see cref="TranslateAsync"/>'s result, known before translating: <paramref name="route"/> and, when the
    /// source language was detected rather than named (<paramref name="otherLanguages"/>), every installed model that
    /// leads to <paramref name="targetLanguage"/>, with its version.
    /// </summary>
    public static string CreateModelKey(IReadOnlyList<LocalTranslationPair> route, IReadOnlyList<LocalTranslationModelInfo> installed, string targetLanguage, bool otherLanguages)
        => CreateModelKey(PairsThatMayTranslate(route, installed.Select(static m => m.Pair), LocalTranslationLanguages.Normalize(targetLanguage) ?? targetLanguage, otherLanguages)
            .Select(pair => (pair, installed.FirstOrDefault(m => m.Pair == pair)?.Version ?? "?")));

    /// <summary>
    /// The directions the engine may load: <paramref name="route"/> first, then, with <paramref name="otherLanguages"/>,
    /// the installed ones that reach <paramref name="target"/> directly or through English.
    /// </summary>
    private static List<LocalTranslationPair> PairsThatMayTranslate(IReadOnlyList<LocalTranslationPair> route, IEnumerable<LocalTranslationPair> installed, string target, bool otherLanguages)
    {
        var pairs = new List<LocalTranslationPair>(route);
        if (!otherLanguages)
            return pairs;

        var available = installed.ToHashSet();
        var throughEnglish = available.Contains(new LocalTranslationPair("en", target));
        foreach (var pair in available.OrderBy(static p => p.From, StringComparer.Ordinal).ThenBy(static p => p.To, StringComparer.Ordinal))
        {
            if (!pairs.Contains(pair) && (pair.To == target || (throughEnglish && pair.To == "en")))
                pairs.Add(pair);
        }

        return pairs;
    }

    /// <summary>False (after deleting it) when <paramref name="model"/> is damaged and <paramref name="throwWhenDamaged"/> is false.</summary>
    private async Task<bool> EnsureVerifiedAsync(InstalledModel model, bool throwWhenDamaged, CancellationToken cancellationToken)
    {
        // Sizes on every use (cheap), the hash of every file on the first use in this process.
        var key = VerifiedKey(model.Pair, model.Version);
        var intact = _verified.ContainsKey(key)
            ? await Task.Run(() => InstalledModelStore.HasFilesOfExpectedSize(model), cancellationToken).ConfigureAwait(false)
            : await Task.Run(() => InstalledModelStore.VerifyAsync(model, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!intact)
        {
            DeleteDamaged(model);
            return throwWhenDamaged ? throw new LocalTranslationException(LocalTranslationError.ModelDamaged, model.Pair) : false;
        }

        _verified[key] = true;
        return true;
    }

    /// <summary>Hashes every installed model again and deletes those that fail. Called with the folder gate held.</summary>
    private async Task DeleteDamagedAsync(CancellationToken cancellationToken)
    {
        if (_engine.IsValueCreated)
            _engine.Value.UnloadAll();

        foreach (var model in await Task.Run(_store.List, cancellationToken).ConfigureAwait(false))
        {
            if (!await Task.Run(() => InstalledModelStore.VerifyAsync(model, cancellationToken), cancellationToken).ConfigureAwait(false))
            {
                DeleteDamaged(model);
                throw new DamagedModelException(model.Pair);
            }
        }
    }

    private void DeleteDamaged(InstalledModel model)
    {
        _verified.TryRemove(VerifiedKey(model.Pair, model.Version), out _);
        _logger.Warning("Translation model {Pair} {Version} is damaged and was deleted", model.Pair.ToString(), model.Version);
        try
        {
            if (_engine.IsValueCreated)
                _engine.Value.UnloadAll();
            _store.Delete(model.Directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _winoLogger.CaptureException(exception, "DeleteDamagedTranslationModel");
        }

        _messenger.Send(new LocalTranslationModelsChanged());
    }

    private async Task RunOnFolderAsync(Action action, CancellationToken cancellationToken)
    {
        await _folderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(action, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _folderGate.Release();
        }
    }

    private static void TryDeleteStaging(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string VerifiedKey(LocalTranslationPair pair, string version) => $"{pair}@{version}";

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_engine.IsValueCreated)
            _engine.Value.Dispose();
    }

    [GeneratedRegex(@"⟦/?[ip]\d+⟧", RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedMarker();

    private sealed class DamagedModelException(LocalTranslationPair pair) : Exception($"The translation model {pair} is damaged.")
    {
        public LocalTranslationPair Pair { get; } = pair;
    }

    /// <summary>Reports at most every 256 KB, so a fast download does not flood the screen.</summary>
    private sealed class ProgressReporter(IProgress<LocalTranslationInstallProgress>? progress, LocalTranslationPair pair, int index, int count, long total)
    {
        private const long Step = 256 * 1024;
        private long _last = -1;

        public void Report(long done, bool force = false)
        {
            if (progress is null || (!force && _last >= 0 && done - _last < Step))
                return;
            _last = done;
            progress.Report(new LocalTranslationInstallProgress(pair, index, count, done, total));
        }
    }
}
