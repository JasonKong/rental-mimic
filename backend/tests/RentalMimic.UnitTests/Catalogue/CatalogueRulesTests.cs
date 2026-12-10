using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.UnitTests.Catalogue;

public sealed class CatalogueRulesTests
{
    [Theory]
    [InlineData("EXC-17", true)]
    [InlineData("EXC17", true)]
    [InlineData("SCL-8-E", true)]
    [InlineData("A", true)]
    [InlineData("ABCDEFGHIJ-123456789", true)]
    [InlineData("ABCDEFGHIJ-1234567890", false)]
    [InlineData("exc-17", false)]
    [InlineData("EXC--17", false)]
    [InlineData("-EXC", false)]
    [InlineData("EXC-", false)]
    [InlineData("EXC 17", false)]
    [InlineData("EXC-17\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Skus_are_capitals_and_digits_with_single_hyphens(string? sku, bool valid)
    {
        Assert.Equal(valid, CatalogueRules.IsSku(sku));
    }

    [Theory]
    [InlineData("EXC-0042", true)]
    [InlineData("SCL-9999", true)]
    [InlineData("EXC-042", false)]
    [InlineData("EXC-00042", false)]
    [InlineData("EX-0042", false)]
    [InlineData("exc-0042", false)]
    [InlineData("EXC0042", false)]
    [InlineData("EXC-0042\n", false)]
    [InlineData(null, false)]
    public void Asset_tags_are_three_capitals_a_hyphen_and_four_digits(string? tag, bool valid)
    {
        Assert.Equal(valid, CatalogueRules.IsAssetTag(tag));
    }

    [Theory]
    [InlineData(AssetStatus.InService, AssetStatus.UnderRepair, StatusChangeCheck.UseRepairs)]
    [InlineData(AssetStatus.InService, AssetStatus.Retired, StatusChangeCheck.Allowed)]
    [InlineData(AssetStatus.UnderRepair, AssetStatus.InService, StatusChangeCheck.UseRepairs)]
    [InlineData(AssetStatus.UnderRepair, AssetStatus.Retired, StatusChangeCheck.UseRepairs)]
    [InlineData(AssetStatus.InService, AssetStatus.InService, StatusChangeCheck.Unchanged)]
    [InlineData(AssetStatus.UnderRepair, AssetStatus.UnderRepair, StatusChangeCheck.UseRepairs)]
    [InlineData(AssetStatus.Retired, AssetStatus.InService, StatusChangeCheck.Final)]
    [InlineData(AssetStatus.Retired, AssetStatus.UnderRepair, StatusChangeCheck.Final)]
    [InlineData(AssetStatus.Retired, AssetStatus.Retired, StatusChangeCheck.Final)]
    public void Retired_is_final_repairs_move_a_unit_under_repair_and_a_change_must_change_something(AssetStatus from, AssetStatus to, StatusChangeCheck expected)
    {
        Assert.Equal(expected, CatalogueRules.CheckStatusChange(from, to));
    }
}
