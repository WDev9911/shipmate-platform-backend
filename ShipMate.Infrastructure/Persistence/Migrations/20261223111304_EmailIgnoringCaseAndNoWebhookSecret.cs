using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShipMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailIgnoringCaseAndNoWebhookSecret : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_users_email",
                table: "users");

            // One account per address whatever its letter case. Written by hand: the EF model can't index an expression.
            // Fails if two accounts already differ only by case; which one to keep is a person's decision.
            migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_users_email_lower\" ON users (lower(email));");

            migrationBuilder.DropColumn(
                name: "webhook_secret",
                table: "workspaces");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX \"IX_users_email_lower\";");

            migrationBuilder.AddColumn<string>(
                name: "webhook_secret",
                table: "workspaces",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_users_email",
                table: "users",
                column: "email",
                unique: true);
        }
    }
}
