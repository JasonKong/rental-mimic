using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

internal static class OrdersDb
{
    public const string NumberSequence = "OrderNumbers";

    public static DbSet<Order> Orders(this AppDbContext db) => db.Set<Order>();

    public static DbSet<OrderLine> OrderLines(this AppDbContext db) => db.Set<OrderLine>();

    public static DbSet<OrderLineAsset> OrderLineAssets(this AppDbContext db) => db.Set<OrderLineAsset>();

    public static DbSet<OrderEvent> OrderEvents(this AppDbContext db) => db.Set<OrderEvent>();

    /// <summary>
    /// The next value of the order number sequence. No other order gets it, even when the
    /// transaction that took it rolls back, so numbers can have gaps. The query is not composed
    /// (no <c>SingleAsync</c>): SQL Server refuses <c>NEXT VALUE FOR</c> in a subquery.
    /// </summary>
    public static async Task<long> NextOrderNumberAsync(this AppDbContext db, CancellationToken ct) =>
        (await db.Database.SqlQueryRaw<long>($"SELECT NEXT VALUE FOR [{NumberSequence}] AS [Value]").ToListAsync(ct)).Single();
}

/// <summary>Order numbers: the branch code and six digits, such as <c>AKL01-000123</c>.</summary>
public static class OrderNumber
{
    public static string For(string branchCode, long sequence) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{branchCode}-{sequence:D6}");
}

internal static class OrderSql
{
    public static string In<TEnum>(params TEnum[] values)
        where TEnum : struct, Enum =>
        string.Join(", ", values.Select(v => $"'{v}'"));

    public static string All<TEnum>()
        where TEnum : struct, Enum =>
        In(Enum.GetValues<TEnum>());
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public const int MaxNotesLength = 500;

    public void Configure(EntityTypeBuilder<Order> order)
    {
        var picked = OrderSql.In(OrderStatus.OnRent, OrderStatus.Returned, OrderStatus.Closed);
        var returned = OrderSql.In(OrderStatus.Returned, OrderStatus.Closed);
        order.ToTable("Orders", table =>
        {
            table.HasCheckConstraint("CK_Orders_Status", $"[Status] IN ({OrderSql.All<OrderStatus>()})");
            table.HasCheckConstraint("CK_Orders_Source", $"[Source] IN ({OrderSql.All<OrderSource>()})");
            table.HasCheckConstraint("CK_Orders_Period", "[ReturnAt] > [PickupAt] AND [ReturnDate] >= [PickupDate]");

            // The actual times come with the statuses that record them, and a return follows its
            // pickup. NULL is spelled out: a check constraint lets an unknown result through.
            table.HasCheckConstraint(
                "CK_Orders_Actuals",
                $"(([Status] IN ({picked}) AND [ActualPickupAt] IS NOT NULL) OR ([Status] NOT IN ({picked}) AND [ActualPickupAt] IS NULL))"
                + $" AND (([Status] IN ({returned}) AND [ActualReturnAt] IS NOT NULL AND [ActualReturnAt] > [ActualPickupAt]) OR ([Status] NOT IN ({returned}) AND [ActualReturnAt] IS NULL))");
            table.HasCheckConstraint(
                "CK_Orders_Totals",
                "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Tax] >= 0"
                + " AND [Subtotal] = [Gross] - [Discount] AND [Total] = [Subtotal] + [Tax]");
            table.HasCheckConstraint(
                "CK_Orders_Rates", "[DiscountPercent] >= 0 AND [DiscountPercent] <= 100 AND [TaxRate] >= 0");
        });
        order.Metadata.Model.AddSequence(OrdersDb.NumberSequence);
        order.Property(o => o.Number).HasMaxLength(20).IsUnicode(false);
        order.HasIndex(o => o.Number).IsUnique();
        order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        order.Property(o => o.Source).HasConversion<string>().HasMaxLength(20).IsUnicode(false)
            .HasDefaultValue(OrderSource.BackOffice);
        order.Property(o => o.Currency).HasConversion<string>().HasMaxLength(3).IsUnicode(false);
        order.Property(o => o.DiscountPercent).HasPrecision(5, 2);
        order.Property(o => o.TaxRate).HasPrecision(5, 4);
        order.Property(o => o.Gross).HasPrecision(19, 2);
        order.Property(o => o.Discount).HasPrecision(19, 2);
        order.Property(o => o.Subtotal).HasPrecision(19, 2);
        order.Property(o => o.Tax).HasPrecision(19, 2);
        order.Property(o => o.Total).HasPrecision(19, 2);
        order.Property(o => o.Notes).HasMaxLength(MaxNotesLength);
        order.Property(o => o.RowVersion).IsRowVersion();

        // The order list and the branch board filter by branch, status and date.
        order.HasIndex(o => new { o.BranchId, o.Status, o.PickupDate });
        order.HasIndex(o => new { o.BranchId, o.Status, o.ReturnDate });
        order.HasIndex(o => new { o.CustomerId, o.PickupDate });

        // The list without a status, newest pickup first, for a branch or across branches: read in
        // index order instead of sorting every order (measured on the large seed in M6). The
        // number and customer let the text search test each order in the index (M7).
        order.HasIndex(o => new { o.BranchId, o.PickupDate });
        order.HasIndex(o => o.PickupDate).IncludeProperties(o => new { o.BranchId, o.Status, o.Number, o.CustomerId });

        // The branch board's overdue orders, late returns and quotes about to expire: the branch's
        // orders on rent, those returned in the last week and its quotes, without reading every
        // order it has closed (measured on the large seed in M7).
        order.HasIndex(o => new { o.BranchId, o.Status, o.ActualReturnAt })
            .IncludeProperties(o => new { o.ReturnAt, o.QuoteValidUntil });

        order.HasOne<Branch>().WithMany().HasForeignKey(o => o.BranchId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne<Customer>().WithMany().HasForeignKey(o => o.CustomerId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne<PriceList>().WithMany().HasForeignKey(o => o.PriceListId).OnDelete(DeleteBehavior.Restrict);
        order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        order.HasMany(o => o.Events).WithOne().HasForeignKey(e => e.OrderId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> line)
    {
        line.ToTable("OrderLines", table =>
        {
            table.HasCheckConstraint("CK_OrderLines_Quantity", $"[Quantity] BETWEEN 1 AND {QuoteRules.MaxQuantity}");
            table.HasCheckConstraint(
                "CK_OrderLines_Amounts", "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Net] = [Gross] - [Discount]");
            table.HasCheckConstraint(
                "CK_OrderLines_Time", "([IsHalfDay] = 1 AND [ChargeableDays] = 0) OR ([IsHalfDay] = 0 AND [ChargeableDays] >= 1)");
            table.HasCheckConstraint("CK_OrderLines_Json", "ISJSON([RatesSnapshot]) = 1 AND ISJSON([Breakdown]) = 1");
        });
        line.HasIndex(l => new { l.OrderId, l.ProductId }).IsUnique();
        line.Property(l => l.Gross).HasPrecision(19, 2);
        line.Property(l => l.Discount).HasPrecision(19, 2);
        line.Property(l => l.Net).HasPrecision(19, 2);
        line.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        line.HasOne<PriceList>().WithMany().HasForeignKey(l => l.PriceListId).OnDelete(DeleteBehavior.Restrict);
        line.HasMany(l => l.Assets).WithOne().HasForeignKey(a => a.OrderLineId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrderLineAssetConfiguration : IEntityTypeConfiguration<OrderLineAsset>
{
    public const int MaxReturnNoteLength = 200;

    public void Configure(EntityTypeBuilder<OrderLineAsset> unit)
    {
        unit.ToTable("OrderLineAssets", table =>
        {
            table.HasCheckConstraint(
                "CK_OrderLineAssets_Return",
                "([ReturnedAt] IS NULL AND [ReturnCondition] IS NULL)"
                + " OR ([ReturnedAt] IS NOT NULL AND [PickedUpAt] IS NOT NULL AND [ReturnedAt] > [PickedUpAt] AND [ReturnCondition] IS NOT NULL)");
            table.HasCheckConstraint("CK_OrderLineAssets_Condition", $"[ReturnCondition] IN ({OrderSql.All<ReturnCondition>()})");
        });
        unit.HasIndex(u => new { u.OrderLineId, u.AssetId }).IsUnique();
        unit.HasIndex(u => u.BookingId).IsUnique();
        unit.HasIndex(u => u.AssetId);
        unit.Property(u => u.ReturnCondition).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        unit.Property(u => u.ReturnNote).HasMaxLength(MaxReturnNoteLength);
        unit.HasOne<Asset>().WithMany().HasForeignKey(u => u.AssetId).OnDelete(DeleteBehavior.Restrict);
        unit.HasOne<Booking>().WithMany().HasForeignKey(u => u.BookingId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderEventConfiguration : IEntityTypeConfiguration<OrderEvent>
{
    public void Configure(EntityTypeBuilder<OrderEvent> orderEvent)
    {
        orderEvent.ToTable("OrderEvents", table =>
        {
            table.HasCheckConstraint("CK_OrderEvents_Type", $"[Type] IN ({OrderSql.All<OrderEventType>()})");
            table.HasCheckConstraint("CK_OrderEvents_Data", "[Data] IS NULL OR ISJSON([Data]) = 1");
        });
        orderEvent.Property(e => e.Type).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        orderEvent.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        orderEvent.Property(e => e.ToStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        orderEvent.HasIndex(e => new { e.OrderId, e.At });
        orderEvent.HasOne<AppUser>().WithMany().HasForeignKey(e => e.By).OnDelete(DeleteBehavior.Restrict);
    }
}
