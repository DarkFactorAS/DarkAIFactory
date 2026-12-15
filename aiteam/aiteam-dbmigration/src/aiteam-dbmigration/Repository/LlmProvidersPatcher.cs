using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Per-provider pause and disable storage (<c>llm_providers</c>). A paused provider makes aiAgent skip new agent
/// cycles; model status is only <c>active</c> or <c>inactive</c>. The <c>disabled</c> flag is stored next to
/// <c>paused</c> and is read by aiAgent (<c>AgentRepository</c> exposes it per agent and the agent loop skips agents
/// whose provider is disabled) and by the dashboard (the LLM provider repository and endpoints read and set it, and
/// the usage endpoint leaves disabled providers out).
/// Every patch is idempotent.
/// </summary>
public static class LlmProvidersPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "LlmProviders";
        patcher.Init(system);

        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `llm_providers` (
                `provider` ENUM('Claude', 'Copilot') NOT NULL,
                `paused` BOOLEAN NOT NULL DEFAULT FALSE,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`provider`)
            )
            """,
            // Insert only: existing rows (and their paused state) are kept.
            """
            INSERT IGNORE INTO `llm_providers` (`provider`, `paused`) VALUES
                ('Claude', FALSE),
                ('Copilot', FALSE)
            """,
            // Disabled is a separate flag next to paused (does not replace it). Read by aiAgent; read and set by the dashboard.
            """
            ALTER TABLE `llm_providers` ADD COLUMN IF NOT EXISTS `disabled` BOOLEAN NOT NULL DEFAULT FALSE
            """
        ];

        for (var i = 0; i < patches.Length; i++)
        {
            patcher.Patch(system, i + 1, patches[i]);
            if (!patcher.Successful())
            {
                return false;
            }
        }

        return true;
    }
}
