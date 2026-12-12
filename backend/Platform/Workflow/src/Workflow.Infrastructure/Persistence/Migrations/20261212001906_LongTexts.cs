using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The texts with no length of their own — a document, the variables of a case, a payload — become NCLOB: as
    /// NVARCHAR2 they were cut at 2000 characters. Oracle does not change such a column in place, so each one is
    /// copied into a new column that then takes its name. Oracle also commits around every DDL statement, so nothing
    /// of a run that is cut is rolled back; and the job that runs this starts while the pods of the version before
    /// are still serving. Two rules follow, and <see cref="ToLongText"/> keeps both.
    /// <list type="bullet">
    /// <item>Every step reads what is there before it acts. A run that was cut — the deadline of the job, a lost
    /// pod — is run again from the top and goes on where the other stopped.</item>
    /// <item>The old column loses its name before its values are copied. A pod that still writes it is refused
    /// while the copy runs, loudly, and its caller tries again; nothing it wrote can be copied over or dropped
    /// unseen. Stop the pods first (replicas 0) to spare their callers the refusals.</item>
    /// </list>
    /// </summary>
    public partial class LongTexts : Migration
    {
        /// <summary>The columns, in the order they are converted.</summary>
        public static readonly (string Table, string Column, bool Required)[] Columns =
        [
            ("TASKS", "INPUTS", false),
            ("KEPT_MESSAGES", "PAYLOAD", true),
            ("JOBS", "RESULT", false),
            ("JOBS", "INPUT", true),
            ("HISTORY", "INPUTS", false),
            ("HISTORY", "DETAILS", false),
            ("DEFINITIONS", "DOCUMENT", true),
            ("CASES", "STEP_ACTORS", true),
            ("CASES", "PARTICIPANTS", true),
            ("CASES", "DATA", true),
            ("CASES", "ARRIVALS", true),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, column, required) in Columns)
            {
                ToLongText(migrationBuilder, table, column, required);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, column, required) in Columns)
            {
                ToShortText(migrationBuilder, table, column, required);
            }
        }

        /// <summary>
        /// One column, in one block that can be run any number of times. `X` is the column, `X_L` the long one that
        /// takes its place, `X_S` the name the short one carries while it is copied.
        /// <code>
        /// X short               → add X_L (unless it is there), rename X to X_S
        /// no X, X_L (and X_S)   → copy X_S into X_L, rename X_L to X
        /// X long, no X_L        → NOT NULL when required, drop X_S
        /// </code>
        /// A database the first form of this conversion left half done (X dropped, X_L not yet renamed) is the
        /// second line without X_S: the rename finishes it.
        /// </summary>
        private static void ToLongText(MigrationBuilder migrationBuilder, string table, string column, bool required)
        {
            var name = $"\"WORKFLOW\".\"{table}\"";
            var notNull = required
                ? $"""

                        IF v_null = 'Y' THEN
                          EXECUTE IMMEDIATE 'ALTER TABLE {name} MODIFY ("{column}" NOT NULL)';
                        END IF;
                    """
                : string.Empty;
            migrationBuilder.Sql($"""
                DECLARE
                  v_live  NUMBER;
                  v_long  NUMBER;
                  v_short NUMBER;
                  v_type  VARCHAR2(128);
                  v_null  VARCHAR2(1);
                  PROCEDURE look IS
                  BEGIN
                    SELECT COUNT(*), MAX(DATA_TYPE), MAX(NULLABLE) INTO v_live, v_type, v_null FROM ALL_TAB_COLUMNS
                     WHERE OWNER = 'WORKFLOW' AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}';
                    SELECT COUNT(*) INTO v_long FROM ALL_TAB_COLUMNS
                     WHERE OWNER = 'WORKFLOW' AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}_L';
                    SELECT COUNT(*) INTO v_short FROM ALL_TAB_COLUMNS
                     WHERE OWNER = 'WORKFLOW' AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}_S';
                  END;
                BEGIN
                  look;
                  IF v_live = 1 AND v_type <> 'NCLOB' THEN
                    IF v_long = 0 THEN
                      EXECUTE IMMEDIATE 'ALTER TABLE {name} ADD ("{column}_L" NCLOB)';
                    END IF;
                    EXECUTE IMMEDIATE 'ALTER TABLE {name} RENAME COLUMN "{column}" TO "{column}_S"';
                    look;
                  END IF;
                  IF v_live = 0 AND v_long = 1 THEN
                    IF v_short = 1 THEN
                      EXECUTE IMMEDIATE 'UPDATE {name} SET "{column}_L" = "{column}_S" WHERE "{column}_S" IS NOT NULL';
                      COMMIT;
                    END IF;
                    EXECUTE IMMEDIATE 'ALTER TABLE {name} RENAME COLUMN "{column}_L" TO "{column}"';
                    look;
                  END IF;
                  IF v_live = 1 AND v_type = 'NCLOB' AND v_long = 0 THEN{notNull}
                    IF v_short = 1 THEN
                      EXECUTE IMMEDIATE 'ALTER TABLE {name} DROP COLUMN "{column}_S"';
                    END IF;
                  END IF;
                END;
                """.ReplaceLineEndings("\n"));
        }

        /// <summary>The way back; what is longer than 2000 characters is cut.</summary>
        private static void ToShortText(MigrationBuilder migrationBuilder, string table, string column, bool required)
        {
            var name = $"\"WORKFLOW\".\"{table}\"";
            migrationBuilder.Sql($"ALTER TABLE {name} ADD (\"{column}_S\" NVARCHAR2(2000))");
            migrationBuilder.Sql($"UPDATE {name} SET \"{column}_S\" = TO_NCHAR(DBMS_LOB.SUBSTR(\"{column}\", 2000, 1))");
            migrationBuilder.Sql($"ALTER TABLE {name} DROP COLUMN \"{column}\"");
            migrationBuilder.Sql($"ALTER TABLE {name} RENAME COLUMN \"{column}_S\" TO \"{column}\"");
            if (required)
            {
                migrationBuilder.Sql($"ALTER TABLE {name} MODIFY (\"{column}\" NOT NULL)");
            }
        }
    }
}
