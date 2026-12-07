using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Transfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Transfers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "varchar(14)", unicode: false, maxLength: 14, nullable: false, computedColumnSql: "'TRF-' + RIGHT(REPLICATE('0', 5) + CONVERT(varchar(10), [Id]), IIF([Id] > 99999, LEN(CONVERT(varchar(10), [Id])), 5))", stored: true),
                    FromBranchId = table.Column<int>(type: "int", nullable: false),
                    ToBranchId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    DispatchAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ArriveAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DispatchDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ArriveDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DispatchedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DispatchedBy = table.Column<int>(type: "int", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReceivedBy = table.Column<int>(type: "int", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CancelledBy = table.Column<int>(type: "int", nullable: true),
                    CancelReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Transfers", x => x.Id);
                    table.CheckConstraint("CK_Transfers_Actuals", "(([Status] IN ('InTransit', 'Received') AND [DispatchedAt] IS NOT NULL AND [DispatchedBy] IS NOT NULL) OR ([Status] IN ('Requested', 'Cancelled') AND [DispatchedAt] IS NULL AND [DispatchedBy] IS NULL)) AND (([Status] = 'Received' AND [ReceivedAt] IS NOT NULL AND [ReceivedBy] IS NOT NULL AND [ReceivedAt] > [DispatchedAt]) OR ([Status] <> 'Received' AND [ReceivedAt] IS NULL AND [ReceivedBy] IS NULL)) AND (([Status] = 'Cancelled' AND [CancelledAt] IS NOT NULL AND [CancelledBy] IS NOT NULL) OR ([Status] <> 'Cancelled' AND [CancelledAt] IS NULL AND [CancelledBy] IS NULL AND [CancelReason] IS NULL))");
                    table.CheckConstraint("CK_Transfers_Branches", "[ToBranchId] <> [FromBranchId]");
                    table.CheckConstraint("CK_Transfers_Period", "[ArriveAt] > [DispatchAt]");
                    table.CheckConstraint("CK_Transfers_Status", "[Status] IN ('Requested', 'InTransit', 'Received', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_Transfers_Branches_FromBranchId",
                        column: x => x.FromBranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_Branches_ToBranchId",
                        column: x => x.ToBranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_Users_CancelledBy",
                        column: x => x.CancelledBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_Users_DispatchedBy",
                        column: x => x.DispatchedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_Users_ReceivedBy",
                        column: x => x.ReceivedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransferAssets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TransferId = table.Column<int>(type: "int", nullable: false),
                    AssetId = table.Column<int>(type: "int", nullable: false),
                    BookingId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferAssets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransferAssets_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TransferAssets_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TransferAssets_Transfers_TransferId",
                        column: x => x.TransferId,
                        principalTable: "Transfers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TransferAssets_AssetId",
                table: "TransferAssets",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_TransferAssets_BookingId",
                table: "TransferAssets",
                column: "BookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransferAssets_TransferId_AssetId",
                table: "TransferAssets",
                columns: new[] { "TransferId", "AssetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_CancelledBy",
                table: "Transfers",
                column: "CancelledBy");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_DispatchedBy",
                table: "Transfers",
                column: "DispatchedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_FromBranchId_Status_DispatchDate",
                table: "Transfers",
                columns: new[] { "FromBranchId", "Status", "DispatchDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_Number",
                table: "Transfers",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_ReceivedBy",
                table: "Transfers",
                column: "ReceivedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_ToBranchId_Status_ArriveDate",
                table: "Transfers",
                columns: new[] { "ToBranchId", "Status", "ArriveDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TransferAssets");

            migrationBuilder.DropTable(
                name: "Transfers");
        }
    }
}
