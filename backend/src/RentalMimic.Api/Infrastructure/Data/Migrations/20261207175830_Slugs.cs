using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Slugs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nullable first, so the existing rows can be given their slugs before the column is required.
            foreach (var table in Tables)
            {
                migrationBuilder.AddColumn<string>(
                    name: "Slug",
                    table: table.Name,
                    type: "varchar(60)",
                    unicode: false,
                    maxLength: 60,
                    nullable: true);
            }

            foreach (var table in Tables)
            {
                migrationBuilder.Sql(FillSlugs(table.Name, table.Fallback));
                migrationBuilder.Sql(SeparateClashes(table.Name));
                migrationBuilder.AlterColumn<string>(
                    name: "Slug",
                    table: table.Name,
                    type: "varchar(60)",
                    unicode: false,
                    maxLength: 60,
                    nullable: false,
                    oldClrType: typeof(string),
                    oldType: "varchar(60)",
                    oldUnicode: false,
                    oldMaxLength: 60,
                    oldNullable: true);
                migrationBuilder.CreateIndex(
                    name: $"IX_{table.Name}_Slug",
                    table: table.Name,
                    column: "Slug",
                    unique: true);
            }
        }

        private static readonly (string Name, string Fallback)[] Tables =
            [("Categories", "category"), ("Products", "product"), ("Branches", "branch")];

        /// <summary>
        /// The slug rule of <c>Slugs.From</c> in SQL: accents dropped (a varchar cast in a Greek code page
        /// maps accented Latin letters to plain ones), letters lowered, every run of other characters one
        /// hyphen, cut at a hyphen to fit 60. A name with no letter or digit gets the table's word and the id.
        /// </summary>
        private static string FillSlugs(string table, string fallback) => $$"""
            WITH Numbers AS (
                SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS N FROM sys.all_columns
            ),
            Names AS (
                SELECT Id, LOWER(CAST([Name] COLLATE SQL_Latin1_General_CP1253_CI_AI AS varchar(200))) COLLATE Latin1_General_BIN2 AS Name
                FROM [{{table}}]
            ),
            Kept AS (
                SELECT Names.Id, Numbers.N,
                    CASE WHEN SUBSTRING(Names.Name, Numbers.N, 1) LIKE '[a-z0-9]' THEN SUBSTRING(Names.Name, Numbers.N, 1) ELSE ' ' END AS C
                FROM Names JOIN Numbers ON Numbers.N <= DATALENGTH(Names.Name)
            ),
            Words AS (
                -- Single spaces between words, then each space a hyphen.
                SELECT Id, REPLACE(REPLACE(REPLACE(TRIM(STRING_AGG(C, '') WITHIN GROUP (ORDER BY N)), ' ', '<>'), '><', ''), '<>', '-') AS Slug
                FROM Kept
                GROUP BY Id
            )
            UPDATE t SET Slug = CASE
                    WHEN w.Slug IS NULL OR w.Slug = '' THEN '{{fallback}}-' + CAST(t.Id AS varchar(11))
                    WHEN LEN(w.Slug) <= 60 THEN w.Slug
                    WHEN SUBSTRING(w.Slug, 61, 1) = '-' THEN LEFT(w.Slug, 60)
                    WHEN CHARINDEX('-', LEFT(w.Slug, 60)) > 0 THEN LEFT(w.Slug, 60 - CHARINDEX('-', REVERSE(LEFT(w.Slug, 60))))
                    ELSE LEFT(w.Slug, 60)
                END
            FROM [{{table}}] t
            LEFT JOIN Words w ON w.Id = t.Id;
            """;

        /// <summary>Rows that share a slug keep it on the lowest id; the others add their id until none clash.</summary>
        private static string SeparateClashes(string table) => $$"""
            WHILE EXISTS (SELECT 1 FROM [{{table}}] GROUP BY Slug HAVING COUNT(*) > 1)
            BEGIN
                WITH Clashes AS (
                    SELECT Slug, '-' + CAST(Id AS varchar(11)) AS Suffix,
                        ROW_NUMBER() OVER (PARTITION BY Slug ORDER BY Id) AS Position
                    FROM [{{table}}]
                )
                UPDATE Clashes SET Slug = TRIM('-' FROM LEFT(Slug, 60 - LEN(Suffix))) + Suffix
                WHERE Position > 1;
            END
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_Slug",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Categories_Slug",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Branches_Slug",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Branches");
        }
    }
}
