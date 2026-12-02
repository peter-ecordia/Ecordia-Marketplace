using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EcordiaAssess.Data;

/// <summary>
/// Who is doing something: a centre user, an assessor, a partner system acting for a centre, Ecordia's platform team,
/// or the jobs.
/// </summary>
public sealed record Actor(string Type, string Name, Guid? AccountId = null, Guid? CentreId = null, Guid? AssessorId = null, Guid? PartnerId = null)
{
    public static readonly Actor System = new("system", "Ecordia Assess");
    public static Actor Centre(Account a, Guid centreId) => new("centre", a.FullName, a.Id, centreId);
    public static Actor OfAssessor(Account a, Guid assessorId) => new("assessor", a.FullName, a.Id, null, assessorId);
    public static Actor Platform(string email) => new("platform", email);
}

/// <summary>
/// Booking events for the partner e-portfolio that sent the booking (spec 10 "Webhooks"): queued in the same save as
/// the change (an outbox), then delivered by the jobs with retries. Signed: header Ecordia-Signature
/// "t={unix},v1={hex HMAC-SHA256 of '{t}.{body}' with the partner's webhook secret}".
/// </summary>
public static class Webhooks
{
    public const string QuoteSent = "booking.quoted";
    public const string Declined = "booking.declined";
    public const string Lapsed = "booking.lapsed";
    public const string Confirmed = "booking.confirmed";
    public const string Started = "booking.started";
    public const string QuoteChange = "booking.quote_change";
    public const string QuoteChangeApproved = "booking.quote_change_approved";
    public const string Submitted = "booking.submitted";
    public const string FixRequested = "booking.fix_requested";
    public const string Paid = "booking.paid";
    public const string Refunded = "booking.refunded";
    public const string Cancelled = "booking.cancelled";
    public const string AccessEnded = "booking.access_ended";
    public const string OutcomePending = "booking.outcome_pending";
    public const string Disputed = "booking.disputed";
    /// <summary>An IQA accepted the review: give them view-only access to the booking's evidence, like the assessor.</summary>
    public const string ReviewerAssigned = "dispute.reviewer_assigned";
    public const string ReviewerRemoved = "dispute.reviewer_removed";
    public const string DisputeDecided = "dispute.decided";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static void Queue(AssessDb db, Booking b, string type, object? data = null)
    {
        if (b.PartnerId is not { } partnerId) return;
        var payload = JsonSerializer.Serialize(new
        {
            id = Guid.CreateVersion7(), type, created = DateTime.UtcNow,
            booking = new { id = b.Id, reference = b.Reference, external_ref = b.ExternalRef, status = b.Status },
            data,
        }, Json);
        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            Id = Guid.CreateVersion7(), PartnerId = partnerId, BookingId = b.Id, EventType = type, Payload = payload,
            NextAttemptUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow,
        });
    }

    /// <summary>
    /// Messaging events (message.created, message.edited, message.read, conversation.removed, conversation.blocked,
    /// conversation.restored) go to every e-portfolio the centre has connected, so it can show the centre's messages.
    /// </summary>
    public static async Task QueueForCentreAsync(AssessDb db, Guid centreId, string type, object data, CancellationToken ct)
    {
        List<(Guid PartnerId, string? External)> partners;
        using (DbScope.Use(DbScope.ForPlatform()))
            partners = (await db.CentreConnections.AsNoTracking().Where(c => c.CentreId == centreId && c.PartnerId != null && c.ConnectedUtc != null && c.RevokedUtc == null)
                .Select(c => new { PartnerId = c.PartnerId!.Value, c.ExternalCentreId }).ToListAsync(ct)).Select(x => (x.PartnerId, x.ExternalCentreId)).ToList();
        foreach (var (partnerId, external) in partners.DistinctBy(p => p.PartnerId))
        {
            var payload = JsonSerializer.Serialize(new { id = Guid.CreateVersion7(), type, created = DateTime.UtcNow, centre = new { external_id = external }, data }, Json);
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                Id = Guid.CreateVersion7(), PartnerId = partnerId, EventType = type, Payload = payload, NextAttemptUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow,
            });
        }
    }

    public static string Sign(string secret, string body, long unix) => $"t={unix},v1={Secrets.Hmac(secret, $"{unix}.{body}")}";

    /// <summary>Delivers what's due: up to 8 tries over about a day, then left for the platform page to show.</summary>
    public static async Task<int> DeliverDueAsync(AssessDb db, HttpClient http, ILogger log, CancellationToken ct)
    {
        var due = await db.WebhookDeliveries.Where(d => d.DeliveredUtc == null && d.Attempts < 8 && d.NextAttemptUtc <= DateTime.UtcNow)
            .OrderBy(d => d.NextAttemptUtc).Take(50).ToListAsync(ct);
        var partners = await db.Partners.AsNoTracking().Where(p => due.Select(d => d.PartnerId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var d in due)
        {
            d.Attempts++;
            var partner = partners.GetValueOrDefault(d.PartnerId);
            if (partner?.WebhookUrl is not { Length: > 0 } url)
            {
                d.LastError = "The partner has no webhook address.";
                d.NextAttemptUtc = DateTime.UtcNow.AddHours(1);
                continue;
            }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(d.Payload, Encoding.UTF8, "application/json") };
                req.Headers.Add("Ecordia-Signature", Sign(partner.WebhookSecret, d.Payload, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                req.Headers.Add("Ecordia-Event", d.EventType);
                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode) { d.DeliveredUtc = DateTime.UtcNow; d.LastError = null; continue; }
                d.LastError = $"HTTP {(int)res.StatusCode}";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                d.LastError = e.Message.Length > 450 ? e.Message[..450] : e.Message;
            }
            d.NextAttemptUtc = DateTime.UtcNow.AddMinutes(Math.Pow(3, d.Attempts));
            log.LogWarning("Webhook {Type} to {Partner} failed ({Error}), try {Attempt}", d.EventType, partner.Name, d.LastError, d.Attempts);
        }
        await db.SaveChangesAsync(ct);
        return due.Count;
    }
}
