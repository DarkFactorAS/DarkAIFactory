using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-486: <c>jira_project_key</c> becomes the generic <c>project_key</c>. <c>manager_projects</c>, the only table
/// with the old column, is renamed (only where <c>project_key</c> does not exist yet),
/// <c>manager_projects</c> keeps a backfilled, NOT NULL <c>jira_project_key</c> (legacy consumers still use it),<c>manager_projects.project_key</c>
/// is unique, orphan child rows are deleted (counts are written to <c>project_key_migration_log</c>) and every child
/// table with a <c>project_key</c> column gets a cascading foreign key to <c>manager_projects(project_key)</c>.
/// The database is shared with other schemas, so every patch names its tables directly instead of scanning
/// information_schema for them, and uses local variables only: MySql.Data rejects session (<c>@</c>) variables unless
/// the connection string allows user variables. Patch 9 (DFAI-684) adds ON UPDATE CASCADE to those foreign keys for project renames. Every patch is idempotent, so a fresh database (already created with the new schema) and a re-run change nothing.
/// </summary>
public static class ProjectKeyPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ProjectKey";
        patcher.Init(system);

        string[] patches =
        [
            // 1. Rename manager_projects.jira_project_key -> project_key. Only manager_projects had the old column, so
            // the rename targets that table directly instead of scanning every table of the (shared) database. A
            // fresh database already has project_key, so this changes nothing there.
            """
            BEGIN NOT ATOMIC
                IF EXISTS (
                    SELECT 1 FROM information_schema.`COLUMNS`
                    WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'manager_projects'
                        AND `COLUMN_NAME` = 'jira_project_key')
                    AND NOT EXISTS (
                    SELECT 1 FROM information_schema.`COLUMNS`
                    WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'manager_projects'
                        AND `COLUMN_NAME` = 'project_key') THEN
                    ALTER TABLE `manager_projects` RENAME COLUMN `jira_project_key` TO `project_key`;
                END IF;
            END
            """,
            // 2. manager_projects.project_key is NOT NULL (the renamed column already is; this only guards odd schemas).
            """
            BEGIN NOT ATOMIC
                IF EXISTS (
                    SELECT 1 FROM information_schema.`COLUMNS`
                    WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'manager_projects'
                        AND `COLUMN_NAME` = 'project_key' AND `IS_NULLABLE` = 'YES') THEN
                    ALTER TABLE `manager_projects` MODIFY COLUMN `project_key` VARCHAR(255) NOT NULL;
                END IF;
            END
            """,
            // 3. jira_project_key on manager_projects (the Jira specific key of the project); added nullable, backfilled
            // and made NOT NULL in the next patch until all consumers are migrated to project_key.
            """
            ALTER TABLE `manager_projects`
                ADD COLUMN IF NOT EXISTS `jira_project_key` VARCHAR(255) NULL
            """,
            // Backfill; only rows that are still empty are touched. The column is then made NOT NULL because the
            // existing dashboard/aiagent repositories still read it with GetString and write only this column.
            """
            BEGIN NOT ATOMIC
                UPDATE `manager_projects` SET `jira_project_key` = `project_key` WHERE `jira_project_key` IS NULL;
                ALTER TABLE `manager_projects` MODIFY COLUMN `jira_project_key` VARCHAR(255) NOT NULL;
            END
            """,
            // 4. UNIQUE on manager_projects.project_key unless a single-column unique index already covers it
            // (the legacy uq_manager_projects_jira_project_key index follows the renamed column).
            """
            BEGIN NOT ATOMIC
                IF NOT EXISTS (
                    SELECT 1 FROM (
                        SELECT `INDEX_NAME` FROM information_schema.`STATISTICS`
                        WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'manager_projects' AND `NON_UNIQUE` = 0
                        GROUP BY `INDEX_NAME`
                        HAVING COUNT(*) = 1 AND MAX(`COLUMN_NAME`) = 'project_key') AS `unique_indexes`) THEN
                    ALTER TABLE `manager_projects` ADD CONSTRAINT `uq_manager_projects_project_key` UNIQUE (`project_key`);
                END IF;
            END
            """,
            // 5. Log table for the orphan cleanup.
            """
            CREATE TABLE IF NOT EXISTS `project_key_migration_log` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `table_name` VARCHAR(64) NOT NULL,
                `orphans_deleted` BIGINT NOT NULL,
                `created` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`id`)
            )
            """,
            // Delete orphans (project_key without a manager_projects row) from the child tables that do not have the
            // cascading foreign key yet, and log the count per table. The child tables are named directly instead of
            // being found by scanning the (shared) database.
            DeleteOrphansSql(),
            // 6. FOREIGN KEY (project_key) REFERENCES manager_projects(project_key) ON DELETE CASCADE on every child
            // table, named directly. An existing non-cascading foreign key (legacy agent_projects) is replaced.
            AddCascadingForeignKeysSql(),
            // 9. (DFAI-684) ON UPDATE CASCADE, so renaming manager_projects.project_key does not fail with error 1451.
            AddUpdateCascadeSql()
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

    /// <summary>Child tables with a <c>project_key</c> column that reference <c>manager_projects</c>.</summary>
    internal static readonly IReadOnlyList<string> ChildTables = ["agent_projects", "agent_tasks"];

    /// <summary>True when <paramref name="table"/> already has the cascading foreign key to manager_projects(project_key).</summary>
    private static string HasCascadingForeignKey(string table) =>
        $"""
        EXISTS (
                    SELECT 1 FROM information_schema.`KEY_COLUMN_USAGE` k
                    JOIN information_schema.`REFERENTIAL_CONSTRAINTS` r
                        ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA` AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME`
                    WHERE k.`TABLE_SCHEMA` = DATABASE() AND k.`TABLE_NAME` = '{table}'
                        AND k.`COLUMN_NAME` = 'project_key' AND k.`REFERENCED_TABLE_NAME` = 'manager_projects'
                        AND k.`REFERENCED_COLUMN_NAME` = 'project_key' AND r.`DELETE_RULE` = 'CASCADE')
        """;

    /// <summary>Legacy foreign keys from a child table to manager_projects that are replaced by the cascading one.</summary>
    private static readonly IReadOnlyDictionary<string, string> LegacyForeignKeys = new Dictionary<string, string>
    {
        ["agent_projects"] = "fk_agent_projects_manager_project"
    };

    private static string AddCascadingForeignKeysSql()
    {
        var blocks = ChildTables.Select(table =>
        {
            var drop = LegacyForeignKeys.TryGetValue(table, out var legacy)
                ? $"\n        ALTER TABLE `{table}` DROP FOREIGN KEY IF EXISTS `{legacy}`;"
                : string.Empty;
            return $"""
                    IF NOT {HasCascadingForeignKey(table)} THEN{drop}
                        ALTER TABLE `{table}` ADD CONSTRAINT `fk_{table}_project_key` FOREIGN KEY (`project_key`)
                            REFERENCES `manager_projects` (`project_key`) ON DELETE CASCADE;
                    END IF;
                """;
        });
        return "BEGIN NOT ATOMIC\n" + string.Join("\n", blocks) + "\nEND";
    }

    /// <summary>True when <paramref name="table"/> has a foreign key to manager_projects(project_key) that cascades both delete and update.</summary>
    private static string HasDeleteUpdateCascadeForeignKey(string table) =>
        HasCascadingForeignKey(table).Replace("r.`DELETE_RULE` = 'CASCADE')", "r.`DELETE_RULE` = 'CASCADE' AND r.`UPDATE_RULE` = 'CASCADE')");

    private static string AddUpdateCascadeSql()
    {
        var blocks = ChildTables.Select(table =>
        {
            var drop = LegacyForeignKeys.TryGetValue(table, out var legacy)
                ? $"    ALTER TABLE `{table}` DROP FOREIGN KEY IF EXISTS `{legacy}`;\n"
                : string.Empty;
            return $"""
            {drop}    IF NOT {HasDeleteUpdateCascadeForeignKey(table)} THEN
                    ALTER TABLE `{table}` DROP FOREIGN KEY IF EXISTS `fk_{table}_project_key`;
                    DELETE FROM `{table}` WHERE `project_key` IS NOT NULL
                        AND NOT EXISTS (SELECT 1 FROM `manager_projects` m WHERE m.`project_key` = `{table}`.`project_key`);
                    SET deleted = ROW_COUNT();
                    IF deleted > 0 THEN
                        INSERT INTO `project_key_migration_log` (`table_name`, `orphans_deleted`) VALUES ('{table}', deleted);
                    END IF;
                    ALTER TABLE `{table}` ADD CONSTRAINT `fk_{table}_project_key` FOREIGN KEY (`project_key`)
                        REFERENCES `manager_projects` (`project_key`) ON DELETE CASCADE ON UPDATE CASCADE;
                END IF;
            """;
        });
        return "BEGIN NOT ATOMIC\n    DECLARE deleted BIGINT DEFAULT 0;\n" + string.Join("\n", blocks) + "\nEND";
    }

    private static string DeleteOrphansSql()
    {
        var blocks = ChildTables.Select(table => $"""
                IF NOT {HasCascadingForeignKey(table)} THEN
                    DELETE FROM `{table}` WHERE `project_key` IS NOT NULL
                        AND NOT EXISTS (SELECT 1 FROM `manager_projects` m WHERE m.`project_key` = `{table}`.`project_key`);
                    SET deleted = ROW_COUNT();
                    INSERT INTO `project_key_migration_log` (`table_name`, `orphans_deleted`) VALUES ('{table}', deleted);
                END IF;
            """);
        return "BEGIN NOT ATOMIC\n    DECLARE deleted BIGINT DEFAULT 0;\n"
            + string.Join("\n", blocks) + "\nEND";
    }
}
