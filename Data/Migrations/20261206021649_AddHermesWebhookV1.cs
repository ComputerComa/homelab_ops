using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomelabOps.Data.Migrations;

public partial class AddHermesWebhookV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The old agent-wide subscriptions cannot be mapped to individual requests.
        migrationBuilder.DropTable("ApprovalCallbacks");
        migrationBuilder.DropIndex("IX_ApprovalRequests_Agent_DecidedUtc", "ApprovalRequests");
        migrationBuilder.DropColumn("CallbackAttempts", "ApprovalRequests");
        migrationBuilder.DropColumn("CallbackDeliveredUtc", "ApprovalRequests");
        migrationBuilder.DropColumn("CallbackRetryUtc", "ApprovalRequests");

        migrationBuilder.CreateTable(
            name: "ApprovalCallbacks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                Agent = table.Column<string>(type: "TEXT", nullable: false),
                Url = table.Column<string>(type: "TEXT", nullable: false),
                SecretHash = table.Column<string>(type: "TEXT", nullable: false),
                EncryptedSecret = table.Column<string>(type: "TEXT", nullable: true),
                ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                RetryUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApprovalCallbacks", item => item.Id);
                table.ForeignKey("FK_ApprovalCallbacks_ApprovalRequests_RequestId", item => item.RequestId,
                    "ApprovalRequests", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_ApprovalCallbacks_ExpiresUtc", "ApprovalCallbacks", "ExpiresUtc");
        migrationBuilder.CreateIndex("IX_ApprovalCallbacks_RequestId", "ApprovalCallbacks", "RequestId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("ApprovalCallbacks");
        migrationBuilder.AddColumn<int>("CallbackAttempts", "ApprovalRequests", "INTEGER", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<DateTime>("CallbackDeliveredUtc", "ApprovalRequests", "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTime>("CallbackRetryUtc", "ApprovalRequests", "TEXT", nullable: true);
        migrationBuilder.CreateIndex("IX_ApprovalRequests_Agent_DecidedUtc", "ApprovalRequests", new[] { "Agent", "DecidedUtc" });
        migrationBuilder.CreateTable(
            name: "ApprovalCallbacks",
            columns: table => new
            {
                Agent = table.Column<string>(type: "TEXT", nullable: false),
                Url = table.Column<string>(type: "TEXT", nullable: false),
                Secret = table.Column<string>(type: "TEXT", nullable: false),
                RegisteredUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ApprovalCallbacks", item => item.Agent));
    }
}
