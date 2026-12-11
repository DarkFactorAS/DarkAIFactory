using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using DFCommonLib.Logger;

namespace AiDashboard.Speech;

/// <summary>
/// whisper.cpp settings (section <c>Whisper</c>, env <c>Whisper__ServerUrl</c> etc.).
/// <c>ServerUrl</c> points at a running <c>whisper-server</c> (whisper.cpp's HTTP server, e.g. on the Docker host via
/// <c>http://host.docker.internal:8178</c>); when it is empty the local <c>whisper-cli</c> (<c>Bin</c>) is run with
/// <c>Model</c>, as in ThorDashboard.
/// </summary>
public sealed record WhisperOptions(string ServerUrl, string Bin, string Model, string Language)
{
    public static WhisperOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Whisper");
        string Value(string key, string fallback) =>
            section[key] is { Length: > 0 } value ? value.Trim() : fallback;
        return new WhisperOptions(
            Value("ServerUrl", string.Empty),
            Value("Bin", "whisper-cli"),
            Value("Model", Path.Combine(AppContext.BaseDirectory, "models", "ggml-small.bin")),
            Value("Language", "no"));
    }
}

public sealed record WhisperStatus(bool Available, string Mode, string Model, string Language, IReadOnlyList<string> Problems);

public interface IWhisperTranscriber
{
    WhisperStatus Status();

    /// <summary>Transcribes 16 kHz mono PCM16 WAV and returns the text.</summary>
    Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken);
}

public sealed class WhisperTranscriber(WhisperOptions options, IHttpClientFactory httpClientFactory) : IWhisperTranscriber
{
    public WhisperStatus Status()
    {
        if (TryGetServer(out var server))
        {
            return new WhisperStatus(true, "server", server.Authority, options.Language, []);
        }

        var problems = new List<string>();
        if (FindOnPath(options.Bin) is null)
        {
            problems.Add($"Could not find \"{options.Bin}\" (install whisper.cpp, or set Whisper__ServerUrl to a whisper-server)");
        }

        if (!File.Exists(options.Model))
        {
            problems.Add($"Could not find the model {options.Model} (set Whisper__Model)");
        }

        return new WhisperStatus(problems.Count == 0, "cli", Path.GetFileName(options.Model), options.Language, problems);
    }

    public Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken) =>
        TryGetServer(out var server)
            ? ViaServerAsync(server, wav, cancellationToken)
            : ViaCliAsync(wav, cancellationToken);

    private bool TryGetServer(out Uri server)
    {
        if (Uri.TryCreate(options.ServerUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            server = uri;
            return true;
        }

        server = null!;
        return false;
    }

    // whisper-server: POST /inference (multipart "file"), response_format=json → {"text": "..."}.
    private async Task<string> ViaServerAsync(Uri server, byte[] wav, CancellationToken cancellationToken)
    {
        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(5);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent(options.Language), "language");
        form.Add(new StringContent("0"), "temperature");
        using var response = await client.PostAsync(new Uri(server, "inference"), form, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"whisper-server returned {(int)response.StatusCode}.");
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
            ? Clean(text.GetString())
            : throw new InvalidOperationException("whisper-server returned no text.");
    }

    private async Task<string> ViaCliAsync(byte[] wav, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"aidashboard-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(path, wav, cancellationToken);
        try
        {
            var startInfo = new ProcessStartInfo(options.Bin)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[]
                     {
                         "-m", options.Model, "-l", options.Language, "-f", path, "-nt", "-np",
                         "-t", Math.Clamp(Environment.ProcessorCount - 1, 1, 8).ToString(),
                     })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start whisper-cli.");
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }
            if (process.ExitCode != 0)
            {
                var last = (await error).Trim().Split('\n').LastOrDefault() ?? string.Empty;
                throw new InvalidOperationException($"whisper-cli exited with code {process.ExitCode}: {last}");
            }

            return Clean(await output);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Clean(string? text) =>
        System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();

    private static string? FindOnPath(string bin)
    {
        if (Path.IsPathRooted(bin))
        {
            return File.Exists(bin) ? bin : null;
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, bin))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// <c>GET /api/transcribe/status</c> (public) and <c>POST /api/transcribe</c> (logged in; body: 16 kHz mono PCM16
/// WAV recorded in the browser; answer <c>{ text, ms }</c>). Web Speech runs in the browser and needs no endpoint.
/// </summary>
public static class TranscribeEndpoints
{
    public const int MaxBytes = 25 * 1024 * 1024; // ~13 minutes of 16 kHz mono PCM16

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/transcribe/status", (IWhisperTranscriber whisper) => Results.Ok(whisper.Status()));
        app.MapPost("/api/transcribe", HandleAsync).RequireAuthorization();
    }

    public static async Task<IResult> HandleAsync(HttpRequest request, IWhisperTranscriber whisper, CancellationToken cancellationToken)
    {
        var status = whisper.Status();
        if (!status.Available)
        {
            return Results.Json(new { error = string.Join(". ", status.Problems) }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (request.ContentLength > MaxBytes)
        {
            return Results.Json(new { error = "The recording is too large." }, statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(
                   chunk.AsMemory(0, Math.Min(chunk.Length, MaxBytes + 1 - (int)buffer.Length)), cancellationToken)) > 0)
        {
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            if (buffer.Length > MaxBytes)
            {
                return Results.Json(new { error = "The recording is too large." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        }

        var wav = buffer.ToArray();
        if (wav.Length == 0)
        {
            return Results.BadRequest(new { error = "Empty recording." });
        }

        if (!IsWav(wav))
        {
            return Results.Json(new { error = "Expected WAV audio." }, statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var text = await whisper.TranscribeAsync(wav, cancellationToken);
            return Results.Ok(new { text, ms = stopwatch.ElapsedMilliseconds });
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException or
                                       System.ComponentModel.Win32Exception or IOException ||
                                   ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DFLogger.LogOutput(DFLogLevel.WARNING, "Transcribe", ex.Message);
            return Results.Json(new { error = $"Transcription failed: {ex.Message}" }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    public static bool IsWav(byte[] data) =>
        data.Length >= 12 &&
        data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
        data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E';
}
