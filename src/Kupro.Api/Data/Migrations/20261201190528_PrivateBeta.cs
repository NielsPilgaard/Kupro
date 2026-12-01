using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PrivateBeta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "waitlist_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    language = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    team_size = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    current_tool = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ai_agents = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    switch_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    consent_text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    consent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirm_token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    confirm_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waitlist_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "beta_invites",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    language = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    invited_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    bound_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bound_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_workspace_id = table.Column<Guid>(type: "uuid", nullable: true),
                    joined_waitlist_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    team_size = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    current_tool = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ai_agents = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    switch_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_beta_invites", x => x.id);
                    table.ForeignKey(
                        name: "fk_beta_invites_users_bound_user_id",
                        column: x => x.bound_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_beta_invites_users_invited_by_id",
                        column: x => x.invited_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_beta_invites_waitlist_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "waitlist_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_beta_invites_workspaces_created_workspace_id",
                        column: x => x.created_workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "operator_actions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    operator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    invite_id = table.Column<Guid>(type: "uuid", nullable: true),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_workspace_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operator_actions", x => x.id);
                    table.ForeignKey(
                        name: "fk_operator_actions_beta_invites_invite_id",
                        column: x => x.invite_id,
                        principalTable: "beta_invites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_operator_actions_users_operator_id",
                        column: x => x.operator_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_operator_actions_workspaces_target_workspace_id",
                        column: x => x.target_workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_bound_user_id",
                table: "beta_invites",
                column: "bound_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_created_workspace_id",
                table: "beta_invites",
                column: "created_workspace_id");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_email",
                table: "beta_invites",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_entry_id",
                table: "beta_invites",
                column: "entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_invited_by_id",
                table: "beta_invites",
                column: "invited_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_token_hash",
                table: "beta_invites",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_operator_actions_at",
                table: "operator_actions",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_operator_actions_invite_id",
                table: "operator_actions",
                column: "invite_id");

            migrationBuilder.CreateIndex(
                name: "ix_operator_actions_operator_id",
                table: "operator_actions",
                column: "operator_id");

            migrationBuilder.CreateIndex(
                name: "ix_operator_actions_target_workspace_id",
                table: "operator_actions",
                column: "target_workspace_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_confirm_token_hash",
                table: "waitlist_entries",
                column: "confirm_token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_created_at",
                table: "waitlist_entries",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_email",
                table: "waitlist_entries",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "operator_actions");

            migrationBuilder.DropTable(
                name: "beta_invites");

            migrationBuilder.DropTable(
                name: "waitlist_entries");
        }
    }
}
