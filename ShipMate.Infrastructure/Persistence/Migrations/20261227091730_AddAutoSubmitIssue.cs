using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShipMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAutoSubmitIssue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "auto_submit_issue_at",
                table: "feature_assignments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "auto_submit_issue_code",
                table: "feature_assignments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "auto_submit_issue_sha",
                table: "feature_assignments",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "auto_submit_issue_at",
                table: "feature_assignments");

            migrationBuilder.DropColumn(
                name: "auto_submit_issue_code",
                table: "feature_assignments");

            migrationBuilder.DropColumn(
                name: "auto_submit_issue_sha",
                table: "feature_assignments");
        }
    }
}
