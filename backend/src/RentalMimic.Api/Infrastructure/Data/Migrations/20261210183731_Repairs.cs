using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Repairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Repairs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AssetId = table.Column<int>(type: "int", nullable: false),
                    OrderId = table.Column<int>(type: "int", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OpenedBy = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Outcome = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: true),
                    Cost = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClosedBy = table.Column<int>(type: "int", nullable: true),
                    ClosingNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Repairs", x => x.Id);
                    table.CheckConstraint("CK_Repairs_Closed", "([Status] = 'Open' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL) OR ([Status] = 'Closed' AND [Outcome] IS NOT NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL)");
                    table.CheckConstraint("CK_Repairs_Cost", "[Cost] IS NULL OR [Cost] BETWEEN 0 AND 1000000");
                    table.ForeignKey(
                        name: "FK_Repairs_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Repairs_Users_ClosedBy",
                        column: x => x.ClosedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Repairs_Users_OpenedBy",
                        column: x => x.OpenedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Repairs_AssetId_OpenedAt",
                table: "Repairs",
                columns: new[] { "AssetId", "OpenedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Repairs_ClosedBy",
                table: "Repairs",
                column: "ClosedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Repairs_OpenedBy",
                table: "Repairs",
                column: "OpenedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Repairs_OrderId",
                table: "Repairs",
                column: "OrderId",
                filter: "[OrderId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Repairs_OpenPerAsset",
                table: "Repairs",
                column: "AssetId",
                unique: true,
                filter: "[Status] = 'Open'");

            // A unit that is under repair already gets an open repair: the reason and time of its
            // latest status change, or, if it has none, its own creation.
            migrationBuilder.Sql(
                """
                INSERT INTO [Repairs] ([AssetId], [Description], [OpenedAt], [OpenedBy], [Status])
                SELECT a.[Id],
                       COALESCE(c.[Reason], N'Under repair'),
                       COALESCE(c.[At], a.[CreatedAt]),
                       COALESCE(c.[By], a.[CreatedBy], (SELECT MIN([Id]) FROM [Users])),
                       'Open'
                FROM [Assets] a
                OUTER APPLY (
                    SELECT TOP (1) s.[Reason], s.[At], s.[By]
                    FROM [AssetStatusChanges] s
                    WHERE s.[AssetId] = a.[Id] AND s.[ToStatus] = 'UnderRepair'
                    ORDER BY s.[At] DESC, s.[Id] DESC) c
                WHERE a.[Status] = 'UnderRepair'
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Repairs");
        }
    }
}
