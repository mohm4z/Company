using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Workflow.Infrastructure.Persistence.Migrations;

/// <summary>Fence holder changes at the write boundary, including older pods during a rolling upgrade.</summary>
[DbContext(typeof(WorkflowDbContext))]
[Migration("20261212030000_QueueAdmission")]
public sealed class QueueAdmission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE WORKFLOW.QUEUE_LEDGER (
                DEF_KEY NVARCHAR2(200) NOT NULL, DEF_SCOPE NVARCHAR2(100) NOT NULL,
                QUEUE_CODE NVARCHAR2(100) NOT NULL, PERSON RAW(16) NOT NULL,
                LAST_ALLOCATED_AT TIMESTAMP(7) NOT NULL, ALLOCATED_COUNT NUMBER(19) NOT NULL,
                CONSTRAINT PK_QUEUE_LEDGER PRIMARY KEY (DEF_KEY, DEF_SCOPE, QUEUE_CODE, PERSON))
            """);
        migrationBuilder.Sql("""
            CREATE OR REPLACE TRIGGER WORKFLOW.TR_TASK_QUEUE_ADMISSION
            FOR INSERT OR UPDATE OF STATUS, ASSIGNEE, QUEUE_CODE ON WORKFLOW.TASKS COMPOUND TRIGGER
                TYPE admission IS RECORD (def_key TASKS.DEF_KEY%TYPE, def_scope DEFINITIONS.SCOPE%TYPE,
                    queue_code TASKS.QUEUE_CODE%TYPE, person TASKS.ASSIGNEE%TYPE, allocated_at TIMESTAMP, added PLS_INTEGER);
                TYPE admission_set IS TABLE OF admission INDEX BY VARCHAR2(2000);
                admissions admission_set;
                AFTER EACH ROW IS
                    k VARCHAR2(2000);
                    scope_name DEFINITIONS.SCOPE%TYPE;
                BEGIN
                    IF :NEW.STATUS = 'Reserved' AND :NEW.QUEUE_CODE IS NOT NULL AND :NEW.ASSIGNEE IS NOT NULL
                       AND (INSERTING OR :OLD.STATUS <> 'Reserved' OR :OLD.ASSIGNEE IS NULL
                         OR :OLD.ASSIGNEE <> :NEW.ASSIGNEE OR :OLD.QUEUE_CODE IS NULL OR :OLD.QUEUE_CODE <> :NEW.QUEUE_CODE) THEN
                        SELECT d.SCOPE INTO scope_name FROM CASES c JOIN DEFINITIONS d ON d.ID=c.DEFINITION_ID
                            WHERE c.ID=:NEW.CASE_ID;
                        k := LENGTH(:NEW.DEF_KEY)||':'||:NEW.DEF_KEY||LENGTH(scope_name)||':'||scope_name
                            ||LENGTH(:NEW.QUEUE_CODE)||':'||:NEW.QUEUE_CODE||RAWTOHEX(:NEW.ASSIGNEE);
                        IF NOT admissions.EXISTS(k) THEN
                            admissions(k).def_key := :NEW.DEF_KEY;
                            admissions(k).def_scope := scope_name;
                            admissions(k).queue_code := :NEW.QUEUE_CODE;
                            admissions(k).person := :NEW.ASSIGNEE;
                            admissions(k).added := 0;
                        END IF;
                        admissions(k).added := admissions(k).added + 1;
                        admissions(k).allocated_at := NVL(:NEW.ASSIGNED_AT, SYS_EXTRACT_UTC(SYSTIMESTAMP));
                    END IF;
                END AFTER EACH ROW;
                AFTER STATEMENT IS
                    k VARCHAR2(2000);
                    a admission;
                    capacity NUMBER;
                    held NUMBER;
                BEGIN
                    k := admissions.FIRST;
                    WHILE k IS NOT NULL LOOP
                        a := admissions(k);
                        -- The insert race waits for the winning transaction. Every count below starts
                        -- after the ledger lock is acquired and includes this transaction's changes.
                        UPDATE QUEUE_LEDGER SET ALLOCATED_COUNT=ALLOCATED_COUNT+a.added, LAST_ALLOCATED_AT=a.allocated_at
                            WHERE DEF_KEY=a.def_key AND DEF_SCOPE=a.def_scope AND QUEUE_CODE=a.queue_code AND PERSON=a.person;
                        IF SQL%ROWCOUNT=0 THEN
                            BEGIN
                                INSERT INTO QUEUE_LEDGER VALUES (a.def_key,a.def_scope,a.queue_code,a.person,a.allocated_at,a.added);
                            EXCEPTION WHEN DUP_VAL_ON_INDEX THEN
                                UPDATE QUEUE_LEDGER SET ALLOCATED_COUNT=ALLOCATED_COUNT+a.added, LAST_ALLOCATED_AT=a.allocated_at
                                    WHERE DEF_KEY=a.def_key AND DEF_SCOPE=a.def_scope AND QUEUE_CODE=a.queue_code AND PERSON=a.person;
                            END;
                        END IF;
                        SELECT MAX(q.cap) KEEP (DENSE_RANK LAST ORDER BY d.VERSION) INTO capacity
                          FROM DEFINITIONS d, JSON_TABLE(d.DOCUMENT, '$.queues[*]' COLUMNS
                            (code VARCHAR2(100) PATH '$.code', cap NUMBER PATH '$.capacityPerPerson')) q
                          WHERE d.DEF_KEY=a.def_key AND d.SCOPE=a.def_scope AND d.STATUS IN ('Published','Retired') AND q.code=a.queue_code;
                        IF capacity IS NOT NULL THEN
                            SELECT COUNT(*) INTO held FROM TASKS t JOIN CASES c ON c.ID=t.CASE_ID JOIN DEFINITIONS d ON d.ID=c.DEFINITION_ID
                                WHERE t.DEF_KEY=a.def_key AND d.SCOPE=a.def_scope AND t.QUEUE_CODE=a.queue_code
                                AND t.ASSIGNEE=a.person AND t.STATUS='Reserved';
                            IF held>capacity THEN RAISE_APPLICATION_ERROR(-20041,'Workflow.Task.CapacityReached'); END IF;
                        END IF;
                        k := admissions.NEXT(k);
                    END LOOP;
                END AFTER STATEMENT;
            END;
            """);
        migrationBuilder.Sql("""
            DECLARE errors_found NUMBER;
            BEGIN
                SELECT COUNT(*) INTO errors_found FROM USER_ERRORS WHERE NAME='TR_TASK_QUEUE_ADMISSION' AND ATTRIBUTE='ERROR';
                IF errors_found>0 THEN RAISE_APPLICATION_ERROR(-20042,'Queue admission trigger compilation failed'); END IF;
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER WORKFLOW.TR_TASK_QUEUE_ADMISSION");
        migrationBuilder.Sql("DROP TABLE WORKFLOW.QUEUE_LEDGER");
    }
}
