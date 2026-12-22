using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShipMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowReclaimingReleasedFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_feature_assignments_feature_id",
                table: "feature_assignments");

            migrationBuilder.CreateIndex(
                name: "IX_feature_assignments_feature_id",
                table: "feature_assignments",
                column: "feature_id",
                unique: true,
                filter: "released_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_feature_assignments_feature_id",
                table: "feature_assignments");

            migrationBuilder.CreateIndex(
                name: "IX_feature_assignments_feature_id",
                table: "feature_assignments",
                column: "feature_id",
                unique: true);
        }
    }
}
