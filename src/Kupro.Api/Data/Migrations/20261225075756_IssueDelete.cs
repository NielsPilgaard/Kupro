using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class IssueDelete : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "email",
            table: "feedback_contacts",
            type: "character varying(320)",
            maxLength: 320,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(320)",
            oldMaxLength: 320);

        migrationBuilder.AddColumn<byte[]>(
            name: "email_hash",
            table: "feedback_contacts",
            type: "bytea",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "issue_deletions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                deleted_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_issue_deletions", x => x.id);
                table.ForeignKey(
                    name: "fk_issue_deletions_members_workspace_id_deleted_by_id",
                    columns: x => new { x.workspace_id, x.deleted_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_issue_deletions_workspaces_workspace_id",
                    column: x => x.workspace_id,
                    principalTable: "workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_contacts_workspace_id_email_hash",
            table: "feedback_contacts",
            columns: new[] { "workspace_id", "email_hash" });

        migrationBuilder.CreateIndex(
            name: "ix_issue_deletions_workspace_id_deleted_by_id",
            table: "issue_deletions",
            columns: new[] { "workspace_id", "deleted_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_issue_deletions_workspace_id_key",
            table: "issue_deletions",
            columns: new[] { "workspace_id", "key" });

        // Issues a meeting made belong to whoever started it, not to the meeting agent.
        migrationBuilder.Sql("""
            UPDATE issues i SET created_by_id = m.started_by_id
            FROM activity a
            JOIN meeting_proposals p ON p.workspace_id = a.workspace_id AND p.id = a.proposal_id
            JOIN meetings m ON m.workspace_id = p.workspace_id AND m.id = p.session_id
            WHERE a.workspace_id = i.workspace_id AND a.issue_id = i.id AND a.kind = 'created' AND a.via = 'Meeting';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "issue_deletions");

        migrationBuilder.DropIndex(
            name: "ix_feedback_contacts_workspace_id_email_hash",
            table: "feedback_contacts");

        migrationBuilder.DropColumn(
            name: "email_hash",
            table: "feedback_contacts");

        migrationBuilder.AlterColumn<string>(
            name: "email",
            table: "feedback_contacts",
            type: "character varying(320)",
            maxLength: 320,
            nullable: false,
            defaultValue: "",
            oldClrType: typeof(string),
            oldType: "character varying(320)",
            oldMaxLength: 320,
            oldNullable: true);
    }
}
