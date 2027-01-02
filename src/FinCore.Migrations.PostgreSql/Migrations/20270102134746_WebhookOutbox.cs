using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20270102134746_WebhookOutbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WebhookEndpoints",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Secret = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                EventTypes = table.Column<List<string>>(type: "text[]", nullable: false),
                Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebhookEndpoints", x => x.Id);
                table.ForeignKey(
                    name: "FK_WebhookEndpoints_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "WebhookEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                Payload = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebhookEvents", x => x.Id);
                table.ForeignKey(
                    name: "FK_WebhookEvents_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "WebhookDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                WebhookEventId = table.Column<Guid>(type: "uuid", nullable: false),
                WebhookEndpointId = table.Column<Guid>(type: "uuid", nullable: false),
                Attempt = table.Column<int>(type: "integer", nullable: false),
                StatusCode = table.Column<int>(type: "integer", nullable: true),
                Succeeded = table.Column<bool>(type: "boolean", nullable: false),
                Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                DurationMs = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebhookDeliveries", x => x.Id);
                table.ForeignKey(
                    name: "FK_WebhookDeliveries_WebhookEndpoints_WebhookEndpointId",
                    column: x => x.WebhookEndpointId,
                    principalTable: "WebhookEndpoints",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_WebhookDeliveries_WebhookEvents_WebhookEventId",
                    column: x => x.WebhookEventId,
                    principalTable: "WebhookEvents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_WebhookDeliveries_WebhookEndpointId",
            table: "WebhookDeliveries",
            column: "WebhookEndpointId");

        migrationBuilder.CreateIndex(
            name: "ix_webhook_deliveries_event_attempt",
            table: "WebhookDeliveries",
            columns: new[] { "WebhookEventId", "Attempt" });

        migrationBuilder.CreateIndex(
            name: "ix_webhook_endpoints_user_id",
            table: "WebhookEndpoints",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "ix_webhook_events_status_next_attempt",
            table: "WebhookEvents",
            columns: new[] { "Status", "NextAttemptAt" });

        migrationBuilder.CreateIndex(
            name: "ix_webhook_events_user_created",
            table: "WebhookEvents",
            columns: new[] { "UserId", "CreatedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WebhookDeliveries");

        migrationBuilder.DropTable(
            name: "WebhookEndpoints");

        migrationBuilder.DropTable(
            name: "WebhookEvents");
    }
}
