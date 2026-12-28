using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Logonexus.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceTeamQuotaAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceId",
                table: "AiUsageAuditLogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WorkspaceAiQuotas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UsageDateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                    DailyRequestsUsed = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    DailyTokensUsed = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    DailyRequestsLimit = table.Column<int>(type: "integer", nullable: false, defaultValue: 500),
                    DailyTokensLimit = table.Column<int>(type: "integer", nullable: false, defaultValue: 500000),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceAiQuotas", x => x.Id);
                    table.CheckConstraint("CK_WorkspaceAiQuotas_DailyRequestsLimit_Positive", "\"DailyRequestsLimit\" > 0");
                    table.CheckConstraint("CK_WorkspaceAiQuotas_DailyRequestsUsed_NonNegative", "\"DailyRequestsUsed\" >= 0");
                    table.CheckConstraint("CK_WorkspaceAiQuotas_DailyTokensLimit_Positive", "\"DailyTokensLimit\" > 0");
                    table.CheckConstraint("CK_WorkspaceAiQuotas_DailyTokensUsed_NonNegative", "\"DailyTokensUsed\" >= 0");
                    table.ForeignKey(
                        name: "FK_WorkspaceAiQuotas_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TaskItems_AssigneeUserId",
                table: "TaskItems",
                column: "AssigneeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageAuditLogs_WorkspaceId_CreatedAt",
                table: "AiUsageAuditLogs",
                columns: new[] { "WorkspaceId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAiQuotas_WorkspaceId",
                table: "WorkspaceAiQuotas",
                column: "WorkspaceId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AiUsageAuditLogs_Workspaces_WorkspaceId",
                table: "AiUsageAuditLogs",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskItems_AspNetUsers_AssigneeUserId",
                table: "TaskItems",
                column: "AssigneeUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AiUsageAuditLogs_Workspaces_WorkspaceId",
                table: "AiUsageAuditLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskItems_AspNetUsers_AssigneeUserId",
                table: "TaskItems");

            migrationBuilder.DropTable(
                name: "WorkspaceAiQuotas");

            migrationBuilder.DropIndex(
                name: "IX_TaskItems_AssigneeUserId",
                table: "TaskItems");

            migrationBuilder.DropIndex(
                name: "IX_AiUsageAuditLogs_WorkspaceId_CreatedAt",
                table: "AiUsageAuditLogs");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "AiUsageAuditLogs");
        }
    }
}
