using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20270102134256_TransactionStatusAndReversals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReversalOfEntryId",
            table: "JournalEntries",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ReversedByEntryId",
            table: "JournalEntries",
            type: "uuid",
            nullable: true);

        // Existing rows predate the status column. "Posted" is what they are: an entry that
        // exists has already moved the money. The default is dropped immediately afterwards so
        // the column matches the model, which has no database-side default.
        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "JournalEntries",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Posted");

        migrationBuilder.Sql("ALTER TABLE \"JournalEntries\" ALTER COLUMN \"Status\" DROP DEFAULT;");

        migrationBuilder.CreateIndex(
            name: "ix_journal_entries_reversal_of",
            table: "JournalEntries",
            column: "ReversalOfEntryId");

        migrationBuilder.CreateIndex(
            name: "ix_journal_entries_user_id",
            table: "JournalEntries",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_journal_entries_reversal_of",
            table: "JournalEntries");

        migrationBuilder.DropIndex(
            name: "ix_journal_entries_user_id",
            table: "JournalEntries");

        migrationBuilder.DropColumn(
            name: "ReversalOfEntryId",
            table: "JournalEntries");

        migrationBuilder.DropColumn(
            name: "ReversedByEntryId",
            table: "JournalEntries");

        migrationBuilder.DropColumn(
            name: "Status",
            table: "JournalEntries");
    }
}
