using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class IssueVersions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "description_at",
            table: "issues",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "description_by_id",
            table: "issues",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "description_version",
            table: "issues",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<string>(
            name: "description_via",
            table: "issues",
            type: "character varying(8)",
            maxLength: 8,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "issue_versions",
            columns: table => new
            {
                issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: true),
                written_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                written_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_issue_versions", x => new { x.issue_id, x.number });
                table.ForeignKey(
                    name: "fk_issue_versions_issues_workspace_id_issue_id",
                    columns: x => new { x.workspace_id, x.issue_id },
                    principalTable: "issues",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_issue_versions_members_workspace_id_written_by_id",
                    columns: x => new { x.workspace_id, x.written_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_issues_workspace_id_description_by_id",
            table: "issues",
            columns: new[] { "workspace_id", "description_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_issue_versions_workspace_id_issue_id",
            table: "issue_versions",
            columns: new[] { "workspace_id", "issue_id" });

        migrationBuilder.CreateIndex(
            name: "ix_issue_versions_workspace_id_written_by_id",
            table: "issue_versions",
            columns: new[] { "workspace_id", "written_by_id" });

        migrationBuilder.AddForeignKey(
            name: "fk_issues_members_workspace_id_description_by_id",
            table: "issues",
            columns: new[] { "workspace_id", "description_by_id" },
            principalTable: "members",
            principalColumns: new[] { "workspace_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_issues_members_workspace_id_description_by_id",
            table: "issues");

        migrationBuilder.DropTable(
            name: "issue_versions");

        migrationBuilder.DropIndex(
            name: "ix_issues_workspace_id_description_by_id",
            table: "issues");

        migrationBuilder.DropColumn(
            name: "description_at",
            table: "issues");

        migrationBuilder.DropColumn(
            name: "description_by_id",
            table: "issues");

        migrationBuilder.DropColumn(
            name: "description_version",
            table: "issues");

        migrationBuilder.DropColumn(
            name: "description_via",
            table: "issues");
    }
}
