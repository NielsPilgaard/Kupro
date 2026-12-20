using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class FeedbackStatusEmails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "follows_issue_id",
            table: "feedback_reports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "last_told",
            table: "feedback_reports",
            type: "character varying(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "reporter_verified",
            table: "feedback_reports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "site",
            table: "feedback_reports",
            type: "character varying(260)",
            maxLength: 260,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "submission_id",
            table: "feedback_reports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "status_emails",
            table: "feedback_keys",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "feedback_contacts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                confirm_token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                confirm_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirms_sent = table.Column<int>(type: "integer", nullable: false),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_feedback_contacts", x => x.id);
                table.ForeignKey(
                    name: "fk_feedback_contacts_workspaces_workspace_id",
                    column: x => x.workspace_id,
                    principalTable: "workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_workspace_id_follows_issue_id",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "follows_issue_id" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_workspace_id_key_id_submission_id",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "key_id", "submission_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_workspace_id_reporter_email_created_at",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "reporter_email", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_contacts_confirm_token_hash",
            table: "feedback_contacts",
            column: "confirm_token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_feedback_contacts_workspace_id_email",
            table: "feedback_contacts",
            columns: new[] { "workspace_id", "email" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_feedback_reports_issues_workspace_id_follows_issue_id",
            table: "feedback_reports",
            columns: new[] { "workspace_id", "follows_issue_id" },
            principalTable: "issues",
            principalColumns: new[] { "workspace_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_feedback_reports_issues_workspace_id_follows_issue_id",
            table: "feedback_reports");

        migrationBuilder.DropTable(
            name: "feedback_contacts");

        migrationBuilder.DropIndex(
            name: "ix_feedback_reports_workspace_id_follows_issue_id",
            table: "feedback_reports");

        migrationBuilder.DropIndex(
            name: "ix_feedback_reports_workspace_id_key_id_submission_id",
            table: "feedback_reports");

        migrationBuilder.DropIndex(
            name: "ix_feedback_reports_workspace_id_reporter_email_created_at",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "follows_issue_id",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "last_told",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "reporter_verified",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "site",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "submission_id",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "status_emails",
            table: "feedback_keys");
    }
}
