using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Microsoft.AspNetCore.Connections;

namespace AiDashboard.Auth;

/// <summary>
/// Kestrel connection middleware for the HTTPS listener: a connection that does not start with a
/// TLS handshake is a plain-HTTP request on the HTTPS port (for example Docker Desktop's port link,
/// which always opens http://). It is answered with a redirect to the same host, port and path over
/// https:// and closed; TLS connections pass through unchanged. Add it before <c>UseHttps</c>.
/// </summary>
public static class PlainHttpRedirect
{
    private const byte TlsHandshakeRecord = 0x16;
    private const int MaxRequestHeadBytes = 8 * 1024;
    private static readonly TimeSpan RequestHeadTimeout = TimeSpan.FromSeconds(5);
    private static readonly byte[] HeadTerminator = "\r\n\r\n"u8.ToArray();

    public static ConnectionDelegate Middleware(ConnectionDelegate next) => async connection =>
    {
        var input = connection.Transport.Input;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
        timeout.CancelAfter(RequestHeadTimeout);
        try
        {
            var result = await input.ReadAsync(timeout.Token);
            if (result.IsCanceled)
            {
                input.AdvanceTo(result.Buffer.Start);
                connection.Abort();
                return;
            }
            if (result.Buffer.IsEmpty)
            {
                input.AdvanceTo(result.Buffer.Start);
                return;
            }

            if (result.Buffer.FirstSpan[0] == TlsHandshakeRecord)
            {
                // Consume nothing, so the TLS layer reads the handshake from the start.
                input.AdvanceTo(result.Buffer.Start);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                await next(connection);
                return;
            }

            await RedirectAsync(connection, input, result, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            connection.Abort();
        }
    };

    private static async Task RedirectAsync(
        ConnectionContext connection,
        PipeReader input,
        ReadResult result,
        CancellationToken cancellationToken)
    {
        string? head = null;
        while (true)
        {
            var buffer = result.Buffer;
            var reader = new SequenceReader<byte>(buffer);
            if (reader.TryReadTo(out ReadOnlySequence<byte> headBytes, HeadTerminator))
            {
                if (headBytes.Length <= MaxRequestHeadBytes)
                {
                    head = Encoding.ASCII.GetString(headBytes);
                }
                input.AdvanceTo(reader.Position);
                break;
            }

            input.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted || buffer.Length > MaxRequestHeadBytes)
            {
                break;
            }
            result = await input.ReadAsync(cancellationToken);
            if (result.IsCanceled)
            {
                input.AdvanceTo(result.Buffer.Start);
                connection.Abort();
                return;
            }
        }

        var location = head is null ? null : BuildLocation(head);
        var response = location is null
            ? "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : $"HTTP/1.1 307 Temporary Redirect\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        await connection.Transport.Output.WriteAsync(Encoding.ASCII.GetBytes(response), connection.ConnectionClosed);
        await connection.Transport.Output.CompleteAsync();
    }

    /// <summary>The https:// URL for a plain-HTTP request head, or null when it is not a usable request.</summary>
    public static string? BuildLocation(string head)
    {
        var lines = head.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/", StringComparison.Ordinal))
        {
            return null;
        }

        var target = requestLine[1];
        if (target.Any(c => c < ' ' || c == (char)127))
        {
            return null;
        }
        if (!target.StartsWith('/') || target.StartsWith("//", StringComparison.Ordinal))
        {
            target = "/";
        }

        var host = lines.Skip(1)
            .Where(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
            .Select(line => line["Host:".Length..].Trim())
            .FirstOrDefault();
        // The Host header carries the published port (e.g. localhost:8281), which differs from the
        // container port, so it is kept as sent; reject anything that is not a plain host[:port].
        if (string.IsNullOrEmpty(host) || host.Any(c => c <= ' ' || c is '/' or '\\' or '@' or '?' or '#' or (char)127))
        {
            return null;
        }

        return $"https://{host}{target}";
    }
}
