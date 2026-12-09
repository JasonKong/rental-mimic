using System.Net;
using System.Net.Sockets;
using System.Text;
using MimeKit;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// Just enough of an SMTP server on a loopback port for the real transport to talk to: it accepts
/// every email, or refuses every recipient, and keeps what it was sent. It offers no extensions,
/// so the client sends plain text without TLS, as it would to Mailpit; with <see cref="RequireLogin"/>
/// it offers AUTH PLAIN and wants it.
/// </summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly Lock _lock = new();
    private readonly List<(string From, List<string> To, MimeMessage Message)> _received = [];

    public FakeSmtpServer()
    {
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Answers every RCPT with 550, a refusal the sender sees as a failed send.</summary>
    public bool RefuseRecipients { get; set; }

    public IReadOnlyList<(string From, List<string> To, MimeMessage Message)> Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>When set, the server wants this login (AUTH PLAIN) before it takes a MAIL command.</summary>
    public (string User, string Password)? RequireLogin { get; set; }

    /// <summary>A port nothing listens on: one the system gave out and that was closed again.</summary>
    public static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var connection = client;
        await using var stream = client.GetStream();
        // Latin-1 maps each byte to one char and back, so the message's bytes survive the reading.
        using var reader = new StreamReader(stream, Encoding.Latin1);
        await using var writer = new StreamWriter(stream, Encoding.Latin1) { NewLine = "\r\n", AutoFlush = true };
        string from = string.Empty;
        var to = new List<string>();
        var loggedIn = false;
        try
        {
            await writer.WriteLineAsync("220 smtp.test fake");
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                var command = line.Split(' ', 2)[0].ToUpperInvariant();
                switch (command)
                {
                    case "EHLO" when RequireLogin is not null:
                        await writer.WriteLineAsync("250-smtp.test");
                        await writer.WriteLineAsync("250 AUTH PLAIN");
                        break;
                    case "EHLO" or "HELO":
                        await writer.WriteLineAsync("250 smtp.test");
                        break;
                    case "AUTH" when RequireLogin is { } login:
                        var parts = line.Split(' ', 3);
                        var initial = parts.Length == 3 ? parts[2] : null;
                        if (initial is null)
                        {
                            await writer.WriteLineAsync("334 ");
                            initial = await reader.ReadLineAsync(_stop.Token) ?? string.Empty;
                        }

                        var credentials = Encoding.UTF8.GetString(Convert.FromBase64String(initial));
                        loggedIn = credentials == $"\0{login.User}\0{login.Password}";
                        await writer.WriteLineAsync(loggedIn ? "235 Welcome" : "535 Wrong login");
                        break;
                    case "MAIL" when RequireLogin is not null && !loggedIn:
                        await writer.WriteLineAsync("530 Log in first");
                        break;
                    case "MAIL":
                        from = line;
                        to.Clear();
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "RCPT" when RefuseRecipients:
                        await writer.WriteLineAsync("550 No such mailbox here");
                        break;
                    case "RCPT":
                        to.Add(line);
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 Go ahead");
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync(_stop.Token) is { } dataLine && dataLine != ".")
                        {
                            data.Append(dataLine.StartsWith("..", StringComparison.Ordinal) ? dataLine[1..] : dataLine).Append("\r\n");
                        }

                        using (var message = new MemoryStream(Encoding.Latin1.GetBytes(data.ToString())))
                        {
                            var parsed = await MimeMessage.LoadAsync(message, _stop.Token);
                            lock (_lock)
                            {
                                _received.Add((from, [.. to], parsed));
                            }
                        }

                        await writer.WriteLineAsync("250 Queued");
                        break;
                    case "RSET" or "NOOP":
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 Bye");
                        return;
                    default:
                        await writer.WriteLineAsync("500 Unknown command");
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
    }
}
