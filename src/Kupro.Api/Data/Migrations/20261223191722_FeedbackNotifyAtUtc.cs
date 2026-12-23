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
        migrationBuilder.AddColumn<Guid>(
            name: "about_id",
            table: "outbox",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "notify_quote",
            table: "feedback_reports",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "notified_through",
            table: "feedback_keys",
            type: "timestamp with time zone",
            nullable: true);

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
            name: "about_id",
            table: "outbox");

        migrationBuilder.DropColumn(
            name: "notify_quote",
            table: "feedback_reports");

        migrationBuilder.DropColumn(
            name: "notified_through",
            table: "feedback_keys");

        migrationBuilder.DropColumn(
            name: "notify_at_utc",
            table: "feedback_keys");
    }
}
