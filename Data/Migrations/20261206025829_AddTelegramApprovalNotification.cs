using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomelabOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramApprovalNotification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TelegramNotifiedUtc",
                table: "ApprovalRequests",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TelegramNotifiedUtc",
                table: "ApprovalRequests");
        }
    }
}
