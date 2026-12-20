using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WinUIMail.Core.Tests.Fakes;

/// <summary>Minimal ESMTP server on loopback that records what it receives. AUTH PLAIN/LOGIN, plus XOAUTH2 when asked.</summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Task _loop;

    public sealed record Received(string? AuthUser, string? AuthPassword, string MailFrom, List<string> RcptTo, string Data);

    public FakeSmtpServer(bool requireAuth = true, bool offerOAuth = false)
    {
        RequireAuth = requireAuth;
        OfferOAuth = offerOAuth;
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public bool RequireAuth { get; }
    public bool OfferOAuth { get; }
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public List<Received> Messages { get; } = [];

    private async Task AcceptAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.UTF8);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 fake.smtp ESMTP ready");

            string? user = null, pass = null, from = null;
            var rcpt = new List<string>();
            while (await reader.ReadLineAsync() is { } line)
            {
                var upper = line.ToUpperInvariant();
                if (upper.StartsWith("EHLO"))
                {
                    await writer.WriteLineAsync("250-fake.smtp");
                    if (RequireAuth) await writer.WriteLineAsync(OfferOAuth ? "250-AUTH XOAUTH2" : "250-AUTH PLAIN LOGIN");
                    await writer.WriteLineAsync("250 8BITMIME");
                }
                else if (upper.StartsWith("AUTH PLAIN"))
                {
                    var payload = line.Length > 11 ? line[11..] : await Challenge(writer, reader, "");
                    var parts = Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Split('\0');
                    (user, pass) = (parts[1], parts[2]);
                    await writer.WriteLineAsync("235 2.7.0 Authentication successful");
                }
                else if (upper.StartsWith("AUTH XOAUTH2 "))
                {
                    // user=<user>^Aauth=Bearer <token>^A^A; recorded as AuthUser and AuthPassword = "Bearer <token>".
                    var fields = Encoding.UTF8.GetString(Convert.FromBase64String(line[13..])).Split('\u0001');
                    (user, pass) = (fields[0]["user=".Length..], fields[1]["auth=".Length..]);
                    await writer.WriteLineAsync("235 2.7.0 Authentication successful");
                }
                else if (upper.StartsWith("AUTH LOGIN"))
                {
                    user = Decode(await Challenge(writer, reader, "VXNlcm5hbWU6"));
                    pass = Decode(await Challenge(writer, reader, "UGFzc3dvcmQ6"));
                    await writer.WriteLineAsync("235 2.7.0 Authentication successful");
                }
                else if (upper.StartsWith("MAIL FROM:"))
                {
                    from = Addr(line);
                    rcpt.Clear();
                    await writer.WriteLineAsync("250 2.1.0 OK");
                }
                else if (upper.StartsWith("RCPT TO:"))
                {
                    rcpt.Add(Addr(line));
                    await writer.WriteLineAsync("250 2.1.5 OK");
                }
                else if (upper == "DATA")
                {
                    await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } d && d != ".")
                        data.Append(d.StartsWith("..") ? d[1..] : d).Append("\r\n");
                    lock (Messages) Messages.Add(new Received(user, pass, from!, [.. rcpt], data.ToString()));
                    await writer.WriteLineAsync("250 2.0.0 Queued");
                }
                else if (upper == "QUIT")
                {
                    await writer.WriteLineAsync("221 2.0.0 Bye");
                    break;
                }
                else
                {
                    await writer.WriteLineAsync("250 OK");
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
    }

    private static async Task<string> Challenge(StreamWriter w, StreamReader r, string prompt)
    {
        await w.WriteLineAsync($"334 {prompt}");
        return await r.ReadLineAsync() ?? "";
    }

    private static string Decode(string b64) => Encoding.UTF8.GetString(Convert.FromBase64String(b64));
    private static string Addr(string line) => line[(line.IndexOf('<') + 1)..line.IndexOf('>')];

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _loop;
    }
}
