using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Integration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "INTEGRATION");

            migrationBuilder.CreateTable(
                name: "IDEMPOTENCY_KEYS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    KEY_HASH = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    FINGERPRINT = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    EXPIRES_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    RESPONSE_STATUS = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    CONTENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LOCATION = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    BODY = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IDEMPOTENCY_KEYS", x => x.KEY_HASH);
                });

            migrationBuilder.CreateTable(
                name: "INBOX_MESSAGES",
                schema: "INTEGRATION",
                columns: table => new
                {
                    MESSAGE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TOPIC = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    EVENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    HANDLED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INBOX_MESSAGES", x => x.MESSAGE_ID);
                });

            migrationBuilder.CreateTable(
                name: "INT_ASYNC_REQUESTS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    REQUEST_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    OPERATION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CALLER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CORRELATION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    ORDERING_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    PAYLOAD_JSON = table.Column<string>(type: "CLOB", nullable: false),
                    TRACE_PARENT = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: true),
                    STATE = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    NEXT_ATTEMPT_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    LEASE_UNTIL_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    LAST_ERROR_ID = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: true),
                    LAST_CALL_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    COMPLETED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_ASYNC_REQUESTS", x => x.REQUEST_ID);
                    table.CheckConstraint("CK_INT_ASYNC_REQUESTS_PAYLOAD_JSON", "\"PAYLOAD_JSON\" IS JSON");
                });

            migrationBuilder.CreateTable(
                name: "INT_CALLS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    CALL_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DIRECTION = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    OPERATION = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    CALLER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    OUTCOME = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    VENDOR_STATUS = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    DURATION_MS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ATTEMPT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    REQUEST_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    CORRELATION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    ERROR_ID = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: true),
                    TRACE_ID = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: true),
                    DETAIL = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: true),
                    REQUEST_PAYLOAD = table.Column<string>(type: "CLOB", nullable: true),
                    RESPONSE_PAYLOAD = table.Column<string>(type: "CLOB", nullable: true),
                    AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_CALLS", x => x.CALL_ID);
                });

            migrationBuilder.CreateTable(
                name: "INT_CONNECTIONS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CONNECTOR_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    NAME = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    ENABLED = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    SETTINGS_JSON = table.Column<string>(type: "CLOB", nullable: false),
                    LOG_LEVEL = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_BY = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_CONNECTIONS", x => x.CONNECTION_ID);
                    table.CheckConstraint("CK_INT_CONNECTIONS_SETTINGS_JSON", "\"SETTINGS_JSON\" IS JSON");
                });

            migrationBuilder.CreateTable(
                name: "INT_INBOUND_MESSAGES",
                schema: "INTEGRATION",
                columns: table => new
                {
                    RECEIPT_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    PARTNER_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    EVENT_TYPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    EVENT_ID = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    BODY = table.Column<string>(type: "CLOB", nullable: false),
                    STATE = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LAST_ERROR_ID = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: true),
                    TRACE_ID = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: true),
                    RECEIVED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    PROCESSED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_INBOUND_MESSAGES", x => x.RECEIPT_ID);
                });

            migrationBuilder.CreateTable(
                name: "INT_PARTNERS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    PARTNER_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    NAME = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    CONNECTOR_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    ENABLED = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    ALLOWED_EVENTS = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    ALLOWED_QUERIES = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    IP_ALLOW_LIST = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    RATE_LIMIT_PER_MINUTE = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_BY = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_PARTNERS", x => x.PARTNER_ID);
                });

            migrationBuilder.CreateTable(
                name: "OUTBOX_LOCK",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ID = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LOCKED_BY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LOCKED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OUTBOX_LOCK", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "OUTBOX_MESSAGES",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ID = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    MESSAGE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TOPIC = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    MESSAGE_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    EVENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    PAYLOAD = table.Column<string>(type: "NCLOB", nullable: false),
                    OCCURRED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    TRACE_PARENT = table.Column<string>(type: "VARCHAR2(55)", unicode: false, maxLength: 55, nullable: true),
                    PROCESSED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LAST_ERROR = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OUTBOX_MESSAGES", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "INT_BINDINGS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    CAPABILITY_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    ENABLED = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CHANGED_BY = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_BINDINGS", x => x.CAPABILITY_ID);
                    table.ForeignKey(
                        name: "FK_INT_BINDINGS_CONNECTION",
                        column: x => x.CONNECTION_ID,
                        principalSchema: "INTEGRATION",
                        principalTable: "INT_CONNECTIONS",
                        principalColumn: "CONNECTION_ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "INT_CONNECTION_POLICIES",
                schema: "INTEGRATION",
                columns: table => new
                {
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    OPERATION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    TIMEOUT_MS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    MAX_ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RETRY_INITIAL_DELAY_MS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RETRY_MAX_DELAY_MS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    BREAKER_FAILURE_PERCENT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    BREAKER_MIN_THROUGHPUT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    BREAKER_BREAK_SECONDS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    CONCURRENCY_LIMIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RATE_LIMIT_PER_SECOND = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ORDERED = table.Column<bool>(type: "BOOLEAN", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_CONNECTION_POLICIES", x => new { x.CONNECTION_ID, x.OPERATION_ID });
                    table.ForeignKey(
                        name: "FK_INT_CONN_POLICIES_CONN",
                        column: x => x.CONNECTION_ID,
                        principalSchema: "INTEGRATION",
                        principalTable: "INT_CONNECTIONS",
                        principalColumn: "CONNECTION_ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "INT_SECRETS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    CONNECTION_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    NAME = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CIPHER_TEXT = table.Column<byte[]>(type: "BLOB", nullable: false),
                    NONCE = table.Column<byte[]>(type: "RAW(12)", nullable: false),
                    KEY_ID = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: false),
                    UPDATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_BY = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_SECRETS", x => new { x.CONNECTION_ID, x.NAME });
                    table.ForeignKey(
                        name: "FK_INT_SECRETS_CONNECTION",
                        column: x => x.CONNECTION_ID,
                        principalSchema: "INTEGRATION",
                        principalTable: "INT_CONNECTIONS",
                        principalColumn: "CONNECTION_ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "INT_PARTNER_KEYS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    KEY_ID = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    PARTNER_ID = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CIPHER_TEXT = table.Column<byte[]>(type: "BLOB", nullable: false),
                    NONCE = table.Column<byte[]>(type: "RAW(12)", nullable: false),
                    SECRET_KEY_ID = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    EXPIRES_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    REVOKED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_PARTNER_KEYS", x => x.KEY_ID);
                    table.ForeignKey(
                        name: "FK_INT_PARTNER_KEYS_PARTNER",
                        column: x => x.PARTNER_ID,
                        principalSchema: "INTEGRATION",
                        principalTable: "INT_PARTNERS",
                        principalColumn: "PARTNER_ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                schema: "INTEGRATION",
                table: "OUTBOX_LOCK",
                columns: new[] { "ID", "LOCKED_AT_UTC", "LOCKED_BY" },
                values: new object[] { 1, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_IDEMPOTENCY_KEYS_EXPIRES",
                schema: "INTEGRATION",
                table: "IDEMPOTENCY_KEYS",
                column: "EXPIRES_AT_UTC");

            migrationBuilder.CreateIndex(
                name: "IX_INT_ASYNC_CALLER_CORR",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                columns: new[] { "CALLER", "CORRELATION_ID" });

            migrationBuilder.CreateIndex(
                name: "IX_INT_ASYNC_ORDERING",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                columns: new[] { "ORDERING_KEY", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_INT_ASYNC_STATE_NEXT",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                columns: new[] { "STATE", "NEXT_ATTEMPT_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_INT_BINDINGS_CONNECTION",
                schema: "INTEGRATION",
                table: "INT_BINDINGS",
                column: "CONNECTION_ID");

            migrationBuilder.CreateIndex(
                name: "IX_INT_CALLS_AT",
                schema: "INTEGRATION",
                table: "INT_CALLS",
                column: "AT_UTC");

            migrationBuilder.CreateIndex(
                name: "IX_INT_CALLS_CONNECTION_AT",
                schema: "INTEGRATION",
                table: "INT_CALLS",
                columns: new[] { "CONNECTION_ID", "AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_INT_CALLS_CORRELATION",
                schema: "INTEGRATION",
                table: "INT_CALLS",
                column: "CORRELATION_ID");

            migrationBuilder.CreateIndex(
                name: "IX_INT_CALLS_OUTCOME_AT",
                schema: "INTEGRATION",
                table: "INT_CALLS",
                columns: new[] { "OUTCOME", "AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_INT_INBOUND_STATE_AT",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES",
                columns: new[] { "STATE", "RECEIVED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "UX_INT_INBOUND_PARTNER_EVENT",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES",
                columns: new[] { "PARTNER_ID", "EVENT_ID" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_INT_PARTNER_KEYS_PARTNER",
                schema: "INTEGRATION",
                table: "INT_PARTNER_KEYS",
                column: "PARTNER_ID");

            migrationBuilder.CreateIndex(
                name: "IX_OUTBOX_MESSAGES_PENDING",
                schema: "INTEGRATION",
                table: "OUTBOX_MESSAGES",
                columns: new[] { "PROCESSED_AT_UTC", "ID" });

            migrationBuilder.CreateIndex(
                name: "UX_OUTBOX_MESSAGES_MESSAGE_ID",
                schema: "INTEGRATION",
                table: "OUTBOX_MESSAGES",
                column: "MESSAGE_ID",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IDEMPOTENCY_KEYS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INBOX_MESSAGES",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_ASYNC_REQUESTS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_BINDINGS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_CALLS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_CONNECTION_POLICIES",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_INBOUND_MESSAGES",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_PARTNER_KEYS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_SECRETS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "OUTBOX_LOCK",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "OUTBOX_MESSAGES",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_PARTNERS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "INT_CONNECTIONS",
                schema: "INTEGRATION");
        }
    }
}
