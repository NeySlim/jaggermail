#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Wino.Services.LocalAi.Translation;

/// <summary>A model file was refused or could not be received. The message names the file and the reason only.</summary>
internal sealed class ModelDownloadException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// Downloads one catalogue file from <see cref="FirefoxModelCatalog.AttachmentHost"/> over HTTPS. The request is a plain
/// GET of the catalogue location: it carries nothing about the user or a mail (no cookie, no query, no referrer). A
/// redirect is followed only to the same host over HTTPS, at most three times. The body may not exceed the catalogue
/// size, its SHA-256 is checked before the file gets its final name, and a refused or interrupted file is deleted.
/// </summary>
internal sealed class FirefoxModelDownloader : IDisposable
{
    private const int MaximumRedirects = 3;
    private const int BufferSize = 81_920;

    /// <summary>A download that receives nothing for this long fails (there is no total timeout: the files are large).</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _client;

    /// <param name="handler">
    /// The real handler (<see cref="CreateDefaultHandler"/>) in the app. Only a verification program passes another one,
    /// through the internal constructor of <see cref="LocalTranslationService"/>; nothing in the configuration can.
    /// </param>
    public FirefoxModelDownloader(HttpMessageHandler handler)
    {
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static HttpMessageHandler CreateDefaultHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxResponseHeadersLength = 64,
    };

    /// <summary>
    /// Writes <paramref name="file"/> to <paramref name="destinationPath"/> (through a ".part" file next to it) and reports
    /// each block of bytes received to <paramref name="received"/>.
    /// </summary>
    public async Task DownloadAsync(FirefoxModelFile file, string destinationPath, Action<long> received, CancellationToken cancellationToken)
    {
        var partPath = destinationPath + ".part";
        try
        {
            using var response = await GetAsync(FirefoxModelCatalog.GetUri(file), file, cancellationToken).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } length && length != file.Size)
                throw new ModelDownloadException($"{file.Name}: the server announced {length} bytes instead of {file.Size}.");

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            long total = 0;
            try
            {
                await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
                {
                    while (true)
                    {
                        idle.CancelAfter(IdleTimeout);
                        int read;
                        try
                        {
                            read = await body.ReadAsync(buffer.AsMemory(0, BufferSize), idle.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new ModelDownloadException($"{file.Name}: nothing was received for {IdleTimeout.TotalSeconds:0} seconds.");
                        }

                        if (read == 0)
                            break;

                        // Bounded while reading: a server that sends more than the catalogue size is cut off at once.
                        total += read;
                        if (total > file.Size)
                            throw new ModelDownloadException($"{file.Name}: the server sent more than the expected {file.Size} bytes.");

                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        received(read);
                    }

                    await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (total != file.Size)
                throw new ModelDownloadException($"{file.Name}: received {total} bytes instead of {file.Size}.");

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, file.Sha256, StringComparison.Ordinal))
                throw new ModelDownloadException($"{file.Name}: the SHA-256 does not match the catalogue.");

            File.Move(partPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, FirefoxModelFile file, CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);

            // The connect timeout of the handler does not cover a server that accepts the connection and never answers.
            using var headers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headers.CancelAfter(IdleTimeout);
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ModelDownloadException($"{file.Name}: the server did not answer within {IdleTimeout.TotalSeconds:0} seconds.", exception);
            }

            if (response.IsSuccessStatusCode)
                return response;

            var status = (int)response.StatusCode;
            var location = response.Headers.Location;
            response.Dispose();
            if (status is < 300 or > 399)
                throw new ModelDownloadException($"{file.Name}: the server answered {status}.");
            if (location is null || redirects >= MaximumRedirects)
                throw new ModelDownloadException($"{file.Name}: too many or invalid redirects.");

            var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (!IsAllowed(next))
                throw new ModelDownloadException($"{file.Name}: a redirect to another host was refused.");
            uri = next;
        }
    }

    private static bool IsAllowed(Uri uri)
        => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
           string.Equals(uri.IdnHost, FirefoxModelCatalog.AttachmentHost, StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => _client.Dispose();
}
