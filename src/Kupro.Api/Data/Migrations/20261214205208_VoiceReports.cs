using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class VoiceReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "voice_reports",
                table: "workspaces",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "Allowed");

            migrationBuilder.CreateTable(
                name: "voice_report_consents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    surface = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    text_version = table.Column<int>(type: "integer", nullable: false),
                    text_language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_voice_report_consents", x => x.id);
                    table.ForeignKey(
                        name: "fk_voice_report_consents_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "voice_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    audio_seconds = table.Column<double>(type: "double precision", nullable: true),
                    corpus_case = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reminded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_voice_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_voice_reports_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_voice_reports_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_voice_report_consents_deleted_at",
                table: "voice_report_consents",
                column: "deleted_at");

            migrationBuilder.CreateIndex(
                name: "ix_voice_report_consents_user_id_at",
                table: "voice_report_consents",
                columns: new[] { "user_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_voice_reports_created_at",
                table: "voice_reports",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_voice_reports_user_id_created_at",
                table: "voice_reports",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_voice_reports_workspace_id",
                table: "voice_reports",
                column: "workspace_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "voice_report_consents");

            migrationBuilder.DropTable(
                name: "voice_reports");

            migrationBuilder.DropColumn(
                name: "voice_reports",
                table: "workspaces");
        }
    }
}
