using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class LongTermRate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceRates_Amounts",
                table: "PriceRates");

            migrationBuilder.AddColumn<decimal>(
                name: "LongTermRate",
                table: "PriceRates",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceRates_Amounts",
                table: "PriceRates",
                sql: "[DayRate] > 0 AND [WeekRate] > 0 AND [MonthRate] > 0 AND [MinimumCharge] >= 0 AND ([HalfDayRate] IS NULL OR ([HalfDayRate] > 0 AND [HalfDayRate] <= [DayRate])) AND ([WeekendRate] IS NULL OR [WeekendRate] >= [DayRate]) AND ([LongTermRate] IS NULL OR ([LongTermRate] > 0 AND [LongTermRate] <= [MonthRate]))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceRates_Amounts",
                table: "PriceRates");

            migrationBuilder.DropColumn(
                name: "LongTermRate",
                table: "PriceRates");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceRates_Amounts",
                table: "PriceRates",
                sql: "[DayRate] > 0 AND [WeekRate] > 0 AND [MonthRate] > 0 AND [MinimumCharge] >= 0 AND ([HalfDayRate] IS NULL OR ([HalfDayRate] > 0 AND [HalfDayRate] <= [DayRate])) AND ([WeekendRate] IS NULL OR [WeekendRate] >= [DayRate])");
        }
    }
}
