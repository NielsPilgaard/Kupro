using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class FeedbackIntake : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "owner_only",
            table: "attachments",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "feedback_keys",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                project_id = table.Column<Guid>(type: "uuid", nullable: false),
                agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                origins = table.Column<List<string>>(type: "text[]", nullable: false),
                trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                position = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                button_text = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                accent = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_feedback_keys", x => x.id);
                table.UniqueConstraint("ak_feedback_keys_workspace_id_id", x => new { x.workspace_id, x.id });
                table.ForeignKey(
                    name: "fk_feedback_keys_members_workspace_id_agent_id",
                    columns: x => new { x.workspace_id, x.agent_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_feedback_keys_members_workspace_id_created_by_id",
                    columns: x => new { x.workspace_id, x.created_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_feedback_keys_projects_workspace_id_project_id",
                    columns: x => new { x.workspace_id, x.project_id },
                    principalTable: "projects",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_feedback_keys_workspaces_workspace_id",
                    column: x => x.workspace_id,
                    principalTable: "workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "feedback_reports",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                key_id = table.Column<Guid>(type: "uuid", nullable: true),
                reporter_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                reporter_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                reporter_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                raw_description = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                raw_screenshot_id = table.Column<Guid>(type: "uuid", nullable: true),
                mark_x = table.Column<double>(type: "double precision", nullable: true),
                mark_y = table.Column<double>(type: "double precision", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_feedback_reports", x => x.id);
                table.ForeignKey(
                    name: "fk_feedback_reports_feedback_keys_workspace_id_key_id",
                    columns: x => new { x.workspace_id, x.key_id },
                    principalTable: "feedback_keys",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_feedback_reports_issues_workspace_id_issue_id",
                    columns: x => new { x.workspace_id, x.issue_id },
                    principalTable: "issues",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_feedback_reports_workspaces_workspace_id",
                    column: x => x.workspace_id,
                    principalTable: "workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_keys_key",
            table: "feedback_keys",
            column: "key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_feedback_keys_workspace_id_agent_id",
            table: "feedback_keys",
            columns: new[] { "workspace_id", "agent_id" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_keys_workspace_id_created_at",
            table: "feedback_keys",
            columns: new[] { "workspace_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_keys_workspace_id_created_by_id",
            table: "feedback_keys",
            columns: new[] { "workspace_id", "created_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_keys_workspace_id_project_id",
            table: "feedback_keys",
            columns: new[] { "workspace_id", "project_id" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_workspace_id_issue_id",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "issue_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_workspace_id_key_id_created_at",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "key_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "feedback_reports");

        migrationBuilder.DropTable(
            name: "feedback_keys");

        migrationBuilder.DropColumn(
            name: "owner_only",
            table: "attachments");
    }
}
