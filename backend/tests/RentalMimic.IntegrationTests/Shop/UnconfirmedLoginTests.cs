using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>The design's M22 cleanup of logins whose email was never confirmed.</summary>
public sealed class UnconfirmedLoginTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Never = "never@example.test";

    private async Task<int> RunAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await UnconfirmedLogins.DeleteAsync(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<AuditLog>(),
            Api.Time.GetUtcNow(),
            Ct);
    }

    private Task<bool> ExistsAsync(string email) => Api.QueryAsync(db => db.Users.AnyAsync(u => u.Email == email, Ct));

    [Fact]
    public async Task A_login_is_deleted_seven_days_after_registering_and_a_confirmed_one_is_kept()
    {
        await Api.CreateCustomerLoginAsync("kept@harbour.example", Account.Id);
        using var visitor = Api.CreateShopClient();
        using var registered = await SendAsync(
            visitor, HttpMethod.Post, "/api/shop/auth/register", new { name = "Never", email = Never, phone = (string?)null, password = TestUsers.Password });
        Assert.True(registered.IsSuccessStatusCode, await registered.Content.ReadAsStringAsync(Ct));

        Api.Time.Advance(UnconfirmedLogins.Lifetime - TimeSpan.FromMinutes(1));
        Assert.Equal(0, await RunAsync());
        Api.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, await RunAsync());
        Assert.False(await ExistsAsync(Never));
        Assert.True(await ExistsAsync("kept@harbour.example"));
        Assert.Equal(0, await RunAsync());
        var entry = await Api.QueryAsync(db => db.Set<AuditEntry>().SingleAsync(e => e.Kind == AuditKind.UnconfirmedLoginDeleted, Ct));
        Assert.Null(entry.Email);
    }
}
