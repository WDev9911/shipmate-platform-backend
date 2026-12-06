using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShipMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVerificationFeatureChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "all_items_checked",
                table: "verification_checklists");

            migrationBuilder.DropColumn(
                name: "completed_at",
                table: "verification_checklists");

            migrationBuilder.CreateTable(
                name: "verification_feature_assignments",
                columns: table => new
                {
                    checklist_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    assigned_by = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    ai_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_verification_feature_assignments", x => new { x.checklist_id, x.feature_id });
                    table.ForeignKey(
                        name: "FK_verification_feature_assignments_verification_checklists_ch~",
                        column: x => x.checklist_id,
                        principalTable: "verification_checklists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "verification_feature_confirmations",
                columns: table => new
                {
                    checklist_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_verification_feature_confirmations", x => new { x.checklist_id, x.feature_id, x.user_id });
                    table.ForeignKey(
                        name: "FK_verification_feature_confirmations_verification_checklists_~",
                        column: x => x.checklist_id,
                        principalTable: "verification_checklists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Lists made before features were listed: every locked feature goes under the main journey, as a new list
            // would have it. A direct tick can only be made once every feature is confirmed, and none is yet, so all
            // direct ticks on a list that now has features go (notes stay), except on a version already shipped,
            // which stays as it was.
            migrationBuilder.Sql("""
                INSERT INTO verification_feature_assignments (checklist_id, feature_id, item_key, assigned_by)
                SELECT c.id, f.feature_id, 'main_user_journey', 'default'
                FROM verification_checklists c
                JOIN snapshot_features f ON f.snapshot_id = c.mvp_snapshot_id
                WHERE f.status = 'locked';

                UPDATE verification_checklist_items i
                SET checked = false, checked_by_user_id = NULL, checked_at = NULL
                FROM verification_checklists c
                WHERE c.id = i.checklist_id
                  AND i.checked
                  AND EXISTS (SELECT 1 FROM verification_feature_assignments a WHERE a.checklist_id = c.id)
                  AND NOT EXISTS (SELECT 1 FROM ship_cards s
                                  WHERE s.workspace_id = c.workspace_id AND s.snapshot_version = c.snapshot_version);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "verification_feature_assignments");

            migrationBuilder.DropTable(
                name: "verification_feature_confirmations");

            migrationBuilder.AddColumn<bool>(
                name: "all_items_checked",
                table: "verification_checklists",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "completed_at",
                table: "verification_checklists",
                type: "timestamp with time zone",
                nullable: true);
        }
    }
}
