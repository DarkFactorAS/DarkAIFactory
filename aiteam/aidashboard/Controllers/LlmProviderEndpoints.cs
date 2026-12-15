using System.Text.Json.Serialization;
using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record LlmProviderRequest(bool? Paused, bool? Disabled);

public sealed record LlmProviderResponse(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("disabled")] bool Disabled,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt);

public static class LlmProviderEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/llm-providers", List).RequireAuthorization();
        app.MapGet("/api/llm-providers/disabled", ListDisabled);
        app.MapPut("/api/llm-providers/{provider}", Update).RequireAuthorization();
    }

    public static IResult List(ILlmProviderRepository repository) =>
        Guard(() => Results.Ok(repository.List().Select(ToResponse).ToList()));

    public static IResult ListDisabled(ILlmProviderRepository repository) =>
        Guard(() => Results.Ok(repository.List().Where(i => i.Disabled).Select(i => i.Provider).ToList()));

    public static IResult Update(ILlmProviderRepository repository, string provider, LlmProviderRequest? request) =>
        Guard(() =>
        {
            var name = LlmModelEndpoints.Providers.FirstOrDefault(
                p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return Results.NotFound();
            }

            if (request?.Paused is null && request?.Disabled is null)
            {
                return Results.BadRequest(new { error = "paused and/or disabled (true or false) is required." });
            }

            LlmProviderItem? updated = null;
            if (request.Paused is { } paused)
            {
                updated = repository.SetPaused(name, paused);
                if (updated is null) return Results.NotFound();
            }

            if (request.Disabled is { } disabled)
            {
                updated = repository.SetDisabled(name, disabled);
            }

            return updated is null ? Results.NotFound() : Results.Ok(ToResponse(updated));
        });

    private static LlmProviderResponse ToResponse(LlmProviderItem item) =>
        new(item.Provider, item.Paused, item.Disabled, item.UpdatedAt);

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
