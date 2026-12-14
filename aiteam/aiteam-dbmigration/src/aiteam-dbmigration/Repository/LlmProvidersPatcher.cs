using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Per-provider pause storage (<c>llm_providers</c>). Existing model statuses are preserved while
/// runtime pause enforcement continues to use <c>llm_models.status</c>. Every patch is idempotent.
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
