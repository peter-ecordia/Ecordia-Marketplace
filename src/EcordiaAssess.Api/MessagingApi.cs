using EcordiaAssess.Core;
using EcordiaAssess.Data;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Api;

/// <summary>
/// Messages API (build plan section 11.9 and 12): an e-portfolio shows a connected centre's marketplace messages inside
/// itself. Everything is for the centre named in 'Ecordia-Centre'. Anything that writes is done as a named member of
/// the centre's staff ('staff_email'), who must be allowed to message; their name shows on the message, marked as
/// sent from the e-portfolio. Webhooks message.created, message.edited, message.read and conversation.* go the other way.
/// </summary>
public static partial class PartnerApi
{
    public sealed record FileBody(string FileName, string? ContentType, string Base64);
    public sealed record SendBody(string StaffEmail, string? Body, List<FileBody>? Attachments);
    public sealed record EditBody(string StaffEmail, string Body);
    public sealed record StaffBody(string StaffEmail);
    public sealed record ReportBody(string StaffEmail, string Reason, string? Detail);
    public sealed record EnquiryBody(string StaffEmail, List<Guid> AssessorIds, string Body);
    public sealed record PreferencesBody(string Email, string Push, string? QuietFrom, string? QuietUntil);

    /// <summary>The centre staff member the e-portfolio is acting for; they must be active and allowed to message.</summary>
    private static async Task<Actor> StaffAsync(HttpContext http, Caller caller, string? email, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email)) throw ApiProblem.Invalid("Send staff_email: the centre staff member you're acting for.");
        var db = http.RequestServices.GetRequiredService<AssessDb>();
        var messaging = http.RequestServices.GetRequiredService<MessagingService>();
        Account? account;
        using (DbScope.Use(DbScope.ForPlatform()))
            account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Email == email.Trim(), ct);
        if (account is null || !await messaging.CentreUserCanMessageAsync(caller.CentreId!.Value, account.Id, ct))
            throw ApiProblem.Forbidden("That person isn't on the centre's team with messaging. The centre's admin can turn messaging on for them on the Team page.");
        return Actor.Centre(account, caller.CentreId.Value);
    }

    private static object ConversationJson(ConversationSummary s) => new
    {
        id = s.Conversation.Id, kind = s.Conversation.Kind, assessor_id = s.Conversation.AssessorId, assessor_name = s.OtherName,
        booking_id = s.Conversation.BookingId, booking_reference = s.BookingReference, booking_title = s.BookingTitle,
        last_text = s.LastText, last_from = s.LastFrom, last_message = s.LastUtc, unread = s.Unread, read_only = s.ReadOnly,
    };

    private static object ItemJson(ThreadItem i) => i.Event is { } e
        ? new { type = "booking_step", id = e.Id, created = e.CreatedUtc, text = e.Text }
        : (object)new
        {
            type = "message", id = i.Message!.Id, seq = i.Message.Seq, kind = i.Message.Kind, sender = i.Message.SenderType, sender_name = i.Message.SenderName,
            body = i.Message.Body, sent_via = i.Message.SentVia, created = i.Message.CreatedUtc, edited = i.Message.EditedUtc,
            edits = i.Edits.Select(x => new { previous_body = x.PreviousBody, edited = x.EditedUtc }),
            attachments = i.Attachments.Select(a => new { id = a.Id, file_name = a.FileName, content_type = a.ContentType, size = a.Size, scan = a.ScanStatus }),
            seen = i.SeenByOtherSide is { } r ? new { by = r.Side == "centre" ? r.ReaderName : null, side = r.Side, at = r.ReadUtc } : null,
        };

    private static List<Upload> Uploads(List<FileBody>? files)
    {
        var list = new List<Upload>();
        foreach (var f in files ?? [])
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(f.Base64); } catch (FormatException) { throw ApiProblem.Invalid($"{f.FileName}: base64 isn't valid."); }
            list.Add(new Upload(f.FileName, f.ContentType ?? "application/octet-stream", bytes));
        }
        return list;
    }

    private static void MapMessaging(RouteGroupBuilder v1)
    {
        v1.MapGet("/conversations", async (string? show, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var list = await messaging.InboxAsync(caller.Actor(), show is "unread" or "bookings" or "general" ? show : null, ct);
            return Results.Ok(list.Select(ConversationJson));
        }).WithSummary("The centre's shared inbox, newest first. show=unread, bookings or general.");

        v1.MapGet("/conversations/{id:guid}/messages", async (Guid id, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var v = await messaging.ThreadAsync(caller.Actor(), id, ct);
            return Results.Ok(new
            {
                conversation = new { id = v.Conversation.Id, kind = v.Conversation.Kind, assessor_id = v.Assessor.Id, assessor_name = v.Assessor.DisplayName, booking_id = v.Booking?.Id, read_only_reason = v.CannotSend },
                items = v.Items.Select(ItemJson),
            });
        }).WithSummary("One conversation: messages (with edits, attachments and read receipts) and, for a booking thread, the booking's steps in order.");

        v1.MapPost("/conversations/{id:guid}/messages", async (Guid id, SendBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var actor = await StaffAsync(http, caller, body.StaffEmail, ct);
            var r = await messaging.SendAsync(actor, id, body.Body, Uploads(body.Attachments), "api", ct);
            return Results.Created($"/v1/conversations/{id}/messages", new
            {
                id = r.Message.Id, seq = r.Message.Seq, created = r.Message.CreatedUtc,
                reminders = new[] { r.LearnerPrompt ? "learner_data" : null, r.OffPlatformPrompt ? "off_platform" : null }.Where(x => x is not null),
            });
        }).WithSummary("Send a message as a centre staff member. Attachments as base64 (PDF, images, Word, Excel; virus-checked). 'reminders' says which reminders to show the sender (learner data, contact details before a first booking); the message is sent either way.");

        v1.MapPatch("/messages/{id:guid}", async (Guid id, EditBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var m = await messaging.EditAsync(await StaffAsync(http, caller, body.StaffEmail, ct), id, body.Body, ct);
            return Results.Ok(new { id = m.Id, body = m.Body, edited = m.EditedUtc });
        }).WithSummary("Edit a message the same staff member sent, within the edit window. The earlier version is kept.");

        v1.MapPost("/conversations/{id:guid}/read", async (Guid id, StaffBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var actor = await StaffAsync(http, caller, body.StaffEmail, ct);
            await messaging.MarkReadAsync(actor, id, ct);
            return Results.Ok(new { read = true });
        }).WithSummary("Mark the assessor's messages in a conversation as seen by this staff member (the assessor sees who saw them and when).");

        v1.MapPost("/messages/{id:guid}/reports", async (Guid id, ReportBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var r = await messaging.ReportAsync(await StaffAsync(http, caller, body.StaffEmail, ct), id, body.Reason, body.Detail, ct);
            return Results.Created($"/v1/messages/{id}/reports", new { id = r.Id, reason = r.Reason });
        }).WithSummary("Report an assessor's message to Ecordia as abusive, threatening or illegal.");

        v1.MapPost("/enquiries", async (EnquiryBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var list = await messaging.SendEnquiryAsync(await StaffAsync(http, caller, body.StaffEmail, ct), caller.CentreId.Value, body.AssessorIds ?? [], body.Body, "api", ct);
            return Results.Created("/v1/conversations", list.Select(c => new { conversation_id = c.Id, assessor_id = c.AssessorId }));
        }).WithSummary("Send the same pre-booking enquiry to one or more assessors (up to the limit), each as its own private conversation.");

        v1.MapPut("/blocks/{assessorId:guid}", async (Guid assessorId, string staffEmail, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var row = await messaging.BlockAsync(await StaffAsync(http, caller, staffEmail, ct), caller.CentreId.Value, assessorId, ct);
            return Results.Ok(new { assessor_id = assessorId, status = row.Status });
        }).WithSummary("Remove an assessor from the centre: conversations become read-only and they leave the centre's searches. 'pending' while bookings are open: it takes effect when they all close.");

        v1.MapDelete("/blocks/{assessorId:guid}", async (Guid assessorId, string staffEmail, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            await messaging.LiftAsync(await StaffAsync(http, caller, staffEmail, ct), caller.CentreId.Value, assessorId, ct);
            return Results.NoContent();
        }).WithSummary("Restore a removed assessor (or stop a waiting removal).");

        v1.MapGet("/attachments/{id:guid}", async (Guid id, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var f = await messaging.OpenAttachmentAsync(caller.Actor(), id, ct);
            return Results.File(f.Bytes, f.ContentType, f.FileName);
        }).WithSummary("A message attachment, for the centre in the conversation.");

        v1.MapGet("/notification-preferences", async (string staffEmail, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var a = await StaffAsync(http, caller, staffEmail, ct);
            var s = await messaging.AlertSettingsAsync(a.AccountId!.Value, ct);
            return Results.Ok(new { email = s.EmailFrequency, push = s.PushFrequency, quiet_from = s.QuietFrom?.ToString("HH:mm"), quiet_until = s.QuietUntil?.ToString("HH:mm"), push_devices = s.PushDevices });
        }).WithSummary("A staff member's message alerts: instant, hourly, daily or off for email and push, and quiet hours (UK time).");

        v1.MapPut("/notification-preferences", async (string staffEmail, PreferencesBody body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var a = await StaffAsync(http, caller, staffEmail, ct);
            static TimeOnly? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : TimeOnly.TryParse(s, out var t) ? t : throw ApiProblem.Invalid("Quiet hours are times like 21:00.");
            await messaging.SaveAlertSettingsAsync(a.AccountId!.Value, body.Email, body.Push, T(body.QuietFrom), T(body.QuietUntil), ct);
            return Results.NoContent();
        }).WithSummary("Change a staff member's message alerts.");

        // Live: a WebSocket that says when something new has arrived for the centre (then fetch the conversation).
        v1.Map("/live", async (HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            if (!http.WebSockets.IsWebSocketRequest) return Results.BadRequest(new { detail = "Open this as a WebSocket." });
            var caller = await AuthAsync(http, ct);
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            long lastSeq = -1;
            var end = DateTime.UtcNow.AddMinutes(30);
            try
            {
                while (socket.State == System.Net.WebSockets.WebSocketState.Open && !ct.IsCancellationRequested && DateTime.UtcNow < end)
                {
                    using (DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value)))
                    {
                        var seq = await messaging.LatestSeqAsync(ct);
                        if (seq != lastSeq)
                        {
                            var unread = await messaging.UnreadCountAsync(caller.Actor(), ct);
                            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { seq, unread });
                            await socket.SendAsync(json, System.Net.WebSockets.WebSocketMessageType.Text, true, ct);
                            lastSeq = seq;
                        }
                    }
                    await Task.Delay(3000, ct);
                }
                if (socket.State == System.Net.WebSockets.WebSocketState.Open)
                    await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "Reconnect", CancellationToken.None);
            }
            catch (OperationCanceledException) { }
            catch (System.Net.WebSockets.WebSocketException) { }
            return Results.Empty;
        }).WithSummary("WebSocket: sends {seq, unread} when a message arrives for the centre. Reconnect after it closes (every 30 minutes).");
    }
}
