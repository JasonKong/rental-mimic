using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>The audit log (M10): an entry for each change and sign-in, in the change's transaction, and never changed.</summary>
public sealed class AuditTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Each_change_an_admin_makes_to_a_user_is_recorded_with_what_changed()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var created = await (await admin.SendJsonAsync(HttpMethod.Post, "/api/users", new
        {
            email = "mere@example.test",
            displayName = "Mere Tane",
            role = "Staff",
            password = "Long-enough-1",
            homeBranchId = world.Auckland.Id,
        })).ReadOkJsonAsync<UserResponse>(HttpStatusCode.Created);
        var url = $"/api/users/{created.Id}";
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await admin.SendJsonAsync(
            HttpMethod.Put, url, new { displayName = "Mere Tane-Rua", role = "RegionManager", regionId = world.North.Id }, $"\"{created.Version}\"");
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await admin.SendJsonAsync(HttpMethod.Post, url + "/disable");
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await admin.SendJsonAsync(HttpMethod.Post, url + "/enable");
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await admin.SendJsonAsync(HttpMethod.Post, url + "/password", new { password = "Another-password-2" });

        var log = await ListAsync(admin, $"?userId={created.Id}");

        Assert.Equal(
            [
                (AuditKind.PasswordSet, "Set a new password for Mere Tane-Rua."),
                (AuditKind.UserEnabled, "Enabled Mere Tane-Rua."),
                (AuditKind.UserDisabled, "Disabled Mere Tane-Rua."),
                (AuditKind.UserChanged, "Name: Mere Tane to Mere Tane-Rua. Role: staff to region manager. Home branch: AKL01 to none. Region: none to North."),
                (AuditKind.UserCreated, "Created Mere Tane (mere@example.test) as staff at AKL01."),
            ],
            log.Items.Select(e => (e.Kind, e.Details)));
        Assert.All(log.Items, e => Assert.Equal((world.Admin.Id, "admin", created.Id, "Mere Tane-Rua"), (e.ActorUserId, e.ActorName, e.SubjectUserId, e.SubjectName)));
        Assert.Equal(ApiFactory.StartTime.AddMinutes(4), log.Items[0].At);
    }

    [Fact]
    public async Task A_change_that_fails_or_changes_nothing_leaves_no_entry()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var staffUrl = $"/api/users/{world.AucklandStaff.Id}";

        var taken = await admin.SendJsonAsync(HttpMethod.Post, "/api/users", new
        {
            email = TestData.AucklandStaffEmail,
            displayName = "Again",
            role = "Admin",
            password = "Long-enough-1",
        });
        var stale = await admin.SendJsonAsync(
            HttpMethod.Put, staffUrl, new { displayName = "Sam", role = "Staff", homeBranchId = world.Hamilton.Id }, "\"stale\"");
        var same = await admin.SendJsonAsync(
            HttpMethod.Put,
            staffUrl,
            new { displayName = world.AucklandStaff.DisplayName, role = "Staff", homeBranchId = world.Auckland.Id },
            $"\"{world.AucklandStaff.ConcurrencyStamp}\"");
        var weak = await admin.SendJsonAsync(HttpMethod.Post, staffUrl + "/password", new { password = "short" });
        var self = await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.Admin.Id}/disable");
        var enableActive = await admin.SendJsonAsync(HttpMethod.Post, staffUrl + "/enable");

        Assert.Equal(
            [HttpStatusCode.BadRequest, HttpStatusCode.PreconditionFailed, HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.OK],
            [taken.StatusCode, stale.StatusCode, same.StatusCode, weak.StatusCode, self.StatusCode, enableActive.StatusCode]);
        Assert.Equal([AuditKind.SignedIn], await KindsAsync());
    }

    [Fact]
    public async Task An_entry_is_saved_in_the_transaction_of_its_change()
    {
        var world = await Api.CreateWorldAsync();
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        var user = await users.FindByIdAsync(world.AucklandStaff.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(user);

        // The change saves; writing its entry then fails, so the change must not stay.
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => audit.ChangeAsync(
            () =>
            {
                user.DisplayName = "Renamed";
                return users.UpdateAsync(user);
            },
            () => throw new InvalidOperationException("The entry could not be written."),
            Ct));

        Assert.Equal("The entry could not be written.", failure.Message);
        var name = await Api.QueryAsync(db => db.Users.Where(u => u.Id == world.AucklandStaff.Id).Select(u => u.DisplayName).SingleAsync(Ct));
        Assert.Equal(world.AucklandStaff.DisplayName, name);
        Assert.Empty(await KindsAsync());
    }

    [Fact]
    public async Task Entries_cannot_be_changed_or_removed_through_the_app_or_the_database()
    {
        var world = await Api.CreateWorldAsync();
        using (await SignedInClientAsync(TestData.AdminEmail))
        {
        }

        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entry = await db.Set<AuditEntry>().SingleAsync(Ct);
        db.Entry(entry).Property(e => e.Details).CurrentValue = "Nothing happened.";
        var change = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        db.ChangeTracker.Clear();
        db.Remove(entry);
        var removal = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        db.ChangeTracker.Clear();

        var update = await Assert.ThrowsAsync<SqlException>(
            () => db.Database.ExecuteSqlRawAsync("UPDATE [AuditEntries] SET [Details] = N'Nothing happened.'", Ct));
        var delete = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM [AuditEntries]", Ct));

        Assert.Contains("insert only", change.Message, StringComparison.Ordinal);
        Assert.Contains("insert only", removal.Message, StringComparison.Ordinal);
        Assert.Equal(51000, update.Number);
        Assert.Equal(51000, delete.Number);
        var stored = await Api.QueryAsync(d => d.Set<AuditEntry>().SingleAsync(Ct));
        Assert.Equal((AuditKind.SignedIn, world.Admin.Id), (stored.Kind, stored.SubjectUserId));
    }

    [Fact]
    public async Task Sign_ins_record_the_email_as_typed_and_a_failure_does_not_say_whether_it_is_a_users()
    {
        var world = await Api.CreateWorldAsync();
        using var client = CreateClient();
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await client.PostAsJsonAsync("/api/auth/login", new { email = "AKL.Staff@example.test", password = "Wrong-password-1" }, Ct);
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await client.PostAsJsonAsync("/api/auth/login", new { email = "nobody@example.test", password = "Wrong-password-1" }, Ct);
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await client.PostAsJsonAsync("/api/auth/login", new { email = "AKL.Staff@example.test", password = TestUsers.Password }, Ct);
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await client.PostAsync(new Uri("/api/auth/logout", UriKind.Relative), content: null, Ct);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var log = await ListAsync(admin, "");

        Assert.Equal(
            [
                (AuditKind.SignedIn, world.Admin.Id, world.Admin.Id, TestData.AdminEmail, "Signed in with a password."),
                (AuditKind.SignedOut, world.AucklandStaff.Id, world.AucklandStaff.Id, null, "Signed out."),
                (AuditKind.SignedIn, world.AucklandStaff.Id, world.AucklandStaff.Id, "AKL.Staff@example.test", "Signed in with a password."),
                (AuditKind.SignInFailed, (int?)null, (int?)null, "nobody@example.test", "Sign-in failed."),
                (AuditKind.SignInFailed, (int?)null, (int?)null, "AKL.Staff@example.test", "Sign-in failed."),
            ],
            log.Items.Select(e => (e.Kind, e.ActorUserId, e.SubjectUserId, e.Email, e.Details)));
    }

    [Fact]
    public async Task A_users_own_password_and_two_factor_changes_and_sign_ins_are_recorded()
    {
        var world = await Api.CreateWorldAsync();
        using var owner = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await owner.SendJsonAsync(HttpMethod.Put, "/api/auth/password", new { currentPassword = TestUsers.Password, newPassword = "Another-password-2" });
        var key = await (await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) });
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/recovery-codes");
        using var other = CreateClient();
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await other.PostAsJsonAsync("/api/auth/login", new { email = TestData.AucklandStaffEmail, password = "Another-password-2" }, Ct);
        await other.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.WrongCode(key.SharedKey) });
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await other.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key.SharedKey) });
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        await owner.SendJsonAsync(HttpMethod.Delete, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) });
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var log = await ListAsync(admin, $"?userId={world.AucklandStaff.Id}");

        Assert.Equal(
            [
                (AuditKind.TwoFactorDisabled, "Turned off two-factor sign-in."),
                (AuditKind.SignedIn, "Signed in with a password and a code from the app."),
                (AuditKind.RecoveryCodesRenewed, "Got new recovery codes."),
                (AuditKind.TwoFactorEnabled, "Turned on two-factor sign-in."),
                (AuditKind.PasswordChanged, "Changed their own password."),
                (AuditKind.SignedIn, "Signed in with a password."),
            ],
            log.Items.Select(e => (e.Kind, e.Details)));
        Assert.All(log.Items, e => Assert.Equal((world.AucklandStaff.Id, world.AucklandStaff.Id), (e.ActorUserId, e.SubjectUserId)));
        var failed = Assert.Single((await ListAsync(admin, "?kind=SignInFailed")).Items);
        Assert.Equal((null, TestData.AucklandStaffEmail, "Sign-in failed at the code from the app."), (failed.SubjectUserId, failed.Email, failed.Details));
    }

    [Fact]
    public async Task An_admins_two_factor_reset_is_recorded()
    {
        var world = await Api.CreateWorldAsync();
        using var owner = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var key = await (await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) });
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        Api.Time.Advance(TimeSpan.FromMinutes(1));

        await admin.SendJsonAsync(HttpMethod.Delete, $"/api/users/{world.AucklandStaff.Id}/two-factor");
        var entry = Assert.Single((await ListAsync(admin, "?kind=TwoFactorReset")).Items);

        Assert.Equal(
            (world.Admin.Id, world.AucklandStaff.Id, "Turned off two-factor sign-in for akl.staff."),
            (entry.ActorUserId, entry.SubjectUserId, entry.Details));
    }

    [Fact]
    public async Task The_log_is_newest_first_and_filters_by_user_kind_and_time()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        Api.Time.Advance(TimeSpan.FromHours(1));
        await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AucklandStaff.Id}/disable");
        Api.Time.Advance(TimeSpan.FromHours(1));
        await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.NorthManager.Id}/disable");
        Api.Time.Advance(TimeSpan.FromHours(1));
        await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AucklandStaff.Id}/enable");
        var start = ApiFactory.StartTime;

        var all = await ListAsync(admin, "");
        var staff = await ListAsync(admin, $"?userId={world.AucklandStaff.Id}");
        var disabled = await ListAsync(admin, "?kind=UserDisabled");
        var window = await ListAsync(admin, $"?from={Uri.EscapeDataString(start.AddHours(1).ToString("O"))}&to={Uri.EscapeDataString(start.AddHours(2).ToString("O"))}");
        var paged = await ListAsync(admin, "?pageSize=2&page=2");

        Assert.Equal([AuditKind.UserEnabled, AuditKind.UserDisabled, AuditKind.UserDisabled, AuditKind.SignedIn], all.Items.Select(e => e.Kind));
        Assert.Equal([AuditKind.UserEnabled, AuditKind.UserDisabled], staff.Items.Select(e => e.Kind));
        Assert.Equal([world.NorthManager.Id, world.AucklandStaff.Id], disabled.Items.Select(e => e.SubjectUserId));
        Assert.Equal(world.AucklandStaff.Id, Assert.Single(window.Items).SubjectUserId);
        Assert.Equal(4, paged.Total);
        Assert.Equal([AuditKind.UserDisabled, AuditKind.SignedIn], paged.Items.Select(e => e.Kind));
    }

    private static async Task<PagedResult<AuditEntryResponse>> ListAsync(HttpClient admin, string query) =>
        await (await admin.SendJsonAsync(HttpMethod.Get, "/api/audit" + query)).ReadOkJsonAsync<PagedResult<AuditEntryResponse>>();

    private Task<List<AuditKind>> KindsAsync() =>
        Api.QueryAsync(db => db.Set<AuditEntry>().OrderBy(e => e.Id).Select(e => e.Kind).ToListAsync(Ct));
}
