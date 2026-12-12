using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Administration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            WidenTextOnline(migrationBuilder, "TASKS", "INPUTS");
            WidenTextOnline(migrationBuilder, "KEPT_MESSAGES", "PAYLOAD");
            WidenTextOnline(migrationBuilder, "JOBS", "RESULT", "INPUT");
            WidenTextOnline(migrationBuilder, "HISTORY", "INPUTS", "DETAILS");
            WidenTextOnline(migrationBuilder, "DEFINITIONS", "DOCUMENT");
            WidenTextOnline(migrationBuilder, "CASES", "STEP_ACTORS", "PARTICIPANTS", "DATA", "ARRIVALS");

            migrationBuilder.AddColumn<bool>(
                name: "BUSINESS_TIME",
                schema: "WORKFLOW",
                table: "TIMERS",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "CALENDARS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    TIME_ZONE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    WORK_WEEK = table.Column<string>(type: "NCLOB", nullable: false),
                    WORK_DAYS = table.Column<string>(type: "NCLOB", nullable: false),
                    UPDATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CALENDARS", x => new { x.OWNER, x.CODE });
                });

            migrationBuilder.CreateTable(
                name: "SETTINGS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SETTING_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SETTING_VALUE = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    UPDATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SETTINGS", x => new { x.OWNER, x.SETTING_KEY, x.SCOPE });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Rollback the application against the expanded WORKFLOW schema. Shrinking live text columns would lose committed data.");

        // Oracle synchronizes committed DML while building the interim table. FINISH swaps the
        // definitions under a short DDL lock, preserving the column names seen by running pods.
        private static void WidenTextOnline(MigrationBuilder migrationBuilder, string table, params string[] columns)
        {
            var selected = string.Join(", ", Array.ConvertAll(columns, column => $"'{column}'"));
            migrationBuilder.Sql($$"""
                DECLARE
                    owner_name CONSTANT VARCHAR2(30) := 'WORKFLOW';
                    source_name CONSTANT VARCHAR2(30) := '{{table}}';
                    interim_name VARCHAR2(30) := 'WF_R_' || SUBSTR(RAWTOHEX(SYS_GUID()), 1, 24);
                    projection VARCHAR2(32767);
                    col_name VARCHAR2(261);
                    expression VARCHAR2(512);
                    changes PLS_INTEGER;
                    errors PLS_INTEGER;
                    copy_deadline TIMESTAMP WITH TIME ZONE;
                    started BOOLEAN := FALSE;
                    created_table BOOLEAN := FALSE;
                BEGIN
                    SELECT COUNT(*) INTO changes FROM USER_TAB_COLUMNS
                        WHERE TABLE_NAME = source_name AND COLUMN_NAME IN ({{selected}}) AND DATA_TYPE <> 'NCLOB';
                    IF changes > 0 THEN
                        DBMS_REDEFINITION.CAN_REDEF_TABLE(owner_name, source_name, DBMS_REDEFINITION.CONS_USE_PK);
                        FOR col IN (SELECT COLUMN_NAME, DATA_TYPE FROM USER_TAB_COLUMNS
                                    WHERE TABLE_NAME = source_name ORDER BY COLUMN_ID) LOOP
                            col_name := DBMS_ASSERT.ENQUOTE_NAME(col.COLUMN_NAME, FALSE);
                            expression := col_name;
                            IF col.COLUMN_NAME IN ({{selected}}) AND col.DATA_TYPE <> 'NCLOB' THEN
                                expression := 'TO_NCLOB(' || col_name || ')';
                            END IF;
                            IF projection IS NOT NULL THEN projection := projection || ', '; END IF;
                            projection := projection || expression || ' ' || col_name;
                        END LOOP;
                        EXECUTE IMMEDIATE 'CREATE TABLE ' || interim_name || ' AS SELECT ' || projection
                            || ' FROM ' || source_name || ' WHERE 1=0';
                        created_table := TRUE;
                        -- CTAS carries column nullability for unmodified columns. COPY_TABLE_DEPENDENTS
                        -- reproduces the source constraints, including NOT NULL with their original names.
                        FOR col IN (SELECT COLUMN_NAME FROM USER_TAB_COLUMNS
                                    WHERE TABLE_NAME = interim_name AND NULLABLE = 'N') LOOP
                            EXECUTE IMMEDIATE 'ALTER TABLE ' || interim_name || ' MODIFY ('
                                || DBMS_ASSERT.ENQUOTE_NAME(col.COLUMN_NAME, FALSE) || ' NULL)';
                        END LOOP;
                        FOR col IN (SELECT COLUMN_NAME, DATA_DEFAULT FROM USER_TAB_COLUMNS
                                    WHERE TABLE_NAME = source_name AND DEFAULT_LENGTH > 0) LOOP
                            EXECUTE IMMEDIATE 'ALTER TABLE ' || interim_name || ' MODIFY ('
                                || DBMS_ASSERT.ENQUOTE_NAME(col.COLUMN_NAME, FALSE) || ' DEFAULT ' || col.DATA_DEFAULT || ')';
                        END LOOP;
                        DBMS_REDEFINITION.START_REDEF_TABLE(owner_name, source_name, interim_name, projection,
                            DBMS_REDEFINITION.CONS_USE_PK);
                        started := TRUE;
                        -- A writer on a referencing table can overlap creation of its interim constraint.
                        -- Oracle skips dependents already registered by an earlier copy attempt.
                        copy_deadline := SYSTIMESTAMP + INTERVAL '30' SECOND;
                        LOOP
                            BEGIN
                                DBMS_REDEFINITION.COPY_TABLE_DEPENDENTS(owner_name, source_name, interim_name,
                                    DBMS_REDEFINITION.CONS_ORIG_PARAMS, TRUE, TRUE, TRUE, FALSE, errors);
                                EXIT;
                            EXCEPTION WHEN OTHERS THEN
                                IF SQLCODE <> -54 OR SYSTIMESTAMP >= copy_deadline THEN RAISE; END IF;
                                DBMS_SESSION.SLEEP(0.25);
                            END;
                        END LOOP;
                        IF errors <> 0 THEN RAISE_APPLICATION_ERROR(-20001, 'Dependent object copy failed for {{table}}'); END IF;
                        DBMS_REDEFINITION.SYNC_INTERIM_TABLE(owner_name, source_name, interim_name);
                        DBMS_REDEFINITION.FINISH_REDEF_TABLE(owner_name, source_name, interim_name, dml_lock_timeout => 30);
                        started := FALSE;
                        -- FINISH leaves disabled copies of referencing foreign keys on the old segment.
                        SELECT COUNT(*) INTO errors FROM USER_CONSTRAINTS fk JOIN USER_CONSTRAINTS pk
                            ON pk.CONSTRAINT_NAME = fk.R_CONSTRAINT_NAME AND fk.R_OWNER = owner_name
                            WHERE pk.TABLE_NAME = interim_name AND fk.STATUS = 'ENABLED';
                        IF errors > 0 THEN RAISE_APPLICATION_ERROR(-20003, 'Active reference to old segment'); END IF;
                        -- CASCADE CONSTRAINTS locks every referencing table, and the session's DDL lock wait is 0:
                        -- an open transaction on one of them answers ORA-00054. Retry like the copy above.
                        copy_deadline := SYSTIMESTAMP + INTERVAL '60' SECOND;
                        LOOP
                            BEGIN
                                EXECUTE IMMEDIATE 'DROP TABLE ' || interim_name || ' CASCADE CONSTRAINTS PURGE';
                                EXIT;
                            EXCEPTION WHEN OTHERS THEN
                                IF SQLCODE <> -54 OR SYSTIMESTAMP >= copy_deadline THEN RAISE; END IF;
                                DBMS_SESSION.SLEEP(0.25);
                            END;
                        END LOOP;
                        created_table := FALSE;
                    END IF;
                EXCEPTION WHEN OTHERS THEN
                    IF started THEN DBMS_REDEFINITION.ABORT_REDEF_TABLE(owner_name, source_name, interim_name); END IF;
                    IF created_table THEN EXECUTE IMMEDIATE 'DROP TABLE ' || interim_name || ' PURGE'; END IF;
                    RAISE;
                END;
                """, suppressTransaction: true);
        }

    }
}
