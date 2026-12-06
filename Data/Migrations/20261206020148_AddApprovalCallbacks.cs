using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomelabOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalCallbacks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CallbackAttempts",
                table: "ApprovalRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "CallbackDeliveredUtc",
                table: "ApprovalRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CallbackRetryUtc",
                table: "ApprovalRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ApprovalCallbacks",
                columns: table => new
                {
                    Agent = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    Secret = table.Column<string>(type: "TEXT", nullable: false),
                    RegisteredUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalCallbacks", x => x.Agent);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalRequests_Agent_DecidedUtc",
                table: "ApprovalRequests",
                columns: new[] { "Agent", "DecidedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApprovalCallbacks");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalRequests_Agent_DecidedUtc",
                table: "ApprovalRequests");

            migrationBuilder.DropColumn(
                name: "CallbackAttempts",
                table: "ApprovalRequests");

            migrationBuilder.DropColumn(
                name: "CallbackDeliveredUtc",
                table: "ApprovalRequests");

            migrationBuilder.DropColumn(
                name: "CallbackRetryUtc",
                table: "ApprovalRequests");
        }
    }
}
