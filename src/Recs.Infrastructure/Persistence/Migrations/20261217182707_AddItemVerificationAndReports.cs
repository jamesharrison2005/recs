using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Recs.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddItemVerificationAndReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "ConfidenceScore",
                table: "Items",
                type: "REAL",
                nullable: false,
                defaultValue: 0.6f);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastVerifiedAt",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceName",
                table: "Items",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerificationStatus",
                table: "Items",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Unverified");

            migrationBuilder.CreateTable(
                name: "ItemReports",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ItemId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ReportType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Comment = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItemReports_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Items_VerificationStatus",
                table: "Items",
                column: "VerificationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_ItemReports_ItemId",
                table: "ItemReports",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemReports_ItemId_ReportType",
                table: "ItemReports",
                columns: new[] { "ItemId", "ReportType" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ItemReports");

            migrationBuilder.DropIndex(
                name: "IX_Items_VerificationStatus",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "ConfidenceScore",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "LastVerifiedAt",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "SourceName",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "Items");
        }
    }
}
