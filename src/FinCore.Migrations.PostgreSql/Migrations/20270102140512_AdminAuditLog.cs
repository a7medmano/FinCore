using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20270102140512_AdminAuditLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuditEntries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                Action = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                TargetType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                TargetId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuditEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_AuditEntries_Users_ActorUserId",
                    column: x => x.ActorUserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuditEntries_ActorUserId",
            table: "AuditEntries",
            column: "ActorUserId");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_action",
            table: "AuditEntries",
            column: "Action");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_created_at",
            table: "AuditEntries",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_target",
            table: "AuditEntries",
            columns: new[] { "TargetType", "TargetId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuditEntries");
    }
}
