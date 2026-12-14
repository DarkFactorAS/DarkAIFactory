using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-486: <c>jira_project_key</c> becomes the generic <c>project_key</c>. Every table that has the old column is
/// renamed (found through information_schema, only where <c>project_key</c> does not exist yet),
/// <c>manager_projects</c> keeps a backfilled, NOT NULL <c>jira_project_key</c> (legacy consumers still use it),<c>manager_projects.project_key</c>
/// is unique, orphan child rows are deleted (counts are written to <c>project_key_migration_log</c>) and every child
/// table with a <c>project_key</c> column gets a cascading foreign key to <c>manager_projects(project_key)</c>.
/// Every patch is idempotent, so a fresh database (already created with the new schema) and a re-run change nothing.
/// </summary>
public static class ProjectKeyPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ProjectKey";
        patcher.Init(system);

        string[] patches =
        [
            // 1. Rename jira_project_key -> project_key in every table that still has the old column.
            """
            BEGIN NOT ATOMIC
                DECLARE done INT DEFAULT 0;
                DECLARE tbl VARCHAR(64);
                DECLARE cur CURSOR FOR
                    SELECT c.`TABLE_NAME` FROM information_schema.`COLUMNS` c
                    JOIN information_schema.`TABLES` t
                        ON t.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND t.`TABLE_NAME` = c.`TABLE_NAME`
                    WHERE c.`TABLE_SCHEMA` = DATABASE() AND c.`COLUMN_NAME` = 'jira_project_key'
                        AND t.`TABLE_TYPE` = 'BASE TABLE'
                        AND NOT EXISTS (
                            SELECT 1 FROM information_schema.`COLUMNS` p
                            WHERE p.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND p.`TABLE_NAME` = c.`TABLE_NAME`
                                AND p.`COLUMN_NAME` = 'project_key');
                DECLARE CONTINUE HANDLER FOR NOT FOUND SET done = 1;
                OPEN cur;
                rename_loop: LOOP
                    FETCH cur INTO tbl;
                    IF done = 1 THEN LEAVE rename_loop; END IF;
                    SET @project_key_sql = CONCAT('ALTER TABLE `', tbl,
                        '` RENAME COLUMN `jira_project_key` TO `project_key`');
                    PREPARE project_key_stmt FROM @project_key_sql;
                    EXECUTE project_key_stmt;
                    DEALLOCATE PREPARE project_key_stmt;
                END LOOP;
                CLOSE cur;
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
            // cascading foreign key yet, and log the count per table.
            """
            BEGIN NOT ATOMIC
                DECLARE done INT DEFAULT 0;
                DECLARE tbl VARCHAR(64);
                DECLARE cur CURSOR FOR
                    SELECT c.`TABLE_NAME` FROM information_schema.`COLUMNS` c
                    JOIN information_schema.`TABLES` t
                        ON t.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND t.`TABLE_NAME` = c.`TABLE_NAME`
                    WHERE c.`TABLE_SCHEMA` = DATABASE() AND c.`COLUMN_NAME` = 'project_key'
                        AND t.`TABLE_TYPE` = 'BASE TABLE'
                        AND c.`TABLE_NAME` NOT IN ('manager_projects', 'project_key_migration_log', 'task_key_counters')
                        AND NOT EXISTS (
                            SELECT 1 FROM information_schema.`KEY_COLUMN_USAGE` k
                            JOIN information_schema.`REFERENTIAL_CONSTRAINTS` r
                                ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA`
                                    AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME`
                            WHERE k.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND k.`TABLE_NAME` = c.`TABLE_NAME`
                                AND k.`COLUMN_NAME` = 'project_key' AND k.`REFERENCED_TABLE_NAME` = 'manager_projects'
                                AND k.`REFERENCED_COLUMN_NAME` = 'project_key' AND r.`DELETE_RULE` = 'CASCADE');
                DECLARE CONTINUE HANDLER FOR NOT FOUND SET done = 1;
                OPEN cur;
                orphan_loop: LOOP
                    FETCH cur INTO tbl;
                    IF done = 1 THEN LEAVE orphan_loop; END IF;
                    SET @project_key_sql = CONCAT('DELETE FROM `', tbl, '` WHERE `project_key` IS NOT NULL ',
                        'AND NOT EXISTS (SELECT 1 FROM `manager_projects` m WHERE m.`project_key` = `',
                        tbl, '`.`project_key`)');
                    PREPARE project_key_stmt FROM @project_key_sql;
                    EXECUTE project_key_stmt;
                    SET @project_key_deleted = ROW_COUNT();
                    DEALLOCATE PREPARE project_key_stmt;
                    INSERT INTO `project_key_migration_log` (`table_name`, `orphans_deleted`)
                        VALUES (tbl, @project_key_deleted);
                END LOOP;
                CLOSE cur;
            END
            """,
            // 6. FOREIGN KEY (project_key) REFERENCES manager_projects(project_key) ON DELETE CASCADE on every child
            // table. An existing non-cascading foreign key on that column (legacy agent_projects) is replaced.
            """
            BEGIN NOT ATOMIC
                DECLARE done INT DEFAULT 0;
                DECLARE tbl VARCHAR(64);
                DECLARE old_fk VARCHAR(64);
                DECLARE cur CURSOR FOR
                    SELECT c.`TABLE_NAME` FROM information_schema.`COLUMNS` c
                    JOIN information_schema.`TABLES` t
                        ON t.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND t.`TABLE_NAME` = c.`TABLE_NAME`
                    WHERE c.`TABLE_SCHEMA` = DATABASE() AND c.`COLUMN_NAME` = 'project_key'
                        AND t.`TABLE_TYPE` = 'BASE TABLE'
                        AND c.`TABLE_NAME` NOT IN ('manager_projects', 'project_key_migration_log', 'task_key_counters')
                        AND NOT EXISTS (
                            SELECT 1 FROM information_schema.`KEY_COLUMN_USAGE` k
                            JOIN information_schema.`REFERENTIAL_CONSTRAINTS` r
                                ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA`
                                    AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME`
                            WHERE k.`TABLE_SCHEMA` = c.`TABLE_SCHEMA` AND k.`TABLE_NAME` = c.`TABLE_NAME`
                                AND k.`COLUMN_NAME` = 'project_key' AND k.`REFERENCED_TABLE_NAME` = 'manager_projects'
                                AND k.`REFERENCED_COLUMN_NAME` = 'project_key' AND r.`DELETE_RULE` = 'CASCADE');
                DECLARE CONTINUE HANDLER FOR NOT FOUND SET done = 1;
                OPEN cur;
                fk_loop: LOOP
                    FETCH cur INTO tbl;
                    IF done = 1 THEN LEAVE fk_loop; END IF;
                    SET old_fk = (
                        SELECT k.`CONSTRAINT_NAME` FROM information_schema.`KEY_COLUMN_USAGE` k
                        WHERE k.`TABLE_SCHEMA` = DATABASE() AND k.`TABLE_NAME` = tbl
                            AND k.`COLUMN_NAME` = 'project_key' AND k.`REFERENCED_TABLE_NAME` = 'manager_projects'
                        LIMIT 1);
                    IF old_fk IS NOT NULL THEN
                        SET @project_key_sql = CONCAT('ALTER TABLE `', tbl, '` DROP FOREIGN KEY `', old_fk, '`');
                        PREPARE project_key_stmt FROM @project_key_sql;
                        EXECUTE project_key_stmt;
                        DEALLOCATE PREPARE project_key_stmt;
                    END IF;
                    SET @project_key_sql = CONCAT('ALTER TABLE `', tbl, '` ADD CONSTRAINT `fk_', tbl,
                        '_project_key` FOREIGN KEY (`project_key`) REFERENCES `manager_projects` (`project_key`) ',
                        'ON DELETE CASCADE');
                    PREPARE project_key_stmt FROM @project_key_sql;
                    EXECUTE project_key_stmt;
                    DEALLOCATE PREPARE project_key_stmt;
                END LOOP;
                CLOSE cur;
            END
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
