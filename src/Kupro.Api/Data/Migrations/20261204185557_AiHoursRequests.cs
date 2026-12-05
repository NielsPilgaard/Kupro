using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiHoursRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "seats",
                table: "meeting_usage",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ai_hours_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    seats = table.Column<int>(type: "integer", nullable: false),
                    hours_included = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    hours_used = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    meeting_hours = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    voice_hours = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    reached80at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ran_out_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    meetings = table.Column<int>(type: "integer", nullable: false),
                    granted_hours = table.Column<int>(type: "integer", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reply = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_hours_requests", x => x.id);
                    table.UniqueConstraint("ak_ai_hours_requests_workspace_id_id", x => new { x.workspace_id, x.id });
                    table.ForeignKey(
                        name: "fk_ai_hours_requests_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_hours_askers",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    via_agent = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_hours_askers", x => new { x.request_id, x.member_id });
                    table.ForeignKey(
                        name: "fk_ai_hours_askers_ai_hours_requests_workspace_id_request_id",
                        columns: x => new { x.workspace_id, x.request_id },
                        principalTable: "ai_hours_requests",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ai_hours_askers_members_workspace_id_member_id",
                        columns: x => new { x.workspace_id, x.member_id },
                        principalTable: "members",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ai_hours_grants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hours = table.Column<int>(type: "integer", nullable: false),
                    operator_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_hours_grants", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_hours_grants_ai_hours_requests_workspace_id_request_id",
                        columns: x => new { x.workspace_id, x.request_id },
                        principalTable: "ai_hours_requests",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ai_hours_grants_users_operator_id",
                        column: x => x.operator_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_askers_workspace_id_member_id",
                table: "ai_hours_askers",
                columns: new[] { "workspace_id", "member_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_askers_workspace_id_request_id",
                table: "ai_hours_askers",
                columns: new[] { "workspace_id", "request_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_grants_operator_id",
                table: "ai_hours_grants",
                column: "operator_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_grants_request_id",
                table: "ai_hours_grants",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_grants_workspace_id_request_id",
                table: "ai_hours_grants",
                columns: new[] { "workspace_id", "request_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_requests_status_opened_at",
                table: "ai_hours_requests",
                columns: new[] { "status", "opened_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_hours_requests_workspace_id_period",
                table: "ai_hours_requests",
                columns: new[] { "workspace_id", "period" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_hours_askers");

            migrationBuilder.DropTable(
                name: "ai_hours_grants");

            migrationBuilder.DropTable(
                name: "ai_hours_requests");

            migrationBuilder.DropColumn(
                name: "seats",
                table: "meeting_usage");
        }
    }
}
