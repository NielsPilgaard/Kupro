using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class IssueDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "decisions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                why_it_matters = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                options = table.Column<string>(type: "jsonb", nullable: false),
                proposed_option = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                proposal_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                revisit_if = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                code = table.Column<string>(type: "jsonb", nullable: false),
                replaces_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                outcome_option = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                outcome_text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                outcome_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                decided_via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                search_vector = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true, computedColumnSql: "to_tsvector('english', question || ' ' || why_it_matters || ' ' || proposal_reason || ' ' || coalesce(outcome_text, '') || ' ' || coalesce(outcome_reason, '') || ' ' || coalesce(revisit_if, '')) || to_tsvector('danish', question || ' ' || why_it_matters || ' ' || proposal_reason || ' ' || coalesce(outcome_text, '') || ' ' || coalesce(outcome_reason, '') || ' ' || coalesce(revisit_if, '')) || jsonb_to_tsvector('english', options, '[\"string\"]') || jsonb_to_tsvector('danish', options, '[\"string\"]')", stored: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_decisions", x => x.id);
                table.UniqueConstraint("ak_decisions_workspace_id_id", x => new { x.workspace_id, x.id });
                table.ForeignKey(
                    name: "fk_decisions_issues_workspace_id_issue_id",
                    columns: x => new { x.workspace_id, x.issue_id },
                    principalTable: "issues",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_decisions_members_workspace_id_created_by_id",
                    columns: x => new { x.workspace_id, x.created_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_decisions_members_workspace_id_decided_by_id",
                    columns: x => new { x.workspace_id, x.decided_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        // SetNull on a composite key would null workspace_id too (see WorkspaceForeignKeys).
        migrationBuilder.Sql("""
            ALTER TABLE decisions ADD CONSTRAINT fk_decisions_decisions_workspace_id_replaces_id
                FOREIGN KEY (workspace_id, replaces_id) REFERENCES decisions (workspace_id, id) ON DELETE SET NULL (replaces_id);
            """);

        migrationBuilder.CreateTable(
            name: "earlier_outcomes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                decision_id = table.Column<Guid>(type: "uuid", nullable: false),
                option = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                decided_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                decided_via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reopened_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                reopened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_earlier_outcomes", x => x.id);
                table.ForeignKey(
                    name: "fk_earlier_outcomes_decisions_workspace_id_decision_id",
                    columns: x => new { x.workspace_id, x.decision_id },
                    principalTable: "decisions",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_earlier_outcomes_members_workspace_id_decided_by_id",
                    columns: x => new { x.workspace_id, x.decided_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_earlier_outcomes_members_workspace_id_reopened_by_id",
                    columns: x => new { x.workspace_id, x.reopened_by_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_decisions_issue_id_number",
            table: "decisions",
            columns: new[] { "issue_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_decisions_search_vector",
            table: "decisions",
            column: "search_vector")
            .Annotation("Npgsql:IndexMethod", "GIN");

        migrationBuilder.CreateIndex(
            name: "ix_decisions_workspace_id_created_by_id",
            table: "decisions",
            columns: new[] { "workspace_id", "created_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_decisions_workspace_id_decided_by_id",
            table: "decisions",
            columns: new[] { "workspace_id", "decided_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_decisions_workspace_id_issue_id",
            table: "decisions",
            columns: new[] { "workspace_id", "issue_id" });

        migrationBuilder.CreateIndex(
            name: "ix_decisions_workspace_id_replaces_id",
            table: "decisions",
            columns: new[] { "workspace_id", "replaces_id" });

        migrationBuilder.CreateIndex(
            name: "ix_earlier_outcomes_workspace_id_decided_by_id",
            table: "earlier_outcomes",
            columns: new[] { "workspace_id", "decided_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_earlier_outcomes_workspace_id_decision_id",
            table: "earlier_outcomes",
            columns: new[] { "workspace_id", "decision_id" });

        migrationBuilder.CreateIndex(
            name: "ix_earlier_outcomes_workspace_id_reopened_by_id",
            table: "earlier_outcomes",
            columns: new[] { "workspace_id", "reopened_by_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "earlier_outcomes");

        migrationBuilder.DropTable(
            name: "decisions");
    }
}
