using System.Text.Json.Serialization;
using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record LlmProviderRequest(bool? Paused);

public sealed record LlmProviderResponse(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt);

public static class LlmProviderEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/llm-providers", List).RequireAuthorization();
        // The PUT mutation (Update) is intentionally not exposed yet: the agent runtime does not
        // read llm_providers.paused, so pausing a provider would not stop any agents. Map it once
        // AgentLoop enforces the provider state.
    }

    public static IResult List(ILlmProviderRepository repository) =>
        Guard(() => Results.Ok(repository.List().Select(ToResponse).ToList()));

    public static IResult Update(ILlmProviderRepository repository, string provider, LlmProviderRequest? request) =>
        Guard(() =>
        {
            var name = LlmModelEndpoints.Providers.FirstOrDefault(
                p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return Results.NotFound();
            }

            if (request?.Paused is not { } paused)
            {
                return Results.BadRequest(new { error = "paused (true or false) is required." });
            }

            return repository.SetPaused(name, paused) is { } updated
                ? Results.Ok(ToResponse(updated))
                : Results.NotFound();
        });

    private static LlmProviderResponse ToResponse(LlmProviderItem item) =>
        new(item.Provider, item.Paused, item.UpdatedAt);

    private static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "LlmProviders", $"LLM provider request failed ({ex.GetType().Name}): {ex.Message}");
            return Results.Json(new { error = "Unable to process the LLM provider request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
