using AiTeam.Configuration;
using Xunit;

namespace AiDashboard.Tests;

public sealed class SpeechLanguageSettingsTests
{
    [Theory]
    [InlineData("nb-NO", "nb-NO")]
    [InlineData(" en-us ", "en-US")]
    [InlineData("", "nb-NO")]
    [InlineData("sv-SE", "nb-NO")]
    public void ParseSpeechLanguage_ReturnsCanonicalOrDefault(string input, string expected) =>
        Assert.Equal(expected, IntegrationSettingsRepository.ParseSpeechLanguage(input));

    [Fact]
    public void SpeechLanguage_DefaultsAndFallsBack()
    {
        var settings = new DashboardSettings();
        Assert.Equal("nb-NO", settings.SpeechLanguage);
        settings.SpeechLanguage = "EN-us";
        Assert.Equal("en-US", settings.SpeechLanguage);
        settings.SpeechLanguage = "sv-SE";
        Assert.Equal("nb-NO", settings.SpeechLanguage);
        settings.SpeechLanguage = null;
        Assert.Equal("nb-NO", settings.SpeechLanguage);
    }
}
