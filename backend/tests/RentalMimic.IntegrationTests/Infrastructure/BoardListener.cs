using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using RentalMimic.Api.Modules.LiveBoard;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// A browser with branch boards open: a SignalR client of the board hub, signed in as one user,
/// over long polling through the test server, that keeps the branches the hub names in order.
/// </summary>
public sealed class BoardListener : IAsyncDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly Channel<int> _changes = Channel.CreateUnbounded<int>();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private BoardListener(HubConnection connection)
    {
        Connection = connection;
        connection.On<int>(nameof(IBoardClient.BoardChanged), branchId => _changes.Writer.TryWrite(branchId));
        connection.Closed += _ =>
        {
            _closed.TrySetResult();
            return Task.CompletedTask;
        };
    }

    public HubConnection Connection { get; }

    /// <summary>Connects as <paramref name="email"/>, who signs in with the test password, or as nobody.</summary>
    public static async Task<BoardListener> ConnectAsync(ApiFactory api, string? email, CancellationToken ct)
    {
        var cookie = email is null ? null : await SignInAsync(api, email, ct);
        var listener = new BoardListener(new HubConnectionBuilder()
            .WithUrl(new Uri("https://localhost" + BoardHub.Path), HttpTransportType.LongPolling, options =>
            {
                options.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                if (cookie is not null)
                {
                    options.Headers["Cookie"] = cookie;
                }
            })
            .Build());
        try
        {
            await listener.Connection.StartAsync(ct);
            return listener;
        }
        catch
        {
            await listener.DisposeAsync();
            throw;
        }
    }

    public Task JoinAsync(int branchId, CancellationToken ct) =>
        Connection.InvokeAsync(nameof(BoardHub.JoinBoard), branchId, ct);

    public Task LeaveAsync(int branchId, CancellationToken ct) =>
        Connection.InvokeAsync(nameof(BoardHub.LeaveBoard), branchId, ct);

    /// <summary>The next branch the hub names, within five seconds.</summary>
    public async Task<int> NextAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Wait);
        return await _changes.Reader.ReadAsync(timeout.Token);
    }

    /// <summary>The branches named by the next message and by any that follow within a moment, each once.</summary>
    public async Task<int[]> ChangesAsync(CancellationToken ct)
    {
        var first = await NextAsync(ct);
        return [.. new[] { first }.Concat(await UnreadAsync(ct)).Distinct()];
    }

    /// <summary>
    /// The branches named so far that no test has read, after a moment for any message still on its
    /// way. A test that expects none checks this; one that can, checks the order of messages instead.
    /// </summary>
    public async Task<int[]> UnreadAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
        var unread = new List<int>();
        while (_changes.Reader.TryRead(out var branchId))
        {
            unread.Add(branchId);
        }

        return [.. unread];
    }

    /// <summary>Waits up to five seconds for the server to close the connection.</summary>
    public Task ClosedAsync(CancellationToken ct) => _closed.Task.WaitAsync(Wait, ct);

    public ValueTask DisposeAsync() => Connection.DisposeAsync();

    private static async Task<string> SignInAsync(ApiFactory api, string email, CancellationToken ct)
    {
        using var client = api.Server.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestUsers.Password }, ct);
        response.EnsureSuccessStatusCode();
        return string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';', 2)[0]));
    }
}
