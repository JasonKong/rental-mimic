using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Shop;

namespace RentalMimic.UnitTests.Shop;

/// <summary>The design's M11 notice rules: which changes drop which storefront tags, and when a failed send is tried again.</summary>
public sealed class StorefrontNoticeRulesTests
{
    [Fact]
    public void Catalogue_changes_drop_the_category_and_product_reads()
    {
        foreach (var entity in new object[] { new Category(), new Product(), new ProductImage() })
        {
            Assert.Equal(["categories", "products"], StorefrontTags.Of(entity));
        }
    }

    [Fact]
    public void Branch_changes_drop_the_branch_reads()
    {
        foreach (var entity in new object[] { new Region(), new Branch(), new BranchOpeningHours(), new BranchClosure() })
        {
            Assert.Equal(["branches"], StorefrontTags.Of(entity));
        }
    }

    [Fact]
    public void Changes_the_storefront_does_not_show_drop_nothing()
    {
        Assert.Empty(StorefrontTags.Of(new Asset()));
        Assert.Empty(StorefrontTags.Of(new StorefrontNotice()));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(19, 300)]
    public void A_failed_send_waits_5_seconds_doubling_up_to_5_minutes(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), StorefrontNoticeSender.RetryAfter(attempts));
}
