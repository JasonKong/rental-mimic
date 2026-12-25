using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>
/// A group of products. Categories are two levels deep: a top-level category (no parent) holds
/// subcategories, and products belong to a subcategory.
/// </summary>
public sealed class Category : AuditableEntity
{
    public int Id { get; set; }

    /// <summary>Null for a top-level category.</summary>
    public int? ParentId { get; set; }

    public Category? Parent { get; set; }

    /// <summary>Unique among the categories with the same parent, ignoring case.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its name in the storefront's URLs, unique among all categories (M11).</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>The position among the categories with the same parent, from 0.</summary>
    public int SortOrder { get; set; }

    public List<Category> Children { get; } = [];

    public List<Product> Products { get; } = [];
}

/// <summary>One line of a product's specifications, such as "Operating weight" and "1.7 t".</summary>
public sealed record ProductSpec(string Name, string Value);

/// <summary>Something that can be hired. The physical units are its <see cref="Asset"/>s.</summary>
public sealed class Product : AuditableEntity
{
    public int Id { get; set; }

    /// <summary>A subcategory, never a top-level category.</summary>
    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;

    /// <summary>Unique, like <c>EXC-17</c>; it can be changed.</summary>
    public string Sku { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Its name in the storefront's URLs, unique among products (M11).</summary>
    public string Slug { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>Stored as one JSON column.</summary>
    public List<ProductSpec> Specs { get; set; } = [];

    /// <summary>How long a returned unit needs (cleaning, checks) before it can go out again.</summary>
    public int TurnaroundMinutes { get; set; }

    /// <summary>Days between services of a unit (M19), or null when the product has no service schedule.</summary>
    public int? ServiceIntervalDays { get; set; }

    /// <summary>How long a service of one unit usually takes (M19); the "Book service" suggestion uses it. One day by default.</summary>
    public int ServiceMinutes { get; set; } = CatalogueRules.DefaultServiceMinutes;

    public bool IsActive { get; set; } = true;

    public byte[] RowVersion { get; set; } = [];

    /// <summary>Its pictures in order; the first is its main picture (M11).</summary>
    public List<ProductImage> Images { get; } = [];
}

/// <summary>
/// One picture of a product (M11). Its bytes are in the image store under <see cref="Key"/>,
/// which two rows share when they show the same bytes; the file goes with the last of them.
/// </summary>
public sealed class ProductImage : AuditableEntity
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    /// <summary>The SHA-256 of the bytes in hex, then the extension.</summary>
    public string Key { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public int Width { get; set; }

    public int Height { get; set; }

    public int ByteSize { get; set; }

    /// <summary>What the picture shows, for people who cannot see it.</summary>
    public string AltText { get; set; } = string.Empty;

    /// <summary>The position among the product's images, from 0.</summary>
    public int SortOrder { get; set; }
}

public enum AssetStatus
{
    InService,
    UnderRepair,
    Retired,
}

/// <summary>One physical unit of a product, kept at one branch.</summary>
public sealed class Asset : AuditableEntity
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    /// <summary>Set when the asset is created; only a transfer's receipt moves it to another branch (M8).</summary>
    public int BranchId { get; set; }

    /// <summary>Unique, like <c>EXC-0042</c>; fixed once the asset exists.</summary>
    public string AssetTag { get; set; } = string.Empty;

    public string SerialNumber { get; set; } = string.Empty;

    public AssetStatus Status { get; set; } = AssetStatus.InService;

    public DateOnly AcquiredOn { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>One change of an asset's status, kept as history. Rows are only ever added.</summary>
public sealed class AssetStatusChange
{
    public int Id { get; set; }

    public int AssetId { get; set; }

    public AssetStatus FromStatus { get; set; }

    public AssetStatus ToStatus { get; set; }

    public string Reason { get; set; } = string.Empty;

    public DateTimeOffset At { get; set; }

    /// <summary>The user who made the change.</summary>
    public int By { get; set; }
}

public enum RepairStatus
{
    Open,
    Closed,

    /// <summary>Booked to start later (M22): the unit stays in service until then.</summary>
    Scheduled,

    /// <summary>Scheduled and then not wanted (M22).</summary>
    Cancelled,
}

public enum RepairOutcome
{
    Repaired,
    Retired,
}

/// <summary>
/// The job of mending one unit (M20). A unit is under repair exactly while it has an open repair;
/// opening and closing change its status in the same save.
/// </summary>
public sealed class Repair
{
    public int Id { get; set; }

    public int AssetId { get; set; }

    /// <summary>The order whose check-in found the damage; null for a repair opened by hand. It has no foreign key: the Catalogue module does not refer to orders.</summary>
    public int? OrderId { get; set; }

    public string Description { get; set; } = string.Empty;

    public DateTimeOffset OpenedAt { get; set; }

    public int OpenedBy { get; set; }

    public RepairStatus Status { get; set; }

    /// <summary>Null while the repair is open.</summary>
    public RepairOutcome? Outcome { get; set; }

    /// <summary>What it cost, in the currency of the branch's region and without tax; null until closed, and may stay null.</summary>
    public decimal? Cost { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public int? ClosedBy { get; set; }

    public string? ClosingNote { get; set; }

    /// <summary>JSON: the parts and labour the cost is made of (M22); empty when it was given as one amount.</summary>
    public string Lines { get; set; } = "[]";

    /// <summary>Who outside the company does the work (M22), and their reference for it.</summary>
    public string? Repairer { get; set; }

    public string? RepairerReference { get; set; }

    /// <summary>When a scheduled repair is meant to start and for how many days (M22); null for one opened at once.</summary>
    public DateTimeOffset? ScheduledStartAt { get; set; }

    public int? ScheduledDays { get; set; }

    /// <summary>The maintenance block that holds those days.</summary>
    public Guid? BlockGroupId { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
