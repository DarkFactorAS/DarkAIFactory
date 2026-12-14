using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Per-provider pause switch (<c>llm_providers</c>). Pausing now lives on the provider; the legacy
/// <c>paused</c> value stays in the <c>llm_models.status</c> enum but is never written, so existing
/// paused models are converted to active. Every patch is idempotent.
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
            "UPDATE `llm_models` SET `status` = 'active' WHERE `status` = 'paused'"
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
