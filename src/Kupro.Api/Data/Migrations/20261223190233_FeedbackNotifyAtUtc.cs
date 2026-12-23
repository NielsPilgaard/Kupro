using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kupro.Api.Data.Migrations;

/// <inheritdoc />
public partial class FeedbackNotifyAtUtc : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<TimeOnly>(
            name: "notify_at_utc",
            table: "feedback_keys",
            type: "time without time zone",
            nullable: false,
            // The default for new sites (FeedbackNotifications.DefaultDailyAtUtc).
            defaultValue: new TimeOnly(7, 0, 0));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "notify_at_utc",
            table: "feedback_keys");
    }
}
