using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShipMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeadlineAndDeliverySummary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "deadline_change_count",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "locked_deadline",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "approved_feature_count",
                table: "ship_cards",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "confirmation_count",
                table: "ship_cards",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "deadline_change_count",
                table: "ship_cards",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "launch_deadline_at_ship",
                table: "ship_cards",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "locked_deadline",
                table: "ship_cards",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "no_deadline_at_lock",
                table: "ship_cards",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "self_override_count",
                table: "ship_cards",
                type: "integer",
                nullable: true);

            // Workspaces locked before the deadline at Lock was kept: their current deadline is the best value left, and
            // changes made before now were not counted. Without it, their Ship Card would say there was no deadline.
            migrationBuilder.Sql(
                "UPDATE workspaces SET locked_deadline = launch_deadline WHERE first_locked_at IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "deadline_change_count",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "locked_deadline",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "approved_feature_count",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "confirmation_count",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "deadline_change_count",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "launch_deadline_at_ship",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "locked_deadline",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "no_deadline_at_lock",
                table: "ship_cards");

            migrationBuilder.DropColumn(
                name: "self_override_count",
                table: "ship_cards");
        }
    }
}
