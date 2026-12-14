using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// The models an agent can choose per LLM provider, shown as the model dropdown in the dashboard.
/// Each provider has exactly one default row. An agent whose <c>llm_model</c> is NULL uses that row's model;
/// a default row with an empty model means the CLI picks its own default (no <c>--model</c> flag).
/// Every patch is idempotent so it can recover from a failed history write.
/// </summary>
public static class LlmModelsPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "LlmModels";
        patcher.Init(system);

        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `llm_models` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `llm_provider` ENUM('Claude', 'Copilot') NOT NULL,
                `name` VARCHAR(255) NOT NULL,
                `model` VARCHAR(255) NOT NULL DEFAULT '',
                `is_default` BOOLEAN NOT NULL DEFAULT FALSE,
                `sort_order` INT NOT NULL DEFAULT 0,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_llm_models_provider_model` (`llm_provider`, `model`),
                UNIQUE KEY `uq_llm_models_provider_name` (`llm_provider`, `name`)
            )
            """,
            // Insert only: rows edited later in the database are kept.
            """
            INSERT IGNORE INTO `llm_models` (`llm_provider`, `name`, `model`, `is_default`, `sort_order`) VALUES
                ('Claude', 'Default (Sonnet 5.5)', 'claude-sonnet-5-5', TRUE, 0),
                ('Claude', 'Opus 5.5', 'claude-opus-5-5', FALSE, 10),
                ('Claude', 'Haiku 5.5', 'claude-haiku-5-5', FALSE, 20),
                ('Claude', 'Fable 5.2', 'claude-fable-5-2', FALSE, 30),
                ('Copilot', 'Default', '', TRUE, 0),
                ('Copilot', 'GPT-5', 'gpt-5', FALSE, 10),
                ('Copilot', 'Claude Sonnet 4.5', 'claude-sonnet-4.5', FALSE, 20)
            """,
            // DFAI-474: existing rows get the default 'active'.
            """
            ALTER TABLE `llm_models`
                ADD COLUMN IF NOT EXISTS `status` ENUM('active', 'inactive', 'paused') NOT NULL DEFAULT 'active'
            """,
            // Seed again with an explicit status; insert only, so rows edited later are kept.
            """
            INSERT IGNORE INTO `llm_models` (`llm_provider`, `name`, `model`, `is_default`, `sort_order`, `status`) VALUES
                ('Claude', 'Default (Sonnet 5.5)', 'claude-sonnet-5-5', TRUE, 0, 'active'),
                ('Claude', 'Opus 5.5', 'claude-opus-5-5', FALSE, 10, 'active'),
                ('Claude', 'Haiku 5.5', 'claude-haiku-5-5', FALSE, 20, 'active'),
                ('Claude', 'Fable 5.2', 'claude-fable-5-2', FALSE, 30, 'active'),
                ('Copilot', 'Default', '', TRUE, 0, 'active'),
                ('Copilot', 'GPT-5', 'gpt-5', FALSE, 10, 'active'),
                ('Copilot', 'Claude Sonnet 4.5', 'claude-sonnet-4.5', FALSE, 20, 'active')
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
