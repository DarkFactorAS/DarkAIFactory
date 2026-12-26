using System.Data.Common;
using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record LlmModelRequest(
    string? Provider, string? Name, string? Model, int? SortOrder = null, string? Status = null);

public static class LlmModelEndpoints
{
    public const int MaxLength = 255;
    private const int MySqlDuplicateKeyError = 1062;
    public static readonly string[] Providers = ["Claude", "Copilot"];
    public static readonly string[] Statuses = ["active", "inactive"];

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/llm-models", List).RequireAuthorization();
        app.MapPost("/api/llm-models", Create).RequireAuthorization();
        app.MapPut("/api/llm-models/{id:long}", Update).RequireAuthorization();
        app.MapDelete("/api/llm-models/{id:long}", Delete).RequireAuthorization();
        app.MapPost("/api/llm-models/{id:long}/default", SetDefault).RequireAuthorization();
    }

    public static IResult List(ILlmModelRepository repository) => Guard(() => Results.Ok(repository.List()));

    public static IResult Create(ILlmModelRepository repository, LlmModelRequest? request) =>
        Guard(() =>
        {
            var (write, error) = Validate(request, null);
            if (write is null)
            {
                return Results.BadRequest(new { error });
            }

            var created = repository.Create(write);
            return Results.Created($"/api/llm-models/{created.Id}", created);
        });

    public static IResult Update(ILlmModelRepository repository, long id, LlmModelRequest? request) =>
        Guard(() =>
        {
            var existing = repository.Find(id);
            if (existing is null)
            {
                return Results.NotFound();
            }

            var (write, error) = Validate(request, existing);
            if (write is null)
            {
                return Results.BadRequest(new { error });
            }

            var agents = repository.AgentsUsing(existing.Provider, existing.Model);
            var identityChanged = write.Provider != existing.Provider || write.Model != existing.Model;
            if (identityChanged && agents.Count > 0)
            {
                return Results.Conflict(new
                {
                    error = $"The model is used by {agents.Count} agent(s); change the agents first.",
                    agents
                });
            }

            if (existing.IsDefault && write.Status != "active")
            {
                return Results.Conflict(new
                {
                    error = "The default model cannot be deactivated. Make another model the default first."
                });
            }

            if (existing.IsDefault && (write.Provider != existing.Provider || write.Model != existing.Model))
            {
                return Results.Conflict(new { error = "The default model cannot change provider or model." });
            }

            // Pausing or deactivating a model in use is allowed; the returned model lists the affected agents.
            return repository.Update(id, write) is { } updated ? Results.Ok(updated) : Results.NotFound();
        });

    public static IResult Delete(ILlmModelRepository repository, long id) =>
        Guard(() =>
        {
            var existing = repository.Find(id);
            if (existing is null)
            {
                return Results.NotFound();
            }

            if (existing.IsDefault)
            {
                return Results.Conflict(new
                {
                    error = "The default model cannot be deleted. Make another model the default first."
                });
            }

            var agents = repository.AgentsUsing(existing.Provider, existing.Model);
            if (agents.Count > 0)
            {
                return Results.Conflict(new
                {
                    error = $"The model is used by {agents.Count} agent(s) and cannot be deleted.",
                    agents
                });
            }

            return repository.Delete(id) ? Results.NoContent() : Results.NotFound();
        });

    public static IResult SetDefault(ILlmModelRepository repository, long id) =>
        Guard(() =>
        {
            var existing = repository.Find(id);
            if (existing is null)
            {
                return Results.NotFound();
            }

            if (existing.Status != "active")
            {
                return Results.Conflict(new { error = "The default model must be active." });
            }

            if (!repository.SetDefault(id))
            {
                return Results.Conflict(new { error = "The default model must be active." });
            }

            return repository.Find(id) is { } updated ? Results.Ok(updated) : Results.NotFound();
        });

    public static (LlmModelWrite? Write, string? Error) Validate(LlmModelRequest? request, LlmModelItem? existing)
    {
        if (request is null)
        {
            return (null, "A request body is required.");
        }

        var provider = Providers.FirstOrDefault(
            p => string.Equals(p, request.Provider?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (provider is null)
        {
            return (null, "provider must be Claude or Copilot.");
        }

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength)
        {
            return (null, $"name is required and must be at most {MaxLength} characters.");
        }

        var model = request.Model?.Trim();
        model ??= string.Empty;
        var allowEmptyModel = string.Equals(provider, "Copilot", StringComparison.OrdinalIgnoreCase);
        if ((model.Length == 0 && !allowEmptyModel) || model.Length > MaxLength)
        {
            return (null, allowEmptyModel
                ? $"model must be at most {MaxLength} characters."
                : $"model is required and must be at most {MaxLength} characters.");
        }

        // Legacy rows may still hold the retired 'paused' status; normalize them to 'active' on save.
        var status = existing?.Status ?? "active";
        if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            status = "active";
        }

        if (request.Status is not null)
        {
            var requested = request.Status.Trim();
            var legacyPaused = existing is not null &&
                string.Equals(requested, "paused", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Status, "paused", StringComparison.OrdinalIgnoreCase);
            var match = legacyPaused
                ? "active"
                : Statuses.FirstOrDefault(s => string.Equals(s, requested, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                return (null, "status must be active or inactive.");
            }

            status = match;
        }

        return (new LlmModelWrite(provider, name, model, request.SortOrder ?? existing?.SortOrder ?? 0, status), null);
    }

    private static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (IsDuplicateKey(ex))
        {
            return Results.Conflict(new { error = "A model with that provider and name or model already exists." });
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "LlmModels", $"LLM model request failed ({ex.GetType().Name}): {ex.Message}");
            return Results.Json(new { error = "Unable to process the LLM model request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static bool IsDuplicateKey(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is DbException db &&
                (current.GetType().GetProperty("Number")?.GetValue(current) is int number
                    ? number == MySqlDuplicateKeyError
                    : db.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }
}
