using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledRepairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Repairs_OpenPerAsset",
                table: "Repairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Repairs_Closed",
                table: "Repairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings");

            migrationBuilder.AddColumn<Guid>(
                name: "BlockGroupId",
                table: "Repairs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScheduledDays",
                table: "Repairs",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ScheduledStartAt",
                table: "Repairs",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_Repairs_OpenPerAsset",
                table: "Repairs",
                column: "AssetId",
                unique: true,
                filter: "[Status] IN ('Open', 'Scheduled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Repairs_Closed",
                table: "Repairs",
                sql: "([Status] = 'Open' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL) OR ([Status] = 'Closed' AND [Outcome] IS NOT NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL) OR ([Status] = 'Scheduled' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL AND [ScheduledStartAt] IS NOT NULL) OR ([Status] = 'Cancelled' AND [Outcome] IS NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL AND [Cost] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings",
                sql: "[Purpose] IS NULL OR ([Kind] = 'Maintenance' AND [Purpose] IN ('Service', 'Repair'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Repairs_OpenPerAsset",
                table: "Repairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Repairs_Closed",
                table: "Repairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "BlockGroupId",
                table: "Repairs");

            migrationBuilder.DropColumn(
                name: "ScheduledDays",
                table: "Repairs");

            migrationBuilder.DropColumn(
                name: "ScheduledStartAt",
                table: "Repairs");

            migrationBuilder.CreateIndex(
                name: "UX_Repairs_OpenPerAsset",
                table: "Repairs",
                column: "AssetId",
                unique: true,
                filter: "[Status] = 'Open'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Repairs_Closed",
                table: "Repairs",
                sql: "([Status] = 'Open' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL) OR ([Status] = 'Closed' AND [Outcome] IS NOT NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings",
                sql: "[Purpose] IS NULL OR ([Kind] = 'Maintenance' AND [Purpose] = 'Service')");
        }
    }
}
