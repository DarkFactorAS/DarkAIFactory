using DFCommonLib.DataAccess;

using AiAgent.Core;
namespace AiAgent.Repositories;

internal sealed class ManagerProjectRepository(IDbConnectionFactory connectionFactory)
{
    public IReadOnlyList<ManagerProject> GetProjects()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT id, project_key, jira_project_key, target_repository_url, auto_merge, website_url, review_enabled, subtask_review_enabled FROM manager_projects ORDER BY id");
        using var reader = command.ExecuteReader();
        var projects = new List<ManagerProject>();
        while (reader.Read())
        {
            projects.Add(new ManagerProject(
                reader.GetInt64(reader.GetOrdinal("id")),
                reader.GetString(reader.GetOrdinal("project_key")),
                reader.GetString(reader.GetOrdinal("target_repository_url")),
                reader.GetBoolean(reader.GetOrdinal("auto_merge")),
                reader.IsDBNull(reader.GetOrdinal("jira_project_key"))
                    ? null
                    : reader.GetString(reader.GetOrdinal("jira_project_key")),
                reader.IsDBNull(reader.GetOrdinal("website_url"))
                    || string.IsNullOrWhiteSpace(reader.GetString(reader.GetOrdinal("website_url")))
                    ? null
                    : reader.GetString(reader.GetOrdinal("website_url")).Trim(),
                reader.GetBoolean(reader.GetOrdinal("review_enabled")),
                reader.GetBoolean(reader.GetOrdinal("subtask_review_enabled"))));
        }

        return projects;
    }
}
