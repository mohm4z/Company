using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Audit.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase D volume check (docs/plans/AUDIT-PLAN.md): the filter indexes end with SEQ, the last key of the paging order, so a
    /// page is read in order from the index instead of sorting every matching record.
    /// </summary>
    public partial class AuditIndexesEndWithSeq : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AUDIT_RECORDS_ACTION",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS");

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ACTION",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "CATEGORY", "ACTION", "OCCURRED_AT_UTC", "SEQ" });

            // Not in the model (complex-property columns, see AuditRecordConfiguration): written by hand, like InitialAudit.
            migrationBuilder.DropIndex(name: "IX_AUDIT_RECORDS_ACTOR", schema: "AUDITLOG", table: "AUDIT_RECORDS");
            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ACTOR",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "ACTOR_ID", "OCCURRED_AT_UTC", "SEQ" });

            migrationBuilder.DropIndex(name: "IX_AUDIT_RECORDS_ENTITY", schema: "AUDITLOG", table: "AUDIT_RECORDS");
            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ENTITY",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "SERVICE", "ENTITY_TYPE", "ENTITY_ID", "OCCURRED_AT_UTC", "SEQ" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AUDIT_RECORDS_ACTION",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS");

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ACTION",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "CATEGORY", "ACTION", "OCCURRED_AT_UTC" });

            migrationBuilder.DropIndex(name: "IX_AUDIT_RECORDS_ACTOR", schema: "AUDITLOG", table: "AUDIT_RECORDS");
            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ACTOR",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "ACTOR_ID", "OCCURRED_AT_UTC" });

            migrationBuilder.DropIndex(name: "IX_AUDIT_RECORDS_ENTITY", schema: "AUDITLOG", table: "AUDIT_RECORDS");
            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_RECORDS_ENTITY",
                schema: "AUDITLOG",
                table: "AUDIT_RECORDS",
                columns: new[] { "SERVICE", "ENTITY_TYPE", "ENTITY_ID", "OCCURRED_AT_UTC" });
        }
    }
}
