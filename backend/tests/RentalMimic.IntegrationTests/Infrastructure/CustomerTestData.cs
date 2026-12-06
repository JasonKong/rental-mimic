using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>Customers written straight to the database.</summary>
public static class CustomerTestData
{
    public static async Task<Customer> CreateWalkInAsync(this ApiFactory api, string name, string phone = "021 555 0100", bool isActive = true)
    {
        var customer = new Customer { Name = name, Type = CustomerType.WalkIn, Phone = phone, IsActive = isActive };
        await api.SaveAsync(customer);
        return customer;
    }

    public static async Task<Customer> CreateAccountAsync(
        this ApiFactory api, string name, string email, decimal discountPercent = 0, string? phone = null, bool isActive = true)
    {
        var customer = new Customer
        {
            Name = name,
            Type = CustomerType.Account,
            Email = email,
            Phone = phone,
            DiscountPercent = discountPercent,
            IsActive = isActive,
        };
        await api.SaveAsync(customer);
        return customer;
    }
}
