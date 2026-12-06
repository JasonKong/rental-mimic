using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Customers;

public enum CustomerType
{
    /// <summary>Pays at the counter; has no discount and leaves a phone number.</summary>
    WalkIn,

    /// <summary>Has an account with an email and may have a discount.</summary>
    Account,
}

/// <summary>How a customer's code follows from its ID.</summary>
public static class CustomerCode
{
    /// <summary>
    /// <c>CUS-</c> and the ID padded to five digits, longer once the IDs are. The expression is
    /// deterministic, so the database can store and index the column.
    /// </summary>
    public const string Sql =
        "'CUS-' + RIGHT(REPLICATE('0', 5) + CONVERT(varchar(10), [Id]), IIF([Id] > 99999, LEN(CONVERT(varchar(10), [Id])), 5))";

    public static string For(int id) => $"CUS-{id:D5}";
}

public sealed class Customer : AuditableEntity
{
    public int Id { get; set; }

    /// <summary><c>CUS-</c> and the ID in five or more digits, such as <c>CUS-00042</c>; computed by the database.</summary>
    public string Code { get; private set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public CustomerType Type { get; set; }

    /// <summary>A percentage taken off every line: 12.5 is 12.5 %.</summary>
    public decimal DiscountPercent { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public bool IsActive { get; set; } = true;

    public byte[] RowVersion { get; set; } = [];
}
