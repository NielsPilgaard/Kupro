using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class IssueReviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "blocking",
            table: "comments",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "code",
            table: "comments",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "decision_id",
            table: "comments",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "quote",
            table: "comments",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "resolved_at",
            table: "comments",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "resolved_by_id",
            table: "comments",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "resolved_reply",
            table: "comments",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "resolved_via",
            table: "comments",
            type: "character varying(8)",
            maxLength: 8,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "review_id",
            table: "comments",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "reviews",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                summary = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                source_author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_reviews", x => x.id);
                table.UniqueConstraint("ak_reviews_workspace_id_id", x => new { x.workspace_id, x.id });
                table.ForeignKey(
                    name: "fk_reviews_issues_workspace_id_issue_id",
                    columns: x => new { x.workspace_id, x.issue_id },
                    principalTable: "issues",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_reviews_members_workspace_id_author_id",
                    columns: x => new { x.workspace_id, x.author_id },
                    principalTable: "members",
                    principalColumns: new[] { "workspace_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_comments_workspace_id_decision_id",
            table: "comments",
            columns: new[] { "workspace_id", "decision_id" });

        migrationBuilder.CreateIndex(
            name: "ix_comments_workspace_id_resolved_by_id",
            table: "comments",
            columns: new[] { "workspace_id", "resolved_by_id" });

        migrationBuilder.CreateIndex(
            name: "ix_comments_workspace_id_review_id",
            table: "comments",
            columns: new[] { "workspace_id", "review_id" });

        migrationBuilder.CreateIndex(
            name: "ix_reviews_workspace_id_author_id",
            table: "reviews",
            columns: new[] { "workspace_id", "author_id" });

        migrationBuilder.CreateIndex(
            name: "ix_reviews_workspace_id_issue_id_created_at",
            table: "reviews",
            columns: new[] { "workspace_id", "issue_id", "created_at" });

        // SetNull on a composite key would null workspace_id too (see WorkspaceForeignKeys).
        migrationBuilder.Sql("""
            ALTER TABLE comments ADD CONSTRAINT fk_comments_decisions_workspace_id_decision_id
                FOREIGN KEY (workspace_id, decision_id) REFERENCES decisions (workspace_id, id) ON DELETE SET NULL (decision_id);
            """);

        migrationBuilder.AddForeignKey(
            name: "fk_comments_members_workspace_id_resolved_by_id",
            table: "comments",
            columns: new[] { "workspace_id", "resolved_by_id" },
            principalTable: "members",
            principalColumns: new[] { "workspace_id", "id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "fk_comments_reviews_workspace_id_review_id",
            table: "comments",
            columns: new[] { "workspace_id", "review_id" },
            principalTable: "reviews",
            principalColumns: new[] { "workspace_id", "id" },
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_comments_decisions_workspace_id_decision_id",
            table: "comments");

        migrationBuilder.DropForeignKey(
            name: "fk_comments_members_workspace_id_resolved_by_id",
            table: "comments");

        migrationBuilder.DropForeignKey(
            name: "fk_comments_reviews_workspace_id_review_id",
            table: "comments");

        migrationBuilder.DropTable(
            name: "reviews");

        migrationBuilder.DropIndex(
            name: "ix_comments_workspace_id_decision_id",
            table: "comments");

        migrationBuilder.DropIndex(
            name: "ix_comments_workspace_id_resolved_by_id",
            table: "comments");

        migrationBuilder.DropIndex(
            name: "ix_comments_workspace_id_review_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "blocking",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "code",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "decision_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "quote",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_at",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_by_id",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_reply",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "resolved_via",
            table: "comments");

        migrationBuilder.DropColumn(
            name: "review_id",
            table: "comments");
    }
}
