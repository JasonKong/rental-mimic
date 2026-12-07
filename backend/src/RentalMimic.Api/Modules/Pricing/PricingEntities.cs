using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// One version of a region's prices, of the default prices, or of one customer's prices (M9), from
/// <see cref="ValidFrom"/> until the next version starts. Every rate is in <see cref="Currency"/>
/// and excludes tax.
/// </summary>
public sealed class PriceList : AuditableEntity
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Null for the default list, which applies where a region has none.</summary>
    public int? RegionId { get; set; }

    public Region? Region { get; set; }

    /// <summary>
    /// The account customer whose own list this is (M9), or null. A list never has both a region
    /// and a customer; a customer's list may be in either currency.
    /// </summary>
    public int? CustomerId { get; set; }

    public Customer? Customer { get; set; }

    /// <summary>A regional list's currency is its region's.</summary>
    public Currency Currency { get; set; }

    /// <summary>The first pickup date, in the branch's time zone, that this version prices.</summary>
    public DateOnly ValidFrom { get; set; }

    public List<PriceRate> Rates { get; } = [];

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>One product's rates in a price list, in whole cents.</summary>
public sealed class PriceRate
{
    public int PriceListId { get; set; }

    public int ProductId { get; set; }

    /// <summary>Optional; a hire of four hours or less costs this when there is one. At most the day rate.</summary>
    public decimal? HalfDayRate { get; set; }

    public decimal DayRate { get; set; }

    public decimal WeekRate { get; set; }

    public decimal MonthRate { get; set; }

    /// <summary>The least a line of one unit costs, whatever the period.</summary>
    public decimal MinimumCharge { get; set; }

    /// <summary>Optional (M9); a hire inside one weekend window costs at most this. At least the day rate.</summary>
    public decimal? WeekendRate { get; set; }

    /// <summary>Optional (M9); a rate per 28 days for hires of 84 days or more. Above 0 and at most the month rate.</summary>
    public decimal? LongTermRate { get; set; }
}
