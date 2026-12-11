using System.Text;
using System.ComponentModel;
using System.Diagnostics;
using AiDashboard.Speech;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiDashboard.Tests;

public sealed class TranscribeTests
{
    private sealed class FakeWhisper(bool available, string text = "hello") : IWhisperTranscriber
    {
        public byte[]? Received { get; private set; }
        public WhisperStatus Status() => new(available, "server", "x", "no", available ? [] : ["not installed"]);

        public Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken)
        {
            Received = wav;
            return Task.FromResult(text);
        }
    }

    private static byte[] Wav() => [.. Encoding.ASCII.GetBytes("RIFF"), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes("WAVEfmt ")];

    private static async Task<(int Status, string Body)> Run(IResult result)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    private static HttpRequest Request(byte[] body)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        return context.Request;
    }

    [Fact]
    public async Task Wav_IsTranscribed()
    {
        var whisper = new FakeWhisper(true, "lag en ny oppgave");
        var (status, body) = await Run(await TranscribeEndpoints.HandleAsync(Request(Wav()), whisper, CancellationToken.None));

        Assert.Equal(200, status);
        Assert.Contains("lag en ny oppgave", body);
        Assert.NotNull(whisper.Received);
    }

    [Fact]
    public async Task NotWav_Is415()
    {
        var (status, _) = await Run(await TranscribeEndpoints.HandleAsync(
            Request(Encoding.ASCII.GetBytes("not a wav file")), new FakeWhisper(true), CancellationToken.None));
        Assert.Equal(415, status);
    }

    [Fact]
    public async Task ChunkedRecording_StopsReadingAtSizeLimit()
    {
        var request = Request(new byte[TranscribeEndpoints.MaxBytes + 100_000]);
        request.ContentLength = null;
        var whisper = new FakeWhisper(true);

        var (status, _) = await Run(await TranscribeEndpoints.HandleAsync(request, whisper, CancellationToken.None));

        Assert.Equal(413, status);
        Assert.Equal(TranscribeEndpoints.MaxBytes + 1, request.Body.Position);
        Assert.Null(whisper.Received);
    }

    [Fact]
    public async Task ChunkedRecording_AtSizeLimit_IsAccepted()
    {
        var bytes = new byte[TranscribeEndpoints.MaxBytes];
        Wav().CopyTo(bytes, 0);
        var request = Request(bytes);
        request.ContentLength = null;
        var whisper = new FakeWhisper(true);

        var (status, _) = await Run(await TranscribeEndpoints.HandleAsync(request, whisper, CancellationToken.None));

        Assert.Equal(200, status);
        Assert.Equal(bytes.Length, whisper.Received!.Length);
    }

    [Fact]
    public async Task WhisperNotReady_Is503WithProblems()
    {
        var (status, body) = await Run(await TranscribeEndpoints.HandleAsync(Request(Wav()), new FakeWhisper(false), CancellationToken.None));
        Assert.Equal(503, status);
        Assert.Contains("not installed", body);
    }

    [Fact]
    public void Status_ServerUrlMeansAvailable_CliNeedsBinaryAndModel()
    {
        var server = new WhisperTranscriber(new WhisperOptions("http://host.docker.internal:8178", "whisper-cli", "/none", "no"), null!);
        Assert.True(server.Status().Available);
        Assert.Equal("server", server.Status().Mode);

        var cli = new WhisperTranscriber(new WhisperOptions("", "definitely-not-a-whisper-binary", "/no/such/model.bin", "no"), null!);
        var status = cli.Status();
        Assert.False(status.Available);
        Assert.Equal(2, status.Problems.Count);
    }

    [Theory]
    [InlineData("ftp://example.com")]
    [InlineData("file:///tmp/whisper")]
    [InlineData("mailto:test@example.com")]
    public async Task NonHttpServerUrl_FallsBackToCli(string url)
    {
        var cli = new WhisperTranscriber(new WhisperOptions(url, "/no/such/whisper-binary", "/no/such/model.bin", "no"), null!);

        Assert.Equal("cli", cli.Status().Mode);
        Assert.False(cli.Status().Available);
        await Assert.ThrowsAsync<Win32Exception>(() => cli.TranscribeAsync(Wav(), CancellationToken.None));
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://example.com")]
    public void HttpServerUrl_IsAvailable(string url)
    {
        var server = new WhisperTranscriber(new WhisperOptions(url, "", "", "no"), null!);
        Assert.True(server.Status().Available);
        Assert.Equal("server", server.Status().Mode);
    }

    [Fact]
    public async Task CliCancellation_TerminatesProcess()
    {
        if (OperatingSystem.IsWindows()) return;

        var directory = Path.Combine(Path.GetTempPath(), $"whisper-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "whisper");
        var pidFile = Path.Combine(directory, "pid");
        await File.WriteAllTextAsync(script, $"#!/bin/sh\necho $$ > '{pidFile}'\nexec sleep 60\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var cancellation = new CancellationTokenSource();
        try
        {
            var cli = new WhisperTranscriber(new WhisperOptions("", script, "", "no"), null!);
            var task = cli.TranscribeAsync(Wav(), cancellation.Token);
            string pid = "";
            for (var i = 0; i < 100 && string.IsNullOrWhiteSpace(pid); i++)
            {
                if (File.Exists(pidFile)) pid = await File.ReadAllTextAsync(pidFile);
                await Task.Delay(50);
            }

            Assert.False(string.IsNullOrWhiteSpace(pid));
            using var process = Process.GetProcessById(int.Parse(pid));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.True(process.HasExited);
        }
        finally
        {
            cancellation.Cancel();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Options_ReadFromConfiguration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Whisper:ServerUrl"] = " http://localhost:8178 ",
            ["Whisper:Language"] = "en",
        }).Build();
        var options = WhisperOptions.From(configuration);

        Assert.Equal("http://localhost:8178", options.ServerUrl);
        Assert.Equal("en", options.Language);
        Assert.Equal("whisper-cli", options.Bin);
    }
}
