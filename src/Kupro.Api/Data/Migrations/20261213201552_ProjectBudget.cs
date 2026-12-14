using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProjectBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "budget_from",
                table: "projects",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "budget_hours",
                table: "projects",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "budget_to",
                table: "projects",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "budget_from",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "budget_hours",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "budget_to",
                table: "projects");
        }
    }
}
