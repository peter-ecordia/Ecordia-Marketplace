using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

public sealed class MessagingOptions
{
    /// <summary>Reply by email: alert emails are sent with reply-to r-{token}@ this domain (SendGrid Inbound Parse posts replies to /email/inbound).</summary>
    public string? ReplyDomain { get; set; }
    /// <summary>The secret Inbound Parse puts in its address (/email/inbound?key=…), so nobody else can post replies.</summary>
    public string? InboundKey { get; set; }
    /// <summary>A ClamAV daemon (clamd) for scanning attachments, host:port. Without one only the basic checks run.</summary>
    public string? ClamAvHost { get; set; }
    /// <summary>Browser push (VAPID): base64url keys and a contact. Development copies make their own.</summary>
    public string? PushPublicKey { get; set; }
    public string? PushPrivateKey { get; set; }
    public string PushSubject { get; set; } = "mailto:support@ecordia.co.uk";
}

// ---------------------------------------------------------------------------------------------------------------
// Virus scanning (11.4: attachments are scanned before delivery)
// ---------------------------------------------------------------------------------------------------------------

public sealed record ScanResult(bool Clean, string Status, string? Problem = null);

public interface IVirusScanner
{
    Task<ScanResult> ScanAsync(byte[] bytes, CancellationToken ct);
}

/// <summary>
/// Scans with ClamAV (clamd's INSTREAM command) when Messaging:ClamAvHost is set; otherwise only the basic checks
/// run (the EICAR test file is refused, and the file type is checked by Files.Store), and the attachment is marked
/// "basic_check" so Ecordia can see none was virus-scanned.
/// </summary>
public sealed class VirusScanner(IOptions<MessagingOptions> options, ILogger<VirusScanner> log) : IVirusScanner
{
    private static readonly byte[] Eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!"u8.ToArray();

    public async Task<ScanResult> ScanAsync(byte[] bytes, CancellationToken ct)
    {
        if (bytes.AsSpan().IndexOf(Eicar) >= 0) return new ScanResult(false, "infected", "That file didn't pass the virus check, so it wasn't sent.");
        if (options.Value.ClamAvHost is not { Length: > 0 } host) return new ScanResult(true, "basic_check");
        try
        {
            var parts = host.Split(':');
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(parts[0], parts.Length > 1 ? int.Parse(parts[1]) : 3310, ct);
            await using var s = tcp.GetStream();
            await s.WriteAsync("zINSTREAM\0"u8.ToArray(), ct);
            var len = new byte[4];
            for (var i = 0; i < bytes.Length; i += 8192)
            {
                var n = Math.Min(8192, bytes.Length - i);
                BinaryPrimitives.WriteInt32BigEndian(len, n);
                await s.WriteAsync(len, ct);
                await s.WriteAsync(bytes.AsMemory(i, n), ct);
            }
            BinaryPrimitives.WriteInt32BigEndian(len, 0);
            await s.WriteAsync(len, ct);
            var buf = new byte[512];
            var read = await s.ReadAsync(buf, ct);
            var answer = Encoding.ASCII.GetString(buf, 0, read).TrimEnd('\0', '\n');
            return answer.EndsWith("OK") ? new ScanResult(true, "clean")
                : new ScanResult(false, "infected", "That file didn't pass the virus check, so it wasn't sent.");
        }
        catch (Exception e) when (e is SocketException or IOException or FormatException)
        {
            log.LogError(e, "Virus scanner not reachable");
            return new ScanResult(false, "error", "Attachments can't be checked for viruses at the moment, so the file wasn't sent. Try again later, or send the message without it.");
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Browser push (11.5): Web Push with VAPID (RFC 8291 aes128gcm, RFC 8292), no third-party package
// ---------------------------------------------------------------------------------------------------------------

public sealed record PushMessage(string Title, string Body, string Url);

public interface IPushSender
{
    string? PublicKey { get; }
    /// <summary>Sends to one subscription; false when the browser has gone (the subscription should be removed).</summary>
    Task<bool> SendAsync(PushSubscriptionRow to, PushMessage message, CancellationToken ct);
}

public sealed class VapidKeys
{
    public required string PublicKey { get; init; }
    public required string PrivateKey { get; init; }

    public static VapidKeys Create()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(true);
        return new VapidKeys { PublicKey = B64.Url([0x04, .. p.Q.X!, .. p.Q.Y!]), PrivateKey = B64.Url(p.D!) };
    }

    /// <summary>The configured keys, or (development only) a pair kept in the settings table so subscriptions survive a restart.</summary>
    public static async Task<VapidKeys?> LoadAsync(AssessDb db, MessagingOptions o, bool development, CancellationToken ct)
    {
        if (o.PushPublicKey is { Length: > 0 } pub && o.PushPrivateKey is { Length: > 0 } priv) return new VapidKeys { PublicKey = pub, PrivateKey = priv };
        if (!development) return null;
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == "push.dev_vapid", ct);
        if (row is not null && JsonSerializer.Deserialize<string[]>(row.Value) is [var a, var b]) return new VapidKeys { PublicKey = a, PrivateKey = b };
        var keys = Create();
        db.Settings.Add(new Setting { Key = "push.dev_vapid", Value = JsonSerializer.Serialize(new[] { keys.PublicKey, keys.PrivateKey }), UpdatedUtc = DateTime.UtcNow, UpdatedBy = "development" });
        await db.SaveChangesAsync(ct);
        return keys;
    }
}

public static class B64
{
    public static string Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromUrl(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
    }
}

/// <summary>Encrypts and sends one push message (RFC 8291) with a VAPID token (RFC 8292).</summary>
public sealed class WebPushSender(HttpClient http, VapidKeys keys, string subject) : IPushSender
{
    public string? PublicKey => keys.PublicKey;

    public async Task<bool> SendAsync(PushSubscriptionRow to, PushMessage message, CancellationToken ct)
    {
        var body = Encrypt(JsonSerializer.SerializeToUtf8Bytes(new { title = message.Title, body = message.Body, url = message.Url }), B64.FromUrl(to.P256dh), B64.FromUrl(to.Auth));
        using var req = new HttpRequestMessage(HttpMethod.Post, to.Endpoint) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new("application/octet-stream");
        req.Content.Headers.ContentEncoding.Add("aes128gcm");
        req.Headers.Add("TTL", "86400");
        req.Headers.Add("Urgency", "normal");
        req.Headers.TryAddWithoutValidation("Authorization", $"vapid t={Token(new Uri(to.Endpoint))}, k={keys.PublicKey}");
        using var res = await http.SendAsync(req, ct);
        if ((int)res.StatusCode is 404 or 410) return false;
        res.EnsureSuccessStatusCode();
        return true;
    }

    private string Token(Uri endpoint)
    {
        var header = B64.Url("""{"typ":"JWT","alg":"ES256"}"""u8.ToArray());
        var claims = B64.Url(JsonSerializer.SerializeToUtf8Bytes(new { aud = endpoint.GetLeftPart(UriPartial.Authority), exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(), sub = subject }));
        var pub = B64.FromUrl(keys.PublicKey);
        using var ec = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, D = B64.FromUrl(keys.PrivateKey),
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
        });
        var sig = ec.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{header}.{claims}.{B64.Url(sig)}";
    }

    /// <summary>RFC 8291: one aes128gcm record, the sender's public key in the header.</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] uaPublic, byte[] authSecret)
    {
        using var server = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sp = server.ExportParameters(false);
        byte[] asPublic = [0x04, .. sp.Q.X!, .. sp.Q.Y!];
        using var ua = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] } });
        var shared = server.DeriveRawSecretAgreement(ua.PublicKey);

        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, shared, authSecret);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic];
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);
        var salt = RandomNumberGenerator.GetBytes(16);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        byte[] padded = [.. plaintext, 0x02];
        var cipher = new byte[padded.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Encrypt(nonce, padded, cipher, tag);

        var rs = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(rs, 4096);
        return [.. salt, .. rs, (byte)asPublic.Length, .. asPublic, .. cipher, .. tag];
    }
}

/// <summary>Development copies with no push keys configured for sending: each push is written to dev-emails/push as JSON.</summary>
public sealed class DevPushSender(VapidKeys? keys, IOptions<EmailOptions> email, ILogger<DevPushSender> log) : IPushSender
{
    public string? PublicKey => keys?.PublicKey;

    public async Task<bool> SendAsync(PushSubscriptionRow to, PushMessage message, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetFullPath(email.Value.DevFolder ?? "dev-emails"), "push");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{to.AccountId:N}.json"),
            JsonSerializer.Serialize(new { account = to.AccountId, message.Title, message.Body, message.Url }), ct);
        log.LogInformation("Push to {Account}: {Title}", to.AccountId, message.Title);
        return true;
    }
}
