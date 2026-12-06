using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomelabOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMobileApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "External",
                table: "ApprovalRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                CREATE TRIGGER PreserveApprovalType
                BEFORE UPDATE OF External ON ApprovalRequests
                BEGIN
                    SELECT RAISE(ABORT, 'Approval request type is immutable');
                END;
                """);

            migrationBuilder.CreateTable(
                name: "ApprovalDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    OperatorName = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    SecretHash = table.Column<string>(type: "TEXT", nullable: false),
                    PairingExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PushToken = table.Column<string>(type: "TEXT", nullable: true),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalDevices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApprovalDevices_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ApprovalDeliveries",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalDeliveries", x => new { x.DeviceId, x.RequestId });
                    table.ForeignKey(
                        name: "FK_ApprovalDeliveries_ApprovalDevices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "ApprovalDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ApprovalDeliveries_ApprovalRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "ApprovalRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalDeliveries_RequestId",
                table: "ApprovalDeliveries",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalDevices_SecretHash",
                table: "ApprovalDevices",
                column: "SecretHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalDevices_UserId",
                table: "ApprovalDevices",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER PreserveApprovalType;");

            migrationBuilder.DropTable(
                name: "ApprovalDeliveries");

            migrationBuilder.DropTable(
                name: "ApprovalDevices");

            migrationBuilder.DropColumn(
                name: "External",
                table: "ApprovalRequests");
        }
    }
}
