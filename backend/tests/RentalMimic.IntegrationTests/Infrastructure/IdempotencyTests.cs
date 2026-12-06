using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The <c>Idempotency-Key</c> filter, run against the test database with a request built by hand
/// and an endpoint that only counts its runs. The hold endpoints test it again through HTTP.
/// </summary>
public sealed class IdempotencyTests(ApiFactory api) : ApiTest(api)
{
    public sealed record Thing(string Name, int Count);

    private sealed record Sent(int Status, string? ContentType, string Body, bool Replayed)
    {
        public string? Code => JsonDocument.Parse(Body).RootElement.GetProperty(ApiProblem.CodeKey).GetString();
    }

    private static readonly Thing Ladder = new("Ladder", 2);

    private int _runs;
    private int _userId;
    private int _otherUserId;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = (await Api.CreateUserAsync("one@example.test", UserRole.Admin)).Id;
        _otherUserId = (await Api.CreateUserAsync("two@example.test", UserRole.Admin)).Id;
    }

    [Fact]
    public async Task Without_a_key_the_request_runs_every_time()
    {
        await SendAsync(null, Ladder);
        var second = await SendAsync(null, Ladder);

        Assert.Equal((2, StatusCodes.Status201Created, false), (_runs, second.Status, second.Replayed));
        Assert.Equal(0, await RecordCountAsync());
    }

    [Fact]
    public async Task A_repeat_with_the_same_key_gets_the_first_answer_without_running_again()
    {
        var first = await SendAsync("key-1", Ladder);
        var second = await SendAsync("key-1", Ladder);

        Assert.Equal(1, _runs);
        Assert.Equal(first with { Replayed = true }, second);
        Assert.Equal(StatusCodes.Status201Created, second.Status);
        Assert.StartsWith("application/json", second.ContentType, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"Ladder\"", second.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_error_is_kept_and_sent_again_like_any_other_answer()
    {
        IResult Refuse(Thing _) => ApiProblem.Conflict(ErrorCodes.Conflict, "Taken.");

        var first = await SendAsync("key-1", Ladder, Refuse);
        var second = await SendAsync("key-1", Ladder, Refuse);

        Assert.Equal((1, StatusCodes.Status409Conflict, true), (_runs, second.Status, second.Replayed));
        Assert.Equal(first.Body, second.Body);
    }

    [Fact]
    public async Task The_same_key_with_a_different_request_is_refused()
    {
        await SendAsync("key-1", Ladder);

        var otherBody = await SendAsync("key-1", Ladder with { Count = 3 });
        var otherPath = await SendAsync("key-1", Ladder, path: "/api/other-things");

        Assert.Equal(1, _runs);
        Assert.Equal(
            [(422, ErrorCodes.IdempotencyKeyReused), (422, ErrorCodes.IdempotencyKeyReused)],
            new[] { otherBody, otherPath }.Select(s => (s.Status, s.Code)));
    }

    [Fact]
    public async Task Keys_belong_to_their_user()
    {
        await SendAsync("key-1", Ladder);
        var other = await SendAsync("key-1", Ladder, userId: _otherUserId);

        Assert.Equal((2, false), (_runs, other.Replayed));
    }

    public static TheoryData<string[]> BadKeys() => new()
    {
        new[] { string.Empty },
        new[] { "has space" },
        new[] { new string('k', 101) },
        new[] { "clé" },
        new[] { "key-1", "key-2" },
    };

    [Theory]
    [MemberData(nameof(BadKeys))]
    public async Task A_key_that_is_not_1_to_100_visible_ascii_characters_is_a_bad_request(string[] keys)
    {
        var sent = await SendCoreAsync(keys, Ladder);

        Assert.Equal((0, StatusCodes.Status400BadRequest, ErrorCodes.BadRequest), (_runs, sent.Status, sent.Code));
    }

    [Fact]
    public async Task A_key_of_100_characters_is_accepted()
    {
        var sent = await SendAsync(new string('k', 100), Ladder);

        Assert.Equal((1, StatusCodes.Status201Created), (_runs, sent.Status));
    }

    [Fact]
    public async Task A_repeat_while_the_first_is_still_running_is_told_to_wait()
    {
        Sent? repeat = null;

        await SendCoreAsync(["key-1"], Ladder, async thing =>
        {
            repeat = await SendAsync("key-1", Ladder);
            return Created(thing);
        });

        Assert.Equal((StatusCodes.Status409Conflict, ErrorCodes.Conflict), (repeat!.Status, repeat.Code));
        Assert.Equal(1, _runs);
    }

    [Fact]
    public async Task A_request_that_throws_does_not_use_up_its_key()
    {
        static IResult Fail(Thing _) => throw new InvalidOperationException("Broken.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync("key-1", Ladder, Fail));
        var retry = await SendAsync("key-1", Ladder);

        Assert.Equal((2, StatusCodes.Status201Created, false), (_runs, retry.Status, retry.Replayed));
    }

    [Fact]
    public async Task A_server_error_is_not_kept()
    {
        var failed = await SendAsync("key-1", Ladder, _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        var retry = await SendAsync("key-1", Ladder);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failed.Status);
        Assert.Equal((2, StatusCodes.Status201Created, false), (_runs, retry.Status, retry.Replayed));
    }

    [Fact]
    public async Task A_key_is_kept_for_24_hours_and_then_can_be_used_again()
    {
        await SendAsync("key-1", Ladder);

        Api.Time.Advance(IdempotencyStore.Lifetime - TimeSpan.FromSeconds(1));
        var stillKept = await SendAsync("key-1", Ladder with { Count = 3 });
        Api.Time.Advance(TimeSpan.FromSeconds(1));
        var reused = await SendAsync("key-1", Ladder with { Count = 3 });

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, stillKept.Status);
        Assert.Equal((2, StatusCodes.Status201Created), (_runs, reused.Status));
    }

    [Fact]
    public async Task The_cleanup_removes_the_keys_older_than_24_hours()
    {
        await SendAsync("old-1", Ladder);
        await SendAsync("old-2", Ladder);
        Api.Time.Advance(TimeSpan.FromHours(23));
        await SendAsync("new", Ladder);
        Api.Time.Advance(TimeSpan.FromHours(1));

        var removed = await WithStoreAsync(store => store.RemoveExpiredAsync(Ct));

        Assert.Equal(2, removed);
        Assert.Equal(["new"], await Api.QueryAsync(db => db.Set<IdempotencyRecord>().Select(r => r.Key).ToListAsync(Ct)));
    }

    [Fact]
    public async Task A_key_left_in_progress_by_a_request_that_died_can_be_claimed_after_a_minute()
    {
        var hash = new byte[32];

        var first = await WithStoreAsync(store => store.ClaimAsync(_userId, "key-1", hash, Ct));
        Api.Time.Advance(IdempotencyStore.AbandonedAfter - TimeSpan.FromSeconds(1));
        var waiting = await WithStoreAsync(store => store.ClaimAsync(_userId, "key-1", hash, Ct));
        Api.Time.Advance(TimeSpan.FromSeconds(1));
        var again = await WithStoreAsync(store => store.ClaimAsync(_userId, "key-1", hash, Ct));

        Assert.IsType<IdempotencyClaim.Claimed>(first);
        Assert.IsType<IdempotencyClaim.InProgress>(waiting);
        Assert.IsType<IdempotencyClaim.Claimed>(again);
    }

    [Fact]
    public async Task Of_requests_that_arrive_together_with_one_key_only_one_claims_it()
    {
        var hash = new byte[32];

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            WithStoreAsync(store => store.ClaimAsync(_userId, "key-1", hash, Ct))));

        Assert.Single(claims.OfType<IdempotencyClaim.Claimed>());
        Assert.All(claims.Where(c => c is not IdempotencyClaim.Claimed), c => Assert.IsType<IdempotencyClaim.InProgress>(c));
    }

    private static IResult Created(Thing thing) => TypedResults.Created((string?)null, new { id = 7, thing.Name });

    private Task<Sent> SendAsync(string? key, Thing body, Func<Thing, IResult>? answer = null, string path = "/api/things", int? userId = null) =>
        SendCoreAsync(key is null ? [] : [key], body, thing => Task.FromResult((answer ?? Created)(thing)), path, userId);

    /// <summary>Runs the filter the way the endpoint pipeline does, then writes its result.</summary>
    private async Task<Sent> SendCoreAsync(
        string[] keys, Thing body, Func<Thing, Task<IResult>>? answer = null, string path = "/api/things", int? userId = null)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = path;
        if (keys.Length > 0)
        {
            http.Request.Headers[IdempotencyKeys.HeaderName] = keys;
        }

        var id = (userId ?? _userId).ToString(CultureInfo.InvariantCulture);
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "Test"));
        using var responseBody = new MemoryStream();
        http.Response.Body = responseBody;

        var filter = ActivatorUtilities.CreateInstance<IdempotencyFilter<Thing>>(scope.ServiceProvider);
        var result = await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http, body),
            async context =>
            {
                _runs++;
                var thing = (Thing)context.Arguments[0]!;
                return answer is null ? Created(thing) : await answer(thing);
            });
        await ((IResult)result!).ExecuteAsync(http);

        return new Sent(
            http.Response.StatusCode,
            http.Response.ContentType,
            Encoding.UTF8.GetString(responseBody.ToArray()),
            http.Response.Headers[IdempotencyKeys.ReplayedHeaderName] == "true");
    }

    private async Task<T> WithStoreAsync<T>(Func<IdempotencyStore, Task<T>> use)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<IdempotencyStore>());
    }

    private Task<int> RecordCountAsync() => Api.QueryAsync(db => db.Set<IdempotencyRecord>().CountAsync(Ct));
}
