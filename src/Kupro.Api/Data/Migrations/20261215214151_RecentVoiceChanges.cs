using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class RecentVoiceChanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_activity_workspace_id_actor_id",
            table: "activity");

        migrationBuilder.CreateIndex(
            name: "ix_activity_workspace_id_actor_id_created_at",
            table: "activity",
            columns: new[] { "workspace_id", "actor_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_activity_workspace_id_actor_id_created_at",
            table: "activity");

        migrationBuilder.CreateIndex(
            name: "ix_activity_workspace_id_actor_id",
            table: "activity",
            columns: new[] { "workspace_id", "actor_id" });
    }
}
