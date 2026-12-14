using DFCommonLib.DataAccess;

using AiAgent.Core;
namespace AiAgent.Repositories;

internal sealed class ManagerProjectRepository(IDbConnectionFactory connectionFactory)
{
    public IReadOnlyList<ManagerProject> GetProjects()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT id, project_key, jira_project_key, target_repository_url, auto_merge FROM manager_projects ORDER BY id");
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
                    : reader.GetString(reader.GetOrdinal("jira_project_key"))));
        }

        return projects;
    }
}
