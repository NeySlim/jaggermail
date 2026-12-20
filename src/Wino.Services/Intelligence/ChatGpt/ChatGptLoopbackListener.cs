#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Translations;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// The redirect of one sign-in attempt, on 127.0.0.1 only and only while the attempt waits. Accepts a GET of
/// <c>/auth/callback</c> addressed to <c>127.0.0.1:port</c> whose single <c>state</c> matches the attempt; anything
/// else gets an error page and the attempt keeps waiting, so an unrelated request cannot end it.
/// </summary>
internal sealed class ChatGptLoopbackListener : IDisposable
{
    public const string CallbackPath = "/auth/callback";

    private const int MaxRequestBytes = 16 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private static readonly ILogger Logger = Log.ForContext<ChatGptLoopbackListener>();

    private readonly TcpListener _listener;

    private ChatGptLoopbackListener(TcpListener listener)
    {
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        RedirectUri = new Uri($"http://127.0.0.1:{Port}{CallbackPath}");
    }

    public int Port { get; }

    /// <summary>Always 127.0.0.1, never <c>localhost</c>; only the port varies between attempts.</summary>
    public Uri RedirectUri { get; }

    public static ChatGptLoopbackListener Start(int preferredPort)
    {
        int[] ports = preferredPort > 0 ? [preferredPort, 0] : [0];
        foreach (var port in ports)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                // Without it, another program of the same user could bind 127.0.0.1 on this port too and take the redirect.
                if (OperatingSystem.IsWindows())
                    listener.ExclusiveAddressUse = true;
                listener.Start();
                return new ChatGptLoopbackListener(listener);
            }
            catch (SocketException) when (port != 0)
            {
                listener.Dispose();
            }
        }

        throw new InvalidOperationException("Unreachable: port 0 always binds or throws.");
    }

    public async Task<ChatGptCallback> WaitForCallbackAsync(string expectedState, CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<ChatGptCallback>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
        try
        {
            while (!result.Task.IsCompleted)
            {
                var accept = _listener.AcceptTcpClientAsync(cancellationToken).AsTask();
                if (await Task.WhenAny(accept, result.Task).ConfigureAwait(false) != accept)
                {
                    _ = accept.ContinueWith(static t => t.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                    break;
                }

                TcpClient client;
                try
                {
                    client = await accept.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                _ = Task.Run(() => HandleAsync(client, expectedState, result, cancellationToken), CancellationToken.None);
            }
        }
        catch (SocketException) when (cancellationToken.IsCancellationRequested)
        {
        }

        return await result.Task.ConfigureAwait(false);
    }

    public void Dispose() => _listener.Stop();

    private async Task HandleAsync(TcpClient client, string expectedState, TaskCompletionSource<ChatGptCallback> result, CancellationToken cancellationToken)
    {
        var handedOver = false;
        try
        {
            var stream = client.GetStream();
            string? head;
            using (var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                read.CancelAfter(ReadTimeout);
                try
                {
                    head = await ReadHeadAsync(stream, read.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
                {
                    return;
                }
            }

            if (head is null || !TryParse(head, out var method, out var path, out var query, out var host))
            {
                await WriteAsync(stream, "400 Bad Request", ChatGptLoopbackPage.Unknown()).ConfigureAwait(false);
                return;
            }

            if (!string.Equals(host, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) || path != CallbackPath)
            {
                await WriteAsync(stream, "404 Not Found", ChatGptLoopbackPage.Unknown()).ConfigureAwait(false);
                return;
            }

            if (method != "GET")
            {
                await WriteAsync(stream, "405 Method Not Allowed", ChatGptLoopbackPage.Unknown()).ConfigureAwait(false);
                return;
            }

            if (ParseQuery(query) is not { } parameters ||
                !parameters.TryGetValue("state", out var state) ||
                !ChatGptOAuthClient.FixedTimeEquals(state, expectedState) ||
                result.Task.IsCompleted)
            {
                Logger.Information("The ChatGPT sign-in listener answered a request that does not belong to the attempt");
                await WriteAsync(stream, "400 Bad Request", ChatGptLoopbackPage.Unknown()).ConfigureAwait(false);
                return;
            }

            var callback = new ChatGptCallback(client, parameters);
            handedOver = result.TrySetResult(callback);
            if (!handedOver)
                await WriteAsync(stream, "400 Bad Request", ChatGptLoopbackPage.Unknown()).ConfigureAwait(false);
        }
        finally
        {
            if (!handedOver)
                client.Dispose();
        }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return null;

            length += read;
            var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return Encoding.ASCII.GetString(buffer, 0, end);
        }

        return null;
    }

    private static bool TryParse(string head, out string method, out string path, out string query, out string? host)
    {
        method = path = query = string.Empty;
        host = null;
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !parts[1].StartsWith('/'))
            return false;

        method = parts[0];
        var separator = parts[1].IndexOf('?');
        path = separator < 0 ? parts[1] : parts[1][..separator];
        query = separator < 0 ? string.Empty : parts[1][(separator + 1)..];
        foreach (var line in lines[1..])
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || !line.AsSpan(0, colon).Trim().Equals("Host", StringComparison.OrdinalIgnoreCase))
                continue;
            if (host is not null)
                return false;
            host = line[(colon + 1)..].Trim();
        }

        return true;
    }

    /// <summary>The query's parameters, or null when one is repeated (an answer that names two states or codes is not trusted).</summary>
    private static Dictionary<string, string>? ParseQuery(string query)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var name = Decode(equals < 0 ? pair : pair[..equals]);
            var value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
            if (!parameters.TryAdd(name, value))
                return null;
        }

        return parameters;
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    internal static async Task WriteAsync(NetworkStream stream, string status, string html)
    {
        var content = Encoding.UTF8.GetBytes(html);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {content.Length}\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n" +
            "Connection: close\r\n\r\n");

        using var timeout = new CancellationTokenSource(ReadTimeout);
        try
        {
            await stream.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(content, timeout.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            Logger.Debug("The browser closed the ChatGPT sign-in connection before the page was sent");
        }
    }
}

/// <summary>The redirect that carried the attempt's state; the browser waits on it until the attempt's outcome is known.</summary>
internal sealed class ChatGptCallback(TcpClient client, IReadOnlyDictionary<string, string> parameters) : IAsyncDisposable
{
    private int _responded;

    public IReadOnlyDictionary<string, string> Parameters { get; } = parameters;

    public string? this[string name] => Parameters.TryGetValue(name, out var value) ? value : null;

    public async Task RespondAsync(bool succeeded)
    {
        if (Interlocked.Exchange(ref _responded, 1) != 0)
            return;

        try
        {
            await ChatGptLoopbackListener.WriteAsync(client.GetStream(), "200 OK", ChatGptLoopbackPage.Outcome(succeeded)).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await RespondAsync(false).ConfigureAwait(false);
        client.Dispose();
    }
}

internal static class ChatGptLoopbackPage
{
    public static string Outcome(bool succeeded) => succeeded
        ? Render(Translator.ChatGpt_Loopback_SuccessTitle, string.Format(Translator.ChatGpt_Loopback_SuccessFormat, ForkBranding.Mail))
        : Render(Translator.ChatGpt_Loopback_FailureTitle, string.Format(Translator.ChatGpt_Loopback_FailureFormat, ForkBranding.Mail));

    public static string Unknown() => Render(ForkBranding.Mail, Translator.ChatGpt_Loopback_Unknown);

    private static string Render(string heading, string message)
        => "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">" +
           $"<meta name=\"referrer\" content=\"no-referrer\"><title>{WebUtility.HtmlEncode(ForkBranding.Mail)}</title></head>" +
           "<body style=\"font-family:system-ui,sans-serif;margin:3rem auto;max-width:32rem;padding:0 1rem\">" +
           $"<h1 style=\"font-size:1.4rem\">{WebUtility.HtmlEncode(heading)}</h1><p>{WebUtility.HtmlEncode(message)}</p></body></html>";
}
