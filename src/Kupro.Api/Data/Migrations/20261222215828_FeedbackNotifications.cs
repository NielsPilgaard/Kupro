using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class FeedbackNotifyLists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "notify_pending",
            table: "feedback_reports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "notify",
            table: "feedback_keys",
            type: "character varying(8)",
            maxLength: 8,
            nullable: false,
            // Existing sites notify on each report, as new ones do (task 079 migration).
            defaultValue: "Each");

        migrationBuilder.CreateTable(
            name: "feedback_notify_targets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                key_id = table.Column<Guid>(type: "uuid", nullable: false),
                channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                address = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                confirm_token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                confirm_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirms_sent = table.Column<int>(type: "integer", nullable: false),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                added_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_feedback_notify_targets", x => x.id);
                table.ForeignKey(
                    name: "fk_feedback_notify_targets_feedback_keys_workspace_id_key_id",
                    columns: x => new { x.workspace_id, x.key_id },
                    principalTable: "feedback_keys",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_feedback_notify_targets_members_workspace_id_added_by_id",
                    columns: x => new { x.workspace_id, x.added_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_feedback_notify_targets_workspaces_workspace_id",
                    column: x => x.workspace_id,
                    principalTable: "workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_reports_notify_pending",
            table: "feedback_reports",
            column: "key_id",
            filter: "notify_pending");

        migrationBuilder.CreateIndex(
            name: "ix_feedback_notify_targets_confirm_token_hash",
            table: "feedback_notify_targets",
            column: "confirm_token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_feedback_notify_targets_workspace_id_added_by_id",
            table: "feedback_notify_targets",
            columns: new[] { "workspace_id", "added_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_feedback_notify_targets_workspace_id_key_id_channel_address",
            table: "feedback_notify_targets",
            columns: new[] { "workspace_id", "key_id", "channel", "address" },
            unique: true);

        // Each live site's list starts with the Owner who made it, confirmed when Kupro verified their address; the
        // rest add themselves, or are added, through a confirmation (task 079).
        migrationBuilder.Sql("""
            INSERT INTO feedback_notify_targets (id, workspace_id, key_id, channel, address, language, confirms_sent, confirmed_at, added_by_id, created_at)
            SELECT gen_random_uuid(), k.workspace_id, k.id, 'Email', lower(trim(u.email)),
                   CASE WHEN u.locale LIKE 'da%' THEN 'da' ELSE 'en' END, 0, now(), k.created_by_id, now()
            FROM feedback_keys k
            JOIN members m ON m.workspace_id = k.workspace_id AND m.id = k.created_by_id
            JOIN users u ON u.id = m.user_id
            WHERE k.revoked_at IS NULL AND u.email_verified
            ON CONFLICT DO NOTHING;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "feedback_notify_targets");

        migrationBuilder.DropIndex(
            name: "ix_feedback_reports_notify_pending",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "notify_pending",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "notify",
            table: "feedback_keys");
    }
}
