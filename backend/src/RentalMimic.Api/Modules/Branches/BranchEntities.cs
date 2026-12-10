using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Branches;

public enum Currency
{
    NZD,
    AUD,
}

/// <summary>A group of branches that share a currency and a tax rate.</summary>
public sealed class Region : AuditableEntity
{
    public int Id { get; set; }

    /// <summary>Three capital letters; fixed once the region exists.</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Currency Currency { get; set; }

    /// <summary>A fraction: 0.15 is 15 %.</summary>
    public decimal TaxRate { get; set; }

    public List<Branch> Branches { get; } = [];
}

public sealed class Branch : AuditableEntity
{
    public int Id { get; set; }

    public int RegionId { get; set; }

    public Region Region { get; set; } = null!;

    /// <summary>Like <c>AKL01</c>; fixed once the branch exists, because order numbers include it.</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Its name in the storefront's URLs, unique among branches (M11).</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>An IANA time zone, such as <c>Pacific/Auckland</c>.</summary>
    public string TimeZoneId { get; set; } = string.Empty;

    public string AddressLine { get; set; } = string.Empty;

    public string City { get; set; } = string.Empty;

    public string Postcode { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Whether customers of this branch's orders get pickup and return reminders (M19).</summary>
    public bool RemindersEnabled { get; set; } = true;

    public byte[] RowVersion { get; set; } = [];

    public List<BranchOpeningHours> OpeningHours { get; } = [];

    public List<BranchClosure> Closures { get; } = [];
}

/// <summary>The hours of one weekday. A day without a row is a day the branch is closed.</summary>
public sealed class BranchOpeningHours
{
    public int BranchId { get; set; }

    public DayOfWeek DayOfWeek { get; set; }

    public TimeOnly OpensAt { get; set; }

    public TimeOnly ClosesAt { get; set; }
}

/// <summary>A date the branch is closed, such as a public holiday. At most one per branch and date.</summary>
public sealed class BranchClosure : AuditableEntity
{
    public int Id { get; set; }

    public int BranchId { get; set; }

    public DateOnly Date { get; set; }

    public string Reason { get; set; } = string.Empty;
}
