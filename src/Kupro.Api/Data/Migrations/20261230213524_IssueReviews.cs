using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class IssueReviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "blocking",
            table: "comments",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "code",
            table: "comments",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "decision_id",
            table: "comments",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "quote",
            table: "comments",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "resolved_at",
            table: "comments",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "resolved_by_id",
            table: "comments",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "resolved_reply",
            table: "comments",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "resolved_via",
            table: "comments",
            type: "character varying(8)",
            maxLength: 8,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "reviewed_version",
            table: "comments",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_comments_workspace_id_decision_id",
            table: "comments",
            columns: new[] { "workspace_id", "decision_id" });

        migrationBuilder.CreateIndex(
            name: "ix_comments_workspace_id_resolved_by_id",
            table: "comments",
            columns: new[] { "workspace_id", "resolved_by_id" });

        // SetNull on a composite key would null workspace_id too (see WorkspaceForeignKeys).
        migrationBuilder.Sql("""
            ALTER TABLE comments ADD CONSTRAINT fk_comments_decisions_workspace_id_decision_id
                FOREIGN KEY (workspace_id, decision_id) REFERENCES decisions (workspace_id, id) ON DELETE SET NULL (decision_id);
            """);

        migrationBuilder.AddForeignKey(
            name: "fk_comments_members_workspace_id_resolved_by_id",
            table: "comments",
            columns: new[] { "workspace_id", "resolved_by_id" },
            principalTable: "members",
            principalColumns: new[] { "workspace_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_comments_decisions_workspace_id_decision_id",
            table: "comments");

        migrationBuilder.DropForeignKey(
            name: "fk_comments_members_workspace_id_resolved_by_id",
            table: "comments");

        migrationBuilder.DropIndex(
            name: "ix_comments_workspace_id_decision_id",
            table: "comments");

        migrationBuilder.DropIndex(
            name: "ix_comments_workspace_id_resolved_by_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "blocking",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "code",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "decision_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "quote",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_at",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_by_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_reply",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_via",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "reviewed_version",
            table: "comments");
    }
}
