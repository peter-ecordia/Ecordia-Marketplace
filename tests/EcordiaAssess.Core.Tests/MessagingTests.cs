using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using EcordiaAssess.Core;
using EcordiaAssess.Data;

namespace EcordiaAssess.Core.Tests;

/// <summary>Messaging rules (build plan section 11), in the order the plan gives them.</summary>
public class MessagingTests
{
    // 2 Dec 2026 is a Wednesday; UK is on GMT in December, so UTC = UK time.
    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void Edits_are_allowed_only_within_the_window()
    {
        var sent = Utc(2, 10);
        Assert.True(MessageRules.CanEdit(sent, sent.AddMinutes(5), 5));
        Assert.False(MessageRules.CanEdit(sent, sent.AddMinutes(5).AddSeconds(1), 5));
        Assert.False(MessageRules.CanEdit(sent, sent.AddSeconds(1), 0));
    }

    [Theory]
    [InlineData("Her ULN is 1234567890, can you check?", true)]
    [InlineData("Learner Jane Smith is ready", true)]
    [InlineData("our apprentice called Tom needs an observation", true)]
    [InlineData("Ring me on 0113 496 0000", false)]          // phone numbers start with 0: not a ULN
    [InlineData("Three learners are ready for observation", false)]
    [InlineData("Candidate: Priya Shah has finished unit 4", true)]
    [InlineData("", false)]
    public void Learner_data_reminder(string text, bool expected) => Assert.Equal(expected, MessageRules.LooksLikeLearnerData(text));

    [Fact]
    public void Known_learner_references_from_the_pairs_bookings_count_as_learner_data()
    {
        Assert.True(MessageRules.LooksLikeLearnerData("About LRN-0042's portfolio", ["LRN-0042"]));
        Assert.False(MessageRules.LooksLikeLearnerData("About the portfolio", ["LRN-0042"]));
        Assert.False(MessageRules.LooksLikeLearnerData("About A1", ["A1"]));   // too short to match safely
    }

    [Theory]
    [InlineData("email me at alex@example.com", true)]
    [InlineData("call 07700 900123", true)]
    [InlineData("+44 7700 900123", true)]
    [InlineData("see www.example.co.uk", true)]
    [InlineData("https://example.com/cv", true)]
    [InlineData("Tuesday at 10 suits me, 3 learners", false)]
    public void Off_platform_reminder(string text, bool expected) => Assert.Equal(expected, MessageRules.LooksOffPlatform(text));

    [Fact]
    public void Reply_by_email_keeps_only_what_was_typed()
    {
        var gmail = "Yes, Tuesday works.\n\nOn Wed, 2 Dec 2026 at 10:00, Ecordia Assess <r-abc@reply.assess.test> wrote:\n> Hello Alex";
        Assert.Equal("Yes, Tuesday works.", MessageRules.StripEmailReply(gmail));
        var outlook = "Thanks, see you then\r\n\r\nFrom: Ecordia Assess\r\nSent: 02 December 2026 10:00\r\nSubject: New message";
        Assert.Equal("Thanks, see you then", MessageRules.StripEmailReply(outlook));
        var marker = $"Fine by me\n\n-- {MessageRules.ReplyAboveLine} --\nSam wrote...";
        Assert.Equal("Fine by me", MessageRules.StripEmailReply(marker));
        Assert.Equal("Great\nAlex", MessageRules.StripEmailReply("Great\nAlex\n\nSent from my iPhone"));
        Assert.Equal("", MessageRules.StripEmailReply("> only quoted"));
    }

    [Fact]
    public void Quiet_hours_work_in_UK_time_and_across_midnight()
    {
        var from = new TimeOnly(22, 0); var until = new TimeOnly(7, 0);
        Assert.True(MessageRules.InQuietHours(from, until, Utc(2, 23)));
        Assert.True(MessageRules.InQuietHours(from, until, Utc(3, 6, 59)));
        Assert.False(MessageRules.InQuietHours(from, until, Utc(3, 7)));
        Assert.True(MessageRules.InQuietHours(new TimeOnly(12, 0), new TimeOnly(13, 0), Utc(2, 12, 30)));
        Assert.False(MessageRules.InQuietHours(null, null, Utc(2, 23)));
        // Summer time: 21:30 UTC on 1 July is 22:30 in the UK.
        Assert.True(MessageRules.InQuietHours(from, until, new DateTime(2026, 7, 1, 21, 30, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Alerts_respect_the_gap_and_digest_frequencies()
    {
        var now = Utc(2, 12);
        Assert.True(MessageRules.AlertDue("instant", null, now, 15));
        Assert.False(MessageRules.AlertDue("instant", now.AddMinutes(-14), now, 15));
        Assert.True(MessageRules.AlertDue("instant", now.AddMinutes(-15), now, 15));
        Assert.False(MessageRules.AlertDue("hourly", now.AddMinutes(-59), now, 15));
        Assert.True(MessageRules.AlertDue("hourly", now.AddHours(-1), now, 15));
        Assert.False(MessageRules.AlertDue("daily", now.AddHours(-23), now, 15));
        Assert.False(MessageRules.AlertDue("off", null, now, 15));
    }

    [Fact]
    public void Working_hours_skip_evenings_and_weekends()
    {
        Assert.Equal(2, MessageRules.WorkingHoursBetween(Utc(2, 10), Utc(2, 12)));
        Assert.Equal(1.5, MessageRules.WorkingHoursBetween(Utc(2, 16), Utc(3, 9)));      // 16:00-17:30, then nothing before 9
        Assert.Equal(1.5, MessageRules.WorkingHoursBetween(Utc(4, 17), Utc(7, 10)));     // Friday 17:00-17:30, then Monday 9:00-10:00
        Assert.Equal(0, MessageRules.WorkingHoursBetween(Utc(5, 10), Utc(6, 15)));       // all weekend
    }

    [Fact]
    public void Reply_time_is_the_median_and_reads_plainly()
    {
        Assert.Null(MessageRules.Median([]));
        Assert.Equal(2m, MessageRules.Median([1, 2, 10]));
        Assert.Equal(2.5m, MessageRules.Median([1, 2, 3, 10]));
        Assert.Equal("Usually replies within an hour", MessageRules.ReplyTimeText(0.4m));
        Assert.Equal("Usually replies within 3 hours", MessageRules.ReplyTimeText(2.1m));
    }

    [Fact]
    public void Only_abuse_threats_and_illegal_content_can_be_reported()
        => Assert.Equal(["abusive", "threatening", "illegal"], MessageRules.ReportReasons.Select(r => r.Key));

    [Fact]
    public void The_PDF_export_is_a_PDF_and_keeps_the_text()
    {
        var pdf = new SimplePdf();
        pdf.Heading("Messages: Practice Training Centre and Alex Rivers");
        pdf.Bold("Sam Patel, 2 Dec 2026 10:00");
        pdf.Text("Hello Alex, are you free on Tuesday? £35 an hour is fine.");
        var bytes = pdf.ToBytes("Exported 2 Dec 2026");
        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-", text);
        Assert.Contains("%%EOF", text);
        Assert.Contains("Alex Rivers", text);
    }

    [Fact]
    public void Web_push_encryption_can_be_read_by_the_browser()
    {
        // The browser's side (RFC 8291): its key pair and auth secret.
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var up = ua.ExportParameters(false);
        byte[] uaPublic = [0x04, .. up.Q.X!, .. up.Q.Y!];
        var auth = RandomNumberGenerator.GetBytes(16);
        var message = Encoding.UTF8.GetBytes("""{"title":"New message from Alex Rivers"}""");

        var body = WebPushSender.Encrypt(message, uaPublic, auth);

        var salt = body[..16];
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)));
        var idLen = body[20];
        var asPublic = body[21..(21 + idLen)];
        var record = body[(21 + idLen)..];
        using var server = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] } });
        var shared = ua.DeriveRawSecretAgreement(server.PublicKey);
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, HKDF.Extract(HashAlgorithmName.SHA256, shared, auth), 32, [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic]);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());
        var plain = new byte[record.Length - 16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Decrypt(nonce, record[..^16], record[^16..], plain);
        Assert.Equal(0x02, plain[^1]);   // last-record padding delimiter
        Assert.Equal(message, plain[..^1]);
    }
}
