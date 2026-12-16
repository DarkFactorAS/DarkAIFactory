using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Task template storage (<c>task_templates</c>, Jira DFAI-600). Templates are global and shared by all projects,
/// so the table has no project column. The case-insensitive collation makes the name unique ignoring case;
/// MEDIUMTEXT holds the 20000-character description limit, the same as task descriptions.
/// Every patch is idempotent.
/// </summary>
public static class TaskTemplatesPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "TaskTemplates";
        patcher.Init(system);

        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `task_templates` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `name` VARCHAR(255) NOT NULL,
                `description` MEDIUMTEXT NOT NULL,
                `mode` ENUM('task', 'sparring') NOT NULL DEFAULT 'task',
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_task_templates_name` (`name`)
            ) DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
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
