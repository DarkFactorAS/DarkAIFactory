using System.Text;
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
