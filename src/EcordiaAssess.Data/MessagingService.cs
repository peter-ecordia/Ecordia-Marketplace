using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>One conversation in an inbox.</summary>
public sealed record ConversationSummary(Conversation Conversation, string OtherName, string? BookingTitle, string? BookingReference,
    string? LastText, string? LastFrom, DateTime? LastUtc, int Unread, bool Muted, bool ReadOnly);

/// <summary>A message or a booking step, in the order they happened.</summary>
public sealed record ThreadItem(Message? Message, BookingEvent? Event, IReadOnlyList<MessageAttachment> Attachments,
    IReadOnlyList<MessageEdit> Edits, MessageRead? SeenByOtherSide, bool Mine, bool CanEdit)
{
    public DateTime Utc => Message?.CreatedUtc ?? Event!.CreatedUtc;
}

/// <summary>Why the person can't send (null: they can), and whether a "remove" or "block" is set or waiting.</summary>
public sealed record ThreadView(Conversation Conversation, string OtherName, Booking? Booking, Centre Centre, Assessor Assessor,
    List<ThreadItem> Items, string? CannotSend, bool Muted, ConversationBlock? RemovedByCentre, ConversationBlock? BlockedByAssessor,
    bool OpenBookings, bool FirstBookingMade, long LatestSeq, Guid? GeneralId);

public sealed record SendResult(Message Message, bool LearnerPrompt, bool OffPlatformPrompt);

public sealed record AlertSettings(string EmailFrequency, string PushFrequency, TimeOnly? QuietFrom, TimeOnly? QuietUntil, int PushDevices);

public sealed record ReportView(MessageReport Report, Message Message, string CentreName, string AssessorName, List<Message> Before);

/// <summary>
/// Messaging (build plan v3 section 11). Only centres start conversations (an enquiry or a booking request); the
/// assessor replies in those. A general thread per centre-assessor pair, a thread per booking (showing its booking
/// steps). Messages are never deleted: the sender can edit for a few minutes, every edit is kept. Shared centre inbox:
/// staff the centre lets message see and reply; each message names who sent it. Row-level security keeps every query
/// to the caller's own conversations.
/// </summary>
public sealed class MessagingService(AssessDb db, SettingsService settings, Notifier notify, IEmailSender email, IVirusScanner scanner,
    IPushSender push, IOptions<SiteOptions> site, IOptions<MessagingOptions> options, ILogger<MessagingService> log)
{
    public const string EnquiryMax = "messaging.enquiry_max";
    public const string AttachmentMb = "messaging.attachment_mb";
    public const string EditMinutes = "messaging.edit_minutes";
    public const string EmailAfterMinutes = "messaging.email_after_minutes";
    public const string EmailGapMinutes = "messaging.email_gap_minutes";
    public const string RetentionYears = "messaging.retention_years";
    public const string ReplyDays = "messaging.reply_days";
    public const string ReplyMin = "messaging.reply_min";
    public const string NonCircumventionMonths = "marketplace.non_circumvention_months";

    private string Portal => site.Value.PortalUrl.TrimEnd('/');

    // -----------------------------------------------------------------------------------------------------------
    // Who may do what
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Centre staff may message if they're an admin or their admin has allowed it (3.3, 11.3).</summary>
    public async Task<bool> CentreUserCanMessageAsync(Guid centreId, Guid accountId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        return await db.CentreUsers.AsNoTracking().AnyAsync(u => u.CentreId == centreId && u.AccountId == accountId && u.Status == "active"
            && (u.CanMessage || u.Role == CentreRoles.Admin), ct);
    }

    private async Task RequireAsync(Actor actor, CancellationToken ct)
    {
        switch (actor.Type)
        {
            case "centre" when actor.CentreId is { } c && actor.AccountId is { } a:
                if (!await CentreUserCanMessageAsync(c, a, ct)) throw ApiProblem.Forbidden("Your centre's admin hasn't given you messaging. Ask them to turn it on for you on the Team page.");
                return;
            case "assessor" when actor.AssessorId is not null:
            case "partner" when actor.CentreId is not null:
                return;
            default:
                throw ApiProblem.Forbidden("Only a centre and an assessor can message each other.");
        }
    }

    private static string Side(Actor a) => a.Type == "assessor" ? "assessor" : "centre";

    private async Task<Conversation> LoadAsync(Actor actor, Guid conversationId, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        var c = await db.Conversations.FirstOrDefaultAsync(x => x.Id == conversationId, ct) ?? throw ApiProblem.NotFound("That conversation");
        var mine = actor.Type == "assessor" ? c.AssessorId == actor.AssessorId : c.CentreId == actor.CentreId;
        if (!mine) throw ApiProblem.NotFound("That conversation");
        return c;
    }

    // -----------------------------------------------------------------------------------------------------------
    // Opening conversations (11.1, 11.2)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The pair's general thread, opened if it isn't yet (only by a centre: an enquiry or a booking request).</summary>
    public async Task<Conversation> GeneralAsync(Guid centreId, Guid assessorId, Guid? openedBy, CancellationToken ct, bool create = true)
    {
        var c = await db.Conversations.FirstOrDefaultAsync(x => x.CentreId == centreId && x.AssessorId == assessorId && x.Kind == "general", ct);
        if (c is not null || !create) return c!;
        c = new Conversation { Id = Guid.CreateVersion7(), CentreId = centreId, AssessorId = assessorId, Kind = "general", OpenedByAccountId = openedBy, CreatedUtc = DateTime.UtcNow, LastMessageUtc = DateTime.UtcNow };
        db.Conversations.Add(c);
        return c;
    }

    /// <summary>The booking's thread (and the pair's general thread), added in the same save as the booking request.</summary>
    public async Task<Conversation> ForBookingAsync(Booking b, Guid? openedBy, CancellationToken ct)
    {
        await GeneralAsync(b.CentreId, b.AssessorId, openedBy, ct);
        var c = await db.Conversations.FirstOrDefaultAsync(x => x.BookingId == b.Id, ct)
             ?? db.Conversations.Local.FirstOrDefault(x => x.BookingId == b.Id);
        if (c is not null) return c;
        c = new Conversation { Id = Guid.CreateVersion7(), CentreId = b.CentreId, AssessorId = b.AssessorId, Kind = "booking", BookingId = b.Id, OpenedByAccountId = openedBy, CreatedUtc = b.CreatedUtc, LastMessageUtc = b.CreatedUtc };
        db.Conversations.Add(c);
        return c;
    }

    /// <summary>The booking's thread for the booking pages (made for a booking from before messaging, if missing).</summary>
    public async Task<Guid> BookingThreadIdAsync(Booking b, CancellationToken ct)
    {
        var id = await db.Conversations.AsNoTracking().Where(x => x.BookingId == b.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (id is { } found) return found;
        var c = await ForBookingAsync(b, b.RequestedBy, ct);
        await db.SaveChangesAsync(ct);
        return c.Id;
    }

    // -----------------------------------------------------------------------------------------------------------
    // Removing and blocking (11.6)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The live removal (by the centre) and block (by the assessor) between a pair, each active or waiting.</summary>
    public async Task<(ConversationBlock? Removed, ConversationBlock? Blocked)> BlocksAsync(Guid centreId, Guid assessorId, CancellationToken ct)
    {
        var rows = await db.ConversationBlocks.AsNoTracking().Where(b => b.CentreId == centreId && b.AssessorId == assessorId && b.Status != "lifted").ToListAsync(ct);
        return (rows.FirstOrDefault(r => r.BlockedBy == "centre"), rows.FirstOrDefault(r => r.BlockedBy == "assessor"));
    }

    /// <summary>Assessors the centre has removed (active): hidden from its search.</summary>
    public IQueryable<Guid> RemovedBy(Guid centreId) =>
        db.ConversationBlocks.Where(b => b.CentreId == centreId && b.BlockedBy == "centre" && b.Status == "active").Select(b => b.AssessorId);

    /// <summary>For booking requests and enquiries: refused when the assessor has blocked the centre or the centre removed them.</summary>
    public async Task<string?> CannotContactAsync(Guid centreId, Guid assessorId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var (removed, blocked) = await BlocksAsync(centreId, assessorId, ct);
        if (blocked is { Status: "active" }) return "This assessor isn't taking enquiries or requests from your centre.";
        if (removed is { Status: "active" }) return "Your centre removed this assessor. Restore them (on their profile) to contact them again.";
        return null;
    }

    private async Task<bool> OpenBookingsAsync(Guid centreId, Guid assessorId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        return await db.Bookings.AsNoTracking().AnyAsync(b => b.CentreId == centreId && b.AssessorId == assessorId && BookingStatus.Open.Contains(b.Status), ct);
    }

    /// <summary>
    /// The centre removes an assessor, or the assessor blocks a centre. While a booking, review window, fix period or
    /// peer review is open between them it waits ("Remove when all bookings close") and the jobs make it active.
    /// </summary>
    public async Task<ConversationBlock> BlockAsync(Actor actor, Guid centreId, Guid assessorId, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        var by = Side(actor);
        if (by == "centre" && actor.CentreId != centreId || by == "assessor" && actor.AssessorId != assessorId) throw ApiProblem.NotFound("That conversation");
        if (by == "assessor" && !await db.Conversations.AnyAsync(c => c.CentreId == centreId && c.AssessorId == assessorId, ct))
            throw ApiProblem.NotFound("That centre");
        var existing = await db.ConversationBlocks.FirstOrDefaultAsync(b => b.CentreId == centreId && b.AssessorId == assessorId && b.BlockedBy == by && b.Status != "lifted", ct);
        if (existing is not null) return existing;
        var open = await OpenBookingsAsync(centreId, assessorId, ct);
        var now = DateTime.UtcNow;
        var row = new ConversationBlock
        {
            Id = Guid.CreateVersion7(), CentreId = centreId, AssessorId = assessorId, BlockedBy = by, AccountId = actor.AccountId, ByName = actor.Name,
            Status = open ? "pending" : "active", CreatedUtc = now, ActiveUtc = open ? null : now,
        };
        db.ConversationBlocks.Add(row);
        Audit.Add(db, actor.Type, actor.Name, by == "centre" ? "messaging.assessor_removed" : "messaging.centre_blocked", by == "centre" ? "assessor" : "centre",
            (by == "centre" ? assessorId : centreId).ToString(), open ? "waiting for open bookings to close" : null);
        if (!open) await QueueBlockWebhookAsync(row, by == "centre" ? "conversation.removed" : "conversation.blocked", ct);
        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>The centre restores an assessor, or the assessor unblocks a centre (or cancels one still waiting).</summary>
    public async Task LiftAsync(Actor actor, Guid centreId, Guid assessorId, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        var by = Side(actor);
        if (by == "centre" && actor.CentreId != centreId || by == "assessor" && actor.AssessorId != assessorId) throw ApiProblem.NotFound("That conversation");
        var row = await db.ConversationBlocks.FirstOrDefaultAsync(b => b.CentreId == centreId && b.AssessorId == assessorId && b.BlockedBy == by && b.Status != "lifted", ct);
        if (row is null) return;
        var wasActive = row.Status == "active";
        row.Status = "lifted";
        row.LiftedUtc = DateTime.UtcNow;
        Audit.Add(db, actor.Type, actor.Name, by == "centre" ? "messaging.assessor_restored" : "messaging.centre_unblocked", by == "centre" ? "assessor" : "centre", (by == "centre" ? assessorId : centreId).ToString());
        if (wasActive) await QueueBlockWebhookAsync(row, "conversation.restored", ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Jobs: a waiting removal or block takes effect once the pair has no open booking.</summary>
    public async Task<int> ActivateWaitingBlocksAsync(CancellationToken ct)
    {
        var n = 0;
        foreach (var row in await db.ConversationBlocks.Where(b => b.Status == "pending").Take(200).ToListAsync(ct))
        {
            if (await OpenBookingsAsync(row.CentreId, row.AssessorId, ct)) continue;
            row.Status = "active";
            row.ActiveUtc = DateTime.UtcNow;
            await QueueBlockWebhookAsync(row, row.BlockedBy == "centre" ? "conversation.removed" : "conversation.blocked", ct);
            n++;
        }
        await db.SaveChangesAsync(ct);
        return n;
    }

    private Task QueueBlockWebhookAsync(ConversationBlock row, string type, CancellationToken ct) =>
        Webhooks.QueueForCentreAsync(db, row.CentreId, type, new { assessor_id = row.AssessorId, by = row.BlockedBy, status = row.Status }, ct);

    // -----------------------------------------------------------------------------------------------------------
    // Inbox and threads (11.2, 11.3)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Unread messages for the person's side: a message counts as read once anyone on that side has seen it.</summary>
    public async Task<int> UnreadCountAsync(Actor actor, CancellationToken ct)
    {
        if (actor.Type == "centre" && !await CentreUserCanMessageAsync(actor.CentreId!.Value, actor.AccountId!.Value, ct)) return 0;
        var side = Side(actor);
        return await Unread(side).CountAsync(ct);
    }

    /// <summary>Unread messages in one conversation, for this person's side (the booking page shows it on its Messages button).</summary>
    public Task<int> UnreadInAsync(Actor actor, Guid conversationId, CancellationToken ct) =>
        Unread(Side(actor)).Where(m => m.ConversationId == conversationId).CountAsync(ct);

    private IQueryable<Message> Unread(string side) =>
        db.Messages.AsNoTracking().Where(m => m.SenderType != side && !db.MessageReads.Any(r => r.MessageId == m.Id && r.Side == side));

    public async Task<long> LatestSeqAsync(CancellationToken ct) => await db.Messages.AsNoTracking().MaxAsync(m => (long?)m.Seq, ct) ?? 0;

    /// <summary>The newest conversations first; <paramref name="filter"/> "unread", "bookings" or "general".</summary>
    public async Task<List<ConversationSummary>> InboxAsync(Actor actor, string? filter, CancellationToken ct, int take = 200)
    {
        await RequireAsync(actor, ct);
        var side = Side(actor);
        var q = db.Conversations.AsNoTracking().AsQueryable();
        if (filter == "bookings") q = q.Where(c => c.Kind == "booking");
        if (filter == "general") q = q.Where(c => c.Kind == "general");
        var list = await q.OrderByDescending(c => c.LastMessageUtc).Take(take).ToListAsync(ct);
        var ids = list.Select(c => c.Id).ToList();
        var unread = await Unread(side).Where(m => ids.Contains(m.ConversationId)).GroupBy(m => m.ConversationId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var last = await db.Messages.AsNoTracking().Where(m => ids.Contains(m.ConversationId))
            .GroupBy(m => m.ConversationId).Select(g => g.OrderByDescending(m => m.Seq).First()).ToListAsync(ct);
        var lastBy = last.ToDictionary(m => m.ConversationId);
        var muted = actor.AccountId is { } acc ? (await db.ConversationMutes.AsNoTracking().Where(m => m.AccountId == acc && ids.Contains(m.ConversationId)).Select(m => m.ConversationId).ToListAsync(ct)).ToHashSet() : [];
        var bookingIds = list.Where(c => c.BookingId != null).Select(c => c.BookingId!.Value).ToList();
        var bookings = await db.Bookings.AsNoTracking().Where(b => bookingIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var names = await OtherNamesAsync(side, list, ct);
        var blocks = await db.ConversationBlocks.AsNoTracking().Where(b => b.Status == "active").Select(b => new { b.CentreId, b.AssessorId }).ToListAsync(ct);
        var result = list.Select(c =>
        {
            var m = lastBy.GetValueOrDefault(c.Id);
            var b = c.BookingId is { } bid ? bookings.GetValueOrDefault(bid) : null;
            return new ConversationSummary(c, names.GetValueOrDefault(side == "centre" ? c.AssessorId : c.CentreId) ?? "", b?.Title, b?.Reference,
                m is null ? null : Preview(m.Body), m is null ? null : m.SenderType == side ? "You" : m.SenderName, m?.CreatedUtc ?? c.LastMessageUtc,
                unread.GetValueOrDefault(c.Id), muted.Contains(c.Id), blocks.Any(x => x.CentreId == c.CentreId && x.AssessorId == c.AssessorId));
        }).ToList();
        return filter == "unread" ? result.Where(r => r.Unread > 0).ToList() : result;
    }

    private static string Preview(string body) => body.Length > 140 ? body[..140].TrimEnd() + "…" : body;

    private async Task<Dictionary<Guid, string>> OtherNamesAsync(string side, List<Conversation> list, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        if (side == "centre")
        {
            var ids = list.Select(c => c.AssessorId).Distinct().ToList();
            return await db.Assessors.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.DisplayName, ct);
        }
        var cids = list.Select(c => c.CentreId).Distinct().ToList();
        return await db.Centres.AsNoTracking().Where(c => cids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
    }

    /// <summary>A conversation with everything in it; a booking thread shows the booking's steps among the messages.</summary>
    public async Task<ThreadView> ThreadAsync(Actor actor, Guid conversationId, CancellationToken ct)
    {
        var c = await LoadAsync(actor, conversationId, ct);
        var side = Side(actor);
        var messages = await db.Messages.AsNoTracking().Where(m => m.ConversationId == c.Id).OrderBy(m => m.Seq).ToListAsync(ct);
        var ids = messages.Select(m => m.Id).ToList();
        var attachments = await db.MessageAttachments.AsNoTracking().Where(a => ids.Contains(a.MessageId)).ToListAsync(ct);
        var edits = await db.MessageEdits.AsNoTracking().Where(e => ids.Contains(e.MessageId)).OrderBy(e => e.EditedUtc).ToListAsync(ct);
        var reads = await db.MessageReads.AsNoTracking().Where(r => ids.Contains(r.MessageId)).OrderBy(r => r.ReadUtc).ToListAsync(ct);
        var editMinutes = await settings.IntAsync(EditMinutes, 5, ct);
        var now = DateTime.UtcNow;
        var items = messages.Select(m =>
        {
            var mine = m.SenderType == side && (side == "assessor" || m.SenderAccountId == actor.AccountId);
            return new ThreadItem(m, null, attachments.Where(a => a.MessageId == m.Id).ToList(), edits.Where(e => e.MessageId == m.Id).ToList(),
                m.SenderType == side ? reads.FirstOrDefault(r => r.MessageId == m.Id && r.Side != side) : null,
                mine, mine && m.Kind != "auto_reply" && m.SentVia != "email" && MessageRules.CanEdit(m.CreatedUtc, now, editMinutes));
        }).ToList();
        Booking? booking = null;
        if (c.BookingId is { } bid)
        {
            booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid, ct);
            var events = await db.BookingEvents.AsNoTracking().Where(e => e.BookingId == bid).OrderBy(e => e.CreatedUtc).ToListAsync(ct);
            items.AddRange(events.Select(e => new ThreadItem(null, e, [], [], null, false, false)));
            items = items.OrderBy(i => i.Utc).ToList();
        }
        Centre centre; Assessor assessor;
        using (DbScope.Use(DbScope.ForPlatform()))
        {
            centre = await db.Centres.AsNoTracking().FirstAsync(x => x.Id == c.CentreId, ct);
            assessor = await db.Assessors.AsNoTracking().FirstAsync(x => x.Id == c.AssessorId, ct);
        }
        var (removed, blocked) = await BlocksAsync(c.CentreId, c.AssessorId, ct);
        var muted = actor.AccountId is { } acc && await db.ConversationMutes.AsNoTracking().AnyAsync(m => m.ConversationId == c.Id && m.AccountId == acc, ct);
        var cannot = removed is { Status: "active" } ? (side == "centre" ? "You removed this assessor, so the conversation is read-only. Restore them to message again." : "This centre has removed you from its list, so the conversation is read-only.")
            : blocked is { Status: "active" } ? (side == "assessor" ? "You blocked this centre, so the conversation is read-only. Unblock them to message again." : "This assessor isn't taking messages from your centre, so the conversation is read-only.")
            : null;
        var general = c.Kind == "booking" ? await db.Conversations.AsNoTracking().Where(x => x.CentreId == c.CentreId && x.AssessorId == c.AssessorId && x.Kind == "general").Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) : c.Id;
        return new ThreadView(c, side == "centre" ? assessor.DisplayName : centre.Name, booking, centre, assessor, items, cannot, muted, removed, blocked,
            await OpenBookingsAsync(c.CentreId, c.AssessorId, ct), await FirstBookingMadeAsync(c.CentreId, c.AssessorId, ct),
            messages.Count == 0 ? 0 : messages.Max(m => m.Seq), general);
    }

    private async Task<bool> FirstBookingMadeAsync(Guid centreId, Guid assessorId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        return await db.Bookings.AsNoTracking().AnyAsync(b => b.CentreId == centreId && b.AssessorId == assessorId && b.ApprovedUtc != null, ct);
    }

    /// <summary>Marks the other side's messages as seen by this person (read receipts: who and when).</summary>
    public async Task MarkReadAsync(Actor actor, Guid conversationId, CancellationToken ct)
    {
        var c = await LoadAsync(actor, conversationId, ct);
        var side = Side(actor);
        if (actor.AccountId is not { } acc) return;   // a partner marks read with MarkReadByAsync
        await MarkReadByAsync(c, side, acc, actor.Name, ct);
    }

    public async Task<int> MarkReadByAsync(Conversation c, string side, Guid accountId, string name, CancellationToken ct)
    {
        var unseen = await db.Messages.Where(m => m.ConversationId == c.Id && m.SenderType != side && !db.MessageReads.Any(r => r.MessageId == m.Id && r.AccountId == accountId)).ToListAsync(ct);
        if (unseen.Count == 0) return 0;
        var firstForSide = await db.Messages.Where(m => unseen.Select(u => u.Id).Contains(m.Id) && !db.MessageReads.Any(r => r.MessageId == m.Id && r.Side == side)).Select(m => m.Id).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var m in unseen)
            db.MessageReads.Add(new MessageRead { MessageId = m.Id, AccountId = accountId, CentreId = c.CentreId, AssessorId = c.AssessorId, Side = side, ReaderName = name, ReadUtc = now });
        if (firstForSide.Count > 0)
            await Webhooks.QueueForCentreAsync(db, c.CentreId, "message.read", new { conversation_id = c.Id, message_ids = firstForSide, side, read = now }, ct);
        await db.SaveChangesAsync(ct);
        return unseen.Count;
    }

    // -----------------------------------------------------------------------------------------------------------
    // Sending (11.4)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Sends a message. The learner-data and off-platform reminders are shown after it's sent; it still sends.</summary>
    public async Task<SendResult> SendAsync(Actor actor, Guid conversationId, string? body, IReadOnlyList<Upload> uploads, string via, CancellationToken ct)
    {
        var c = await LoadAsync(actor, conversationId, ct);
        var side = Side(actor);
        var (removed, blocked) = await BlocksAsync(c.CentreId, c.AssessorId, ct);
        if (removed is { Status: "active" } || blocked is { Status: "active" }) throw ApiProblem.Conflict("This conversation is read-only, so messages can't be sent.");
        var m = await AddMessageAsync(c, side, actor.AccountId, actor.Type == "partner" ? actor.Name : actor.Name, "message", body, uploads, via, ct);
        await db.SaveChangesAsync(ct);
        await AfterSendAsync(c, m, ct);
        return new SendResult(m, m.LearnerDataPromptShown, m.OffPlatformFlag);
    }

    private async Task<Message> AddMessageAsync(Conversation c, string side, Guid? accountId, string senderName, string kind, string? body,
        IReadOnlyList<Upload> uploads, string via, CancellationToken ct, Guid? batchId = null)
    {
        var text = (body ?? "").Trim();
        if (text.Length == 0 && uploads.Count == 0) throw ApiProblem.Invalid("Type a message or add a file.");
        if (text.Length > MessageRules.MaxBodyLength) throw ApiProblem.Invalid($"Messages can be up to {MessageRules.MaxBodyLength:N0} characters.");
        if (uploads.Count > 5) throw ApiProblem.Invalid("Add up to 5 files to a message.");
        var maxMb = await settings.IntAsync(AttachmentMb, 10, ct);
        var now = DateTime.UtcNow;
        var learnerRefs = await db.BookingEvidence.AsNoTracking().Where(e => e.CentreId == c.CentreId && e.AssessorId == c.AssessorId && e.LearnerRef != null)
            .Select(e => e.LearnerRef!).Distinct().Take(500).ToListAsync(ct);
        var m = new Message
        {
            Id = Guid.CreateVersion7(), ConversationId = c.Id, CentreId = c.CentreId, AssessorId = c.AssessorId, SenderType = side,
            SenderAccountId = accountId, SenderName = senderName, Kind = kind, Body = text, SentVia = via, EnquiryBatchId = batchId, CreatedUtc = now,
            LearnerDataPromptShown = kind != "auto_reply" && (uploads.Count > 0 || MessageRules.LooksLikeLearnerData(text, learnerRefs)),
            OffPlatformFlag = kind != "auto_reply" && MessageRules.LooksOffPlatform(text) && !await FirstBookingMadeAsync(c.CentreId, c.AssessorId, ct),
        };
        db.Messages.Add(m);
        foreach (var u in uploads)
        {
            if (u.Bytes.Length > maxMb * 1024 * 1024) throw ApiProblem.Invalid($"Files can be up to {maxMb} MB each.");
            var scan = await scanner.ScanAsync(u.Bytes, ct);
            if (!scan.Clean) throw ApiProblem.Invalid(scan.Problem ?? "That file didn't pass the virus check, so it wasn't sent.");
            var f = Files.Store(db, u, side == "assessor" ? c.AssessorId : null, side == "centre" ? c.CentreId : null);
            db.MessageAttachments.Add(new MessageAttachment
            {
                Id = Guid.CreateVersion7(), MessageId = m.Id, CentreId = c.CentreId, AssessorId = c.AssessorId, FileId = f.Id, FileName = f.FileName,
                ContentType = f.ContentType, Size = f.Size, ScanStatus = scan.Status == "clean" ? "clean" : "basic_check", ScannedUtc = now,
            });
        }
        c.LastMessageUtc = now;
        if (side == "centre" && c.FirstCentreMessageUtc is null) c.FirstCentreMessageUtc = now;
        if (side == "assessor" && c.FirstReplyUtc is null && c.FirstCentreMessageUtc is not null) c.FirstReplyUtc = now;
        if (m.OffPlatformFlag) Audit.Add(db, side, senderName, "messaging.off_platform_flag", "message", m.Id.ToString());
        await Webhooks.QueueForCentreAsync(db, c.CentreId, "message.created", MessageJson(m, uploads.Count), ct);
        return m;
    }

    /// <summary>An away auto-reply to the centre: once per conversation per away period (11.9).</summary>
    private async Task AfterSendAsync(Conversation c, Message m, CancellationToken ct)
    {
        if (m.SenderType != "centre") return;
        Assessor a;
        using (DbScope.Use(DbScope.ForPlatform())) a = await db.Assessors.AsNoTracking().FirstAsync(x => x.Id == c.AssessorId, ct);
        var today = Uk.Today(DateTime.UtcNow);
        if (!a.IsAway(today)) return;
        var tracked = await db.Conversations.FirstAsync(x => x.Id == c.Id, ct);
        if (tracked.AutoReplySentUtc is not null) return;   // once per conversation for each away status saved

        tracked.AutoReplySentUtc = DateTime.UtcNow;
        var text = $"{a.DisplayName} is away until {a.AwayUntil:dddd d MMMM yyyy}." + (string.IsNullOrWhiteSpace(a.AwayMessage) ? "" : $"\n\n{a.AwayMessage}");
        await AddMessageAsync(tracked, "system", null, "Automatic reply", "auto_reply", text, [], "web", ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Within the edit window the sender can change a message; it's marked "edited" and every earlier version is kept.</summary>
    public async Task<Message> EditAsync(Actor actor, Guid messageId, string? body, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == messageId, ct) ?? throw ApiProblem.NotFound("That message");
        var c = await LoadAsync(actor, m.ConversationId, ct);
        var side = Side(actor);
        var mine = m.SenderType == side && (side == "assessor" || m.SenderAccountId == actor.AccountId || (actor.Type == "partner" && m.SentVia == "api"));
        if (!mine || m.Kind == "auto_reply") throw ApiProblem.Forbidden("Only the person who sent a message can edit it.");
        var minutes = await settings.IntAsync(EditMinutes, 5, ct);
        if (!MessageRules.CanEdit(m.CreatedUtc, DateTime.UtcNow, minutes)) throw ApiProblem.Conflict($"Messages can only be edited for {minutes} minutes after sending.");
        var text = (body ?? "").Trim();
        if (text.Length == 0) throw ApiProblem.Invalid("A message can't be emptied. Messages can't be deleted; send a new one to correct it.");
        if (text.Length > MessageRules.MaxBodyLength) throw ApiProblem.Invalid($"Messages can be up to {MessageRules.MaxBodyLength:N0} characters.");
        if (text == m.Body) return m;
        db.MessageEdits.Add(new MessageEdit { Id = Guid.CreateVersion7(), MessageId = m.Id, CentreId = m.CentreId, AssessorId = m.AssessorId, PreviousBody = m.Body, EditedUtc = DateTime.UtcNow });
        m.Body = text;
        m.EditedUtc = DateTime.UtcNow;
        await Webhooks.QueueForCentreAsync(db, c.CentreId, "message.edited", MessageJson(m, 0), ct);
        await db.SaveChangesAsync(ct);
        return m;
    }

    public static object MessageJson(Message m, int attachments) => new
    {
        id = m.Id, conversation_id = m.ConversationId, assessor_id = m.AssessorId, from = m.SenderType, sender_name = m.SenderName,
        kind = m.Kind, body = m.Body, sent_via = m.SentVia, attachments, edited = m.EditedUtc, created = m.CreatedUtc,
    };

    // -----------------------------------------------------------------------------------------------------------
    // Enquiries (11.2): before a booking, to one assessor or up to [10] at once, each a separate private conversation
    // -----------------------------------------------------------------------------------------------------------

    public async Task<List<Conversation>> SendEnquiryAsync(Actor actor, Guid centreId, IReadOnlyList<Guid> assessorIds, string? body, string via, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        if (actor.Type != "partner" && actor.CentreId != centreId) throw ApiProblem.Forbidden("Only your own centre's staff can send its enquiries.");
        var ids = assessorIds.Distinct().ToList();
        var max = await settings.IntAsync(EnquiryMax, 10, ct);
        if (ids.Count == 0) throw ApiProblem.Invalid("Choose at least one assessor.");
        if (ids.Count > max) throw ApiProblem.Invalid($"An enquiry can go to up to {max} assessors at once.");
        if (string.IsNullOrWhiteSpace(body)) throw ApiProblem.Invalid("Type your enquiry, for example \"Are you free in March for Level 3 Adult Care observations?\".");
        Centre centre;
        using (DbScope.Use(DbScope.ForPlatform())) centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == centreId, ct);
        if (centre.SuspendedUtc is not null) throw ApiProblem.Conflict("Your centre's use of the marketplace is suspended. Speak to Ecordia.");
        List<Assessor> assessors;
        using (DbScope.Use(DbScope.ForPlatform())) assessors = await db.Assessors.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (assessors.Count != ids.Count) throw ApiProblem.NotFound("One of those assessors");
        foreach (var a in assessors)
        {
            if (!a.InSearch(DateTime.UtcNow) && !await db.Conversations.AnyAsync(c => c.CentreId == centreId && c.AssessorId == a.Id, ct))
                throw ApiProblem.Conflict($"{a.DisplayName} isn't taking enquiries at the moment.");
            if (await CannotContactAsync(centreId, a.Id, ct) is { } why) throw ApiProblem.Conflict($"{a.DisplayName}: {why}");
        }
        var batch = ids.Count > 1 ? new EnquiryBatch { Id = Guid.CreateVersion7(), CentreId = centreId, SentByAccountId = actor.AccountId, AssessorCount = ids.Count, CreatedUtc = DateTime.UtcNow } : null;
        if (batch is not null) db.EnquiryBatches.Add(batch);
        var list = new List<(Conversation C, Message M)>();
        foreach (var a in assessors)
        {
            var c = await GeneralAsync(centreId, a.Id, actor.AccountId, ct);
            list.Add((c, await AddMessageAsync(c, "centre", actor.AccountId, actor.Name, "enquiry", body, [], via, ct, batch?.Id)));
        }
        Audit.Add(db, actor.Type, actor.Name, "messaging.enquiry_sent", "centre", centreId.ToString(), $"{ids.Count} assessor(s)");
        await db.SaveChangesAsync(ct);
        foreach (var (c, m) in list) await AfterSendAsync(c, m, ct);
        return list.Select(x => x.C).ToList();
    }

    /// <summary>The enquiry's text, to start a booking request from it without retyping (centre side only).</summary>
    public async Task<(Guid AssessorId, string Text)> EnquiryForRequestAsync(Actor actor, Guid messageId, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == messageId && x.Kind == "enquiry", ct) ?? throw ApiProblem.NotFound("That enquiry");
        if (actor.CentreId != m.CentreId) throw ApiProblem.NotFound("That enquiry");
        return (m.AssessorId, m.Body);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Mute and report (11.6)
    // -----------------------------------------------------------------------------------------------------------

    public async Task MuteAsync(Actor actor, Guid conversationId, bool on, CancellationToken ct)
    {
        var c = await LoadAsync(actor, conversationId, ct);
        var acc = actor.AccountId ?? throw ApiProblem.Forbidden("Muting is for a person signed in.");
        var row = await db.ConversationMutes.FirstOrDefaultAsync(m => m.ConversationId == c.Id && m.AccountId == acc, ct);
        if (on && row is null) db.ConversationMutes.Add(new ConversationMute { ConversationId = c.Id, AccountId = acc, CentreId = c.CentreId, AssessorId = c.AssessorId, CreatedUtc = DateTime.UtcNow });
        if (!on && row is not null) db.ConversationMutes.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<MessageReport> ReportAsync(Actor actor, Guid messageId, string reason, string? detail, CancellationToken ct)
    {
        await RequireAsync(actor, ct);
        if (MessageRules.ReportReasons.All(r => r.Key != reason)) throw ApiProblem.Invalid("Choose abusive, threatening or illegal content. Ecordia doesn't get involved in disagreements about work, quality or payment.");
        var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == messageId, ct) ?? throw ApiProblem.NotFound("That message");
        await LoadAsync(actor, m.ConversationId, ct);
        var side = Side(actor);
        if (m.SenderType == side) throw ApiProblem.Conflict("You can report messages from the other side, not your own side's.");
        if (await db.MessageReports.AnyAsync(r => r.MessageId == m.Id && r.ReportedByAccountId == actor.AccountId && r.Status == "open", ct))
            throw ApiProblem.Conflict("You've already reported this message. Ecordia will look at it.");
        var r = new MessageReport
        {
            Id = Guid.CreateVersion7(), MessageId = m.Id, CentreId = m.CentreId, AssessorId = m.AssessorId, ReportedByAccountId = actor.AccountId,
            ReportedBySide = side, ReportedByName = actor.Name, Reason = reason, Detail = detail?.Trim() is { Length: > 0 } d ? (d.Length > 2000 ? d[..2000] : d) : null,
            Status = "open", CreatedUtc = DateTime.UtcNow,
        };
        db.MessageReports.Add(r);
        Audit.Add(db, actor.Type, actor.Name, "messaging.message_reported", "message", m.Id.ToString(), reason);
        await db.SaveChangesAsync(ct);
        await notify.ToEcordiaAsync($"Message reported: {MessageRules.ReportReasons.First(x => x.Key == reason).Label}",
            $"<p>A {side} reported a message as <strong>{EmailHtml.E(MessageRules.ReportReasons.First(x => x.Key == reason).Label.ToLowerInvariant())}</strong>.</p>", "/Platform/MessageReports", ct);
        return r;
    }

    /// <summary>Ecordia's moderation queue: open reports first, each with the message and the few before it.</summary>
    public async Task<List<ReportView>> ReportsAsync(bool open, CancellationToken ct)
    {
        var reports = await db.MessageReports.AsNoTracking().Where(r => open ? r.Status == "open" : r.Status == "closed").OrderByDescending(r => r.CreatedUtc).Take(200).ToListAsync(ct);
        var result = new List<ReportView>();
        foreach (var r in reports)
        {
            var m = await db.Messages.AsNoTracking().FirstAsync(x => x.Id == r.MessageId, ct);
            var before = await db.Messages.AsNoTracking().Where(x => x.ConversationId == m.ConversationId && x.Seq < m.Seq).OrderByDescending(x => x.Seq).Take(3).ToListAsync(ct);
            var centre = await db.Centres.AsNoTracking().Where(c => c.Id == r.CentreId).Select(c => c.Name).FirstAsync(ct);
            var assessor = await db.Assessors.AsNoTracking().Where(a => a.Id == r.AssessorId).Select(a => a.DisplayName).FirstAsync(ct);
            result.Add(new ReportView(r, m, centre, assessor, before.OrderBy(x => x.Seq).ToList()));
        }
        return result;
    }

    /// <summary>
    /// Ecordia acts on abuse and illegal content only: no action, a warning email to the sender, or suspending the
    /// sender's account (an assessor's profile, or a centre's use of the marketplace). Both sides' copies stay.
    /// </summary>
    public async Task HandleReportAsync(Guid reportId, string outcome, string? note, string by, CancellationToken ct)
    {
        var r = await db.MessageReports.FirstOrDefaultAsync(x => x.Id == reportId, ct) ?? throw ApiProblem.NotFound("That report");
        if (r.Status == "closed") throw ApiProblem.Conflict("That report has already been dealt with.");
        if (outcome is not ("no_action" or "warned" or "suspended")) throw ApiProblem.Invalid("Choose what to do.");
        var m = await db.Messages.AsNoTracking().FirstAsync(x => x.Id == r.MessageId, ct);
        r.Status = "closed"; r.Outcome = outcome; r.OutcomeNote = note?.Trim(); r.HandledBy = by; r.HandledUtc = DateTime.UtcNow;
        string? warnTo = null;
        if (m.SenderType == "assessor")
        {
            var a = await db.Assessors.FirstAsync(x => x.Id == m.AssessorId, ct);
            warnTo = await db.Accounts.Where(x => x.Id == a.AccountId).Select(x => x.Email).FirstAsync(ct);
            if (outcome == "suspended") { a.Status = AssessorStatus.Suspended; a.SuspendedReason = "A reported message (abuse or illegal content)"; }
        }
        else if (m.SenderType == "centre")
        {
            if (m.SenderAccountId is { } sa) warnTo = await db.Accounts.Where(x => x.Id == sa).Select(x => x.Email).FirstOrDefaultAsync(ct);
            if (outcome == "suspended") (await db.Centres.FirstAsync(x => x.Id == m.CentreId, ct)).SuspendedUtc = DateTime.UtcNow;
        }
        Audit.Add(db, "platform", by, "messaging.report_" + outcome, "message", m.Id.ToString(), note);
        await db.SaveChangesAsync(ct);
        if (outcome != "no_action" && warnTo is not null)
            await notify.SendAsync(warnTo, outcome == "warned" ? "A warning about a message you sent" : "Your use of Ecordia Assess is suspended",
                outcome == "warned"
                    ? "<p>A message you sent on Ecordia Assess was reported, and Ecordia found it broke the marketplace terms on abusive, threatening or illegal messages. Please keep messages professional: a further report may lead to your account being suspended.</p>"
                    : "<p>A message you sent on Ecordia Assess was reported, and Ecordia found it broke the marketplace terms on abusive, threatening or illegal messages, so your account is suspended. Bookings you already have carry on. Reply to this email to talk to Ecordia.</p>",
                null, null, ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Export (11.7): a PDF of the conversation with its booking steps, for either side's records, an EQA or Ofsted
    // -----------------------------------------------------------------------------------------------------------

    public async Task<(byte[] Pdf, string FileName)> ExportAsync(Actor actor, Guid conversationId, CancellationToken ct)
    {
        var t = await ThreadAsync(actor, conversationId, ct);
        var pdf = new SimplePdf();
        pdf.Heading(t.Booking is { } b ? $"Booking {b.Reference}: {b.Title}" : "Messages");
        pdf.Text($"{t.Centre.Name} and {t.Assessor.DisplayName}, through Ecordia Assess");
        pdf.Small($"Exported by {actor.Name} on {Uk.Local(DateTime.UtcNow):d MMMM yyyy, HH:mm} (UK time). Times are UK time. Every message, edit, read receipt, attachment, removal and block is kept.");
        pdf.Space();
        foreach (var i in t.Items)
        {
            if (i.Event is { } e) { pdf.Small($"{Uk.Local(e.CreatedUtc):d MMM yyyy HH:mm} · Booking step: {e.Text}"); pdf.Space(); continue; }
            var m = i.Message!;
            var who = m.SenderType == "system" ? "Automatic reply" : m.SenderType == "assessor" ? $"{t.Assessor.DisplayName} (assessor)" : $"{m.SenderName} ({t.Centre.Name})";
            pdf.Bold($"{who} · {Uk.Local(m.CreatedUtc):d MMM yyyy HH:mm}{(m.Kind == "enquiry" ? " · Enquiry" : "")}{(m.SentVia == "email" ? " · by email" : m.SentVia == "api" ? " · from the e-portfolio" : "")}");
            pdf.Text(m.Body);
            foreach (var ed in i.Edits) pdf.Small($"Edited {Uk.Local(m.EditedUtc ?? ed.EditedUtc):d MMM HH:mm}; before: {ed.PreviousBody}");
            foreach (var a in i.Attachments) pdf.Small($"Attachment: {a.FileName} ({a.Size / 1024.0:0} KB, {(a.ScanStatus == "clean" ? "virus-scanned" : "basic checks")})");
            if (i.SeenByOtherSide is { } s) pdf.Small($"Seen{(s.Side == "centre" ? $" by {s.ReaderName}" : "")} {Uk.Local(s.ReadUtc):d MMM HH:mm}");
            pdf.Space();
        }
        if (t.RemovedByCentre is { } rm) pdf.Small($"{t.Centre.Name} removed this assessor on {Uk.Local(rm.CreatedUtc):d MMM yyyy} ({(rm.Status == "pending" ? "waiting for bookings to close" : "read-only")}).");
        if (t.BlockedByAssessor is { } bl) pdf.Small($"{t.Assessor.DisplayName} blocked this centre on {Uk.Local(bl.CreatedUtc):d MMM yyyy} ({(bl.Status == "pending" ? "waiting for bookings to close" : "read-only")}).");
        Audit.Add(db, actor.Type, actor.Name, "messaging.exported", "conversation", conversationId.ToString());
        await db.SaveChangesAsync(ct);
        var name = t.Booking is { } bk ? $"messages-{bk.Reference}.pdf" : $"messages-{Safe(t.OtherName)}.pdf";
        return (pdf.ToBytes("Ecordia Assess · conversation export"), name);

        static string Safe(string s) => new(s.Where(ch => char.IsLetterOrDigit(ch) || ch == '-').Take(40).ToArray());
    }

    /// <summary>
    /// [DECISION] 11.7 as suggested: the booking thread goes to the peer-review IQA with names hidden ("the centre",
    /// "the assessor", staff as "Centre staff"). Message text is shown as written, so names typed in a message stay.
    /// </summary>
    public async Task<List<(string Who, DateTime Utc, string Text)>> ThreadForReviewerAsync(Guid bookingId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var c = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == bookingId, ct);
        if (c is null) return [];
        return (await db.Messages.AsNoTracking().Where(m => m.ConversationId == c.Id).OrderBy(m => m.Seq).ToListAsync(ct))
            .Select(m => (m.SenderType switch { "assessor" => "The assessor", "centre" => "Centre staff", _ => "Automatic reply" }, m.CreatedUtc, m.Body)).ToList();
    }

    // -----------------------------------------------------------------------------------------------------------
    // Alert preferences, push devices, away status (11.5, 11.9)
    // -----------------------------------------------------------------------------------------------------------

    public async Task<AlertSettings> AlertSettingsAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.NotificationPreferences.AsNoTracking().Where(p => p.AccountId == accountId).ToListAsync(ct);
        var e = rows.FirstOrDefault(r => r.Channel == "email");
        var p = rows.FirstOrDefault(r => r.Channel == "push");
        var devices = await db.PushSubscriptions.AsNoTracking().CountAsync(s => s.AccountId == accountId && s.RemovedUtc == null, ct);
        return new AlertSettings(e?.Frequency ?? "instant", p?.Frequency ?? "instant", e?.QuietFrom ?? p?.QuietFrom, e?.QuietUntil ?? p?.QuietUntil, devices);
    }

    public async Task SaveAlertSettingsAsync(Guid accountId, string emailFrequency, string pushFrequency, TimeOnly? quietFrom, TimeOnly? quietUntil, CancellationToken ct)
    {
        if (MessageRules.Frequencies.All(f => f.Key != emailFrequency) || MessageRules.Frequencies.All(f => f.Key != pushFrequency)) throw ApiProblem.Invalid("Choose how often for email and for push.");
        if (quietFrom is null != quietUntil is null) throw ApiProblem.Invalid("Give quiet hours a start and an end, or leave both empty.");
        if (quietFrom is { } qf && quietFrom == quietUntil) throw ApiProblem.Invalid("Quiet hours need different start and end times.");
        foreach (var (channel, freq) in new[] { ("email", emailFrequency), ("push", pushFrequency) })
        {
            var row = await db.NotificationPreferences.FirstOrDefaultAsync(p => p.AccountId == accountId && p.Channel == channel, ct);
            if (row is null) db.NotificationPreferences.Add(row = new NotificationPreference { AccountId = accountId, Channel = channel });
            row.Frequency = freq; row.QuietFrom = quietFrom; row.QuietUntil = quietUntil;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SubscribePushAsync(Guid accountId, string endpoint, string p256dh, string auth, string? userAgent, CancellationToken ct)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var u) || u.Scheme != "https") throw ApiProblem.Invalid("That isn't a push address.");
        if (B64Length(p256dh) != 65 || B64Length(auth) != 16) throw ApiProblem.Invalid("That push subscription isn't complete.");
        var row = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.AccountId == accountId && s.Endpoint == endpoint, ct);
        if (row is null) db.PushSubscriptions.Add(row = new PushSubscriptionRow { Id = Guid.CreateVersion7(), AccountId = accountId, Endpoint = endpoint, CreatedUtc = DateTime.UtcNow });
        row.P256dh = p256dh; row.Auth = auth; row.UserAgent = userAgent is { Length: > 300 } ua ? ua[..300] : userAgent; row.RemovedUtc = null;
        await db.SaveChangesAsync(ct);

        static int B64Length(string s) { try { return B64.FromUrl(s).Length; } catch (FormatException) { return 0; } }
    }

    public async Task UnsubscribePushAsync(Guid accountId, string? endpoint, CancellationToken ct)
    {
        foreach (var s in await db.PushSubscriptions.Where(s => s.AccountId == accountId && s.RemovedUtc == null && (endpoint == null || s.Endpoint == endpoint)).ToListAsync(ct))
            s.RemovedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Away (11.9): dates inclusive (UK), a short message for the auto-reply, and optionally paused for peer reviews.</summary>
    public async Task SetAwayAsync(Guid assessorId, DateOnly? from, DateOnly? until, string? message, bool pauseReviews, CancellationToken ct)
    {
        var a = await db.Assessors.FirstAsync(x => x.Id == assessorId, ct);
        if (from is null && until is null) { a.AwayFrom = a.AwayUntil = null; a.AwayMessage = null; a.AwayPausesReviews = false; }
        else
        {
            if (from is not { } f || until is not { } u) throw ApiProblem.Invalid("Give the first and last day you're away.");
            if (u < f) throw ApiProblem.Invalid("The last day can't be before the first.");
            if (u < Uk.Today(DateTime.UtcNow)) throw ApiProblem.Invalid("That's in the past.");
            if (u > f.AddYears(1)) throw ApiProblem.Invalid("Set an away period of up to a year.");
            if (message?.Trim() is { Length: > 500 }) throw ApiProblem.Invalid("Keep the away message to 500 characters.");
            a.AwayFrom = f; a.AwayUntil = u; a.AwayMessage = string.IsNullOrWhiteSpace(message) ? null : message.Trim(); a.AwayPausesReviews = pauseReviews && a.ReviewsDisputes;
        }
        // Each away status saved starts a fresh round of automatic replies: one per conversation while it lasts.
        await db.Conversations.Where(c => c.AssessorId == assessorId && c.AutoReplySentUtc != null).ExecuteUpdateAsync(u => u.SetProperty(c => c.AutoReplySentUtc, (DateTime?)null), ct);
        Audit.Add(db, "assessor", a.DisplayName, "assessor.away_set", "assessor", a.Id.ToString(), from is null ? "cleared" : $"{from:yyyy-MM-dd} to {until:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Alerts (jobs): emails after [5] minutes unread, grouped, one per conversation per [15] minutes; push; digests;
    // quiet hours hold email and push. Reply by email.
    // -----------------------------------------------------------------------------------------------------------

    private sealed record Pending(Conversation C, string ToSide, List<Message> Messages);

    public async Task<int> SendAlertsAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var after = await settings.IntAsync(EmailAfterMinutes, 5, ct);
        var gap = await settings.IntAsync(EmailGapMinutes, 15, ct);
        var since = now.AddDays(-7);
        // Unread on the receiving side, not an auto-reply, from the last week.
        var unread = await db.Messages.AsNoTracking()
            .Where(m => m.CreatedUtc >= since && m.Kind != "auto_reply"
                && !db.MessageReads.Any(r => r.MessageId == m.Id && r.Side == (m.SenderType == "assessor" ? "centre" : "assessor")))
            .OrderBy(m => m.Seq).Take(2000).ToListAsync(ct);
        if (unread.Count == 0) return 0;
        var convIds = unread.Select(m => m.ConversationId).Distinct().ToList();
        var convs = await db.Conversations.AsNoTracking().Where(c => convIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var pending = unread.GroupBy(m => (m.ConversationId, To: m.SenderType == "assessor" ? "centre" : "assessor"))
            .Select(g => new Pending(convs[g.Key.ConversationId], g.Key.To, g.ToList())).ToList();

        var centreIds = pending.Select(p => p.C.CentreId).Distinct().ToList();
        var assessorIds = pending.Select(p => p.C.AssessorId).Distinct().ToList();
        var centres = await db.Centres.AsNoTracking().Where(c => centreIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var assessors = await db.Assessors.AsNoTracking().Where(a => assessorIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var staff = await (from u in db.CentreUsers.AsNoTracking() join a in db.Accounts.AsNoTracking() on u.AccountId equals a.Id
                           where centreIds.Contains(u.CentreId) && u.Status == "active" && (u.CanMessage || u.Role == CentreRoles.Admin)
                           select new { u.CentreId, Account = a }).ToListAsync(ct);
        var assessorAccounts = await (from x in db.Assessors.AsNoTracking() join a in db.Accounts.AsNoTracking() on x.AccountId equals a.Id
                                      where assessorIds.Contains(x.Id) select new { x.Id, Account = a }).ToDictionaryAsync(x => x.Id, x => x.Account, ct);
        var people = staff.Select(s => s.Account.Id).Concat(assessorAccounts.Values.Select(a => a.Id)).Distinct().ToList();
        var prefs = await db.NotificationPreferences.Where(p => people.Contains(p.AccountId)).ToListAsync(ct);
        var alerts = await db.MessageAlerts.Where(a => convIds.Contains(a.ConversationId)).ToListAsync(ct);
        var mutes = (await db.ConversationMutes.AsNoTracking().Where(m => convIds.Contains(m.ConversationId)).Select(m => new { m.ConversationId, m.AccountId }).ToListAsync(ct))
            .Select(m => (m.ConversationId, m.AccountId)).ToHashSet();
        var devices = await db.PushSubscriptions.Where(s => people.Contains(s.AccountId) && s.RemovedUtc == null).ToListAsync(ct);
        var digests = new Dictionary<(Guid Account, string Channel), List<(Pending P, List<Message> New)>>();
        var sent = 0;

        foreach (var p in pending)
        {
            var recipients = p.ToSide == "centre"
                ? staff.Where(s => s.CentreId == p.C.CentreId).Select(s => s.Account).ToList()
                : assessorAccounts.TryGetValue(p.C.AssessorId, out var aa) ? [aa] : [];
            foreach (var person in recipients)
            {
                if (mutes.Contains((p.C.Id, person.Id))) continue;
                foreach (var channel in new[] { "email", "push" })
                {
                    if (channel == "push" && !devices.Any(d => d.AccountId == person.Id)) continue;
                    var pref = prefs.FirstOrDefault(x => x.AccountId == person.Id && x.Channel == channel);
                    var freq = pref?.Frequency ?? "instant";
                    if (freq == "off" || MessageRules.InQuietHours(pref?.QuietFrom, pref?.QuietUntil, now)) continue;
                    var alert = alerts.FirstOrDefault(a => a.ConversationId == p.C.Id && a.AccountId == person.Id && a.Channel == channel);
                    // Email waits [5] minutes in case it's read in the marketplace; push goes on the next run.
                    var wait = channel == "email" ? after : 0;
                    var fresh = p.Messages.Where(m => m.Seq > (alert?.CoveredSeq ?? 0) && m.SenderAccountId != person.Id && m.CreatedUtc <= now.AddMinutes(-wait)).ToList();
                    if (fresh.Count == 0) continue;
                    if (freq != "instant")
                    {
                        if (!digests.TryGetValue((person.Id, channel), out var list)) digests[(person.Id, channel)] = list = [];
                        list.Add((p, fresh));
                        continue;
                    }
                    if (!MessageRules.AlertDue("instant", alert?.LastSentUtc, now, channel == "email" ? gap : 1)) continue;
                    if (alert is null) { alert = new MessageAlert { ConversationId = p.C.Id, AccountId = person.Id, Channel = channel }; db.MessageAlerts.Add(alert); alerts.Add(alert); }
                    alert.CoveredSeq = fresh.Max(m => m.Seq);
                    alert.LastSentUtc = now;
                    var centre = centres[p.C.CentreId];
                    var assessor = assessors[p.C.AssessorId];
                    var from = p.ToSide == "centre" ? assessor.DisplayName : $"{centre.Name}";
                    var link = $"{Portal}/{(p.ToSide == "centre" ? "Centre" : "Assessor")}/Messages/{p.C.Id}";
                    if (channel == "email")
                    {
                        alert.ReplyToken ??= Secrets.NewToken(12)[..16].ToLowerInvariant().Replace('-', 'x').Replace('_', 'y');
                        await SendAlertEmailAsync(person, from, centre, fresh, link, alert.ReplyToken, ct);
                    }
                    else await PushAsync(devices.Where(d => d.AccountId == person.Id).ToList(), new PushMessage($"New message from {from}", centre.AlertsIncludeText ? Preview(fresh[^1].Body) : "Open Ecordia Assess to read it.", link), ct);
                    sent++;
                }
            }
        }

        // Hourly and daily round-ups: one email (or push) per person listing their conversations with new messages.
        foreach (var ((accountId, channel), list) in digests)
        {
            var pref = prefs.First(x => x.AccountId == accountId && x.Channel == channel);
            if (!MessageRules.AlertDue(pref.Frequency, pref.LastDigestUtc, now, gap)) continue;
            pref.LastDigestUtc = now;
            foreach (var (p, fresh) in list)
            {
                var alert = alerts.FirstOrDefault(a => a.ConversationId == p.C.Id && a.AccountId == accountId && a.Channel == channel);
                if (alert is null) { alert = new MessageAlert { ConversationId = p.C.Id, AccountId = accountId, Channel = channel }; db.MessageAlerts.Add(alert); alerts.Add(alert); }
                alert.CoveredSeq = fresh.Max(m => m.Seq);
                alert.LastSentUtc = now;
            }
            var side = list[0].P.ToSide;
            var link = $"{Portal}/{(side == "centre" ? "Centre" : "Assessor")}/Messages";
            var n = list.Sum(x => x.New.Count);
            if (channel == "push") { await PushAsync(devices.Where(d => d.AccountId == accountId).ToList(), new PushMessage($"{n} new message{(n == 1 ? "" : "s")}", "Open Ecordia Assess to read them.", link), ct); sent++; continue; }
            var to = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == accountId, ct);
            var rows = string.Join("", list.Select(x =>
                $"<li><a href=\"{Portal}/{(side == "centre" ? "Centre" : "Assessor")}/Messages/{x.P.C.Id}\">{EmailHtml.E(side == "centre" ? assessors[x.P.C.AssessorId].DisplayName : centres[x.P.C.CentreId].Name)}</a>: {x.New.Count} new</li>"));
            await notify.SendAsync(to.Email, $"Your {(pref.Frequency == "daily" ? "daily" : "hourly")} round-up: {n} new message{(n == 1 ? "" : "s")}",
                $"<p>New messages in Ecordia Assess:</p><ul>{rows}</ul><p class=\"muted\">You chose a round-up. Change it under Alerts.</p>", link, "Open your messages", ct);
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }

    private async Task SendAlertEmailAsync(Account to, string from, Centre centre, List<Message> fresh, string link, string token, CancellationToken ct)
    {
        var withText = centre.AlertsIncludeText;
        var body = withText
            ? string.Join("", fresh.TakeLast(5).Select(m => $"<p style=\"border-left:3px solid #c9d3dc;padding-left:10px;white-space:pre-wrap\"><strong>{EmailHtml.E(m.SenderType == "centre" ? m.SenderName : from)}</strong> · {Uk.Local(m.CreatedUtc):HH:mm}<br>{EmailHtml.E(m.Body)}</p>"))
            : $"<p>{EmailHtml.E(from)} sent you {(fresh.Count == 1 ? "a message" : $"{fresh.Count} messages")}. {EmailHtml.E(centre.Name)} keeps message text out of emails, so open Ecordia Assess to read {(fresh.Count == 1 ? "it" : "them")}.</p>";
        var replyTo = options.Value.ReplyDomain is { Length: > 0 } d ? $"r-{token}@{d}" : null;
        var html = EmailHtml.Wrap((replyTo is null ? "" : $"<p style=\"color:#555;font-size:13px\">{MessageRules.ReplyAboveLine}</p>")
            + $"<p>New message from <strong>{EmailHtml.E(from)}</strong> in Ecordia Assess.</p>{body}"
            + EmailHtml.Button(link, "Open the conversation")
            + (replyTo is null ? "" : "<p style=\"color:#555;font-size:13px\">You can reply to this email: your reply goes into the conversation. Replies are only accepted from this email address.</p>")
            + "<p style=\"color:#555;font-size:13px\">Learner evidence should be shared through the booking's evidence access, not in messages. Change how often you get these under Alerts.</p>");
        try { await email.SendAsync(new EmailMessage(to.Email, $"New message from {from}", html, link, replyTo), ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Message alert to {To} failed", to.Email); }
    }

    private async Task PushAsync(List<PushSubscriptionRow> to, PushMessage message, CancellationToken ct)
    {
        foreach (var s in to)
        {
            try { if (!await push.SendAsync(s, message, ct)) s.RemovedUtc = DateTime.UtcNow; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { s.LastErrorUtc = DateTime.UtcNow; log.LogWarning(e, "Push failed"); }
        }
    }

    /// <summary>
    /// A reply by email (SendGrid Inbound Parse): the token in the reply-to address names the conversation and person;
    /// only accepted from that person's registered address, still allowed to message, in a conversation not read-only.
    /// </summary>
    public async Task<string> ReceiveEmailAsync(string toAddress, string fromAddress, string text, IReadOnlyList<Upload> attachments, CancellationToken ct)
    {
        var token = System.Text.RegularExpressions.Regex.Match(toAddress ?? "", @"r-([a-z0-9]{16})@", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
        if (token.Length == 0) return "no token";
        var alert = await db.MessageAlerts.AsNoTracking().FirstOrDefaultAsync(a => a.ReplyToken == token, ct);
        if (alert is null) return "unknown token";
        var account = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == alert.AccountId, ct);
        var sender = System.Text.RegularExpressions.Regex.Match(fromAddress ?? "", @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+").Value;
        if (!string.Equals(Secrets.NormaliseEmail(sender), account.Email, StringComparison.OrdinalIgnoreCase))
        {
            Audit.Add(db, "email", sender, "messaging.email_reply_refused", "conversation", alert.ConversationId.ToString(), "not the registered address");
            await db.SaveChangesAsync(ct);
            return "wrong sender";
        }
        var c = await db.Conversations.AsNoTracking().FirstAsync(x => x.Id == alert.ConversationId, ct);
        Actor actor;
        var assessorId = await db.Assessors.AsNoTracking().Where(a => a.AccountId == account.Id && a.Id == c.AssessorId).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (assessorId is { } aid) actor = Actor.OfAssessor(account, aid);
        else if (await CentreUserCanMessageAsync(c.CentreId, account.Id, ct)) actor = Actor.Centre(account, c.CentreId);
        else return "not allowed";
        var body = MessageRules.StripEmailReply(text);
        try
        {
            using var _ = DbScope.Use(actor.Type == "assessor" ? DbScope.ForAssessor(c.AssessorId) : DbScope.ForCentre(c.CentreId));
            await SendAsync(actor, c.Id, body, attachments, "email", ct);
            return "posted";
        }
        catch (ApiProblem p)
        {
            db.ChangeTracker.Clear();
            await notify.SendAsync(account.Email, "Your reply wasn't added to the conversation", $"<p>{EmailHtml.E(p.Detail ?? p.Title)}</p>", $"{Portal}/{(actor.Type == "assessor" ? "Assessor" : "Centre")}/Messages/{c.Id}", "Open the conversation", ct);
            return "refused";
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Average reply time (11.9) and how long messages are kept (11.7)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Median working hours to a first reply, over the last [90] days, for every assessor with conversations.</summary>
    public async Task<int> RefreshReplyStatsAsync(CancellationToken ct)
    {
        var days = await settings.IntAsync(ReplyDays, 90, ct);
        var since = DateTime.UtcNow.AddDays(-days);
        var rows = await db.Conversations.AsNoTracking().Where(c => c.FirstCentreMessageUtc != null && c.FirstCentreMessageUtc >= since && c.FirstReplyUtc != null)
            .Select(c => new { c.AssessorId, From = c.FirstCentreMessageUtc!.Value, To = c.FirstReplyUtc!.Value }).ToListAsync(ct);
        var byAssessor = rows.GroupBy(r => r.AssessorId).ToDictionary(g => g.Key, g => g.Select(r => MessageRules.WorkingHoursBetween(r.From, r.To)).ToList());
        var n = 0;
        foreach (var a in await db.Assessors.Where(a => byAssessor.Keys.Contains(a.Id) || a.ReplyConversations > 0).ToListAsync(ct))
        {
            var list = byAssessor.GetValueOrDefault(a.Id) ?? [];
            a.ReplyMedianHours = MessageRules.Median(list);
            a.ReplyConversations = list.Count;
            a.ReplyStatsUtc = DateTime.UtcNow;
            n++;
        }
        await db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>[DECISION] 11.7: a conversation is deleted, with everything in it, once neither it nor any booking between the same centre and assessor has changed for [6] years.</summary>
    public async Task<int> ApplyRetentionAsync(CancellationToken ct)
    {
        var years = await settings.IntAsync(RetentionYears, 6, ct);
        var cutoff = DateTime.UtcNow.AddYears(-years);
        var ids = await db.Conversations.Where(c => (c.LastMessageUtc ?? c.CreatedUtc) < cutoff
                && !db.Bookings.Any(b => b.CentreId == c.CentreId && b.AssessorId == c.AssessorId && b.UpdatedUtc >= cutoff)
                && !db.Conversations.Any(o => o.CentreId == c.CentreId && o.AssessorId == c.AssessorId && (o.LastMessageUtc ?? o.CreatedUtc) >= cutoff))
            .Select(c => c.Id).Take(100).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        var messageIds = db.Messages.Where(m => ids.Contains(m.ConversationId)).Select(m => m.Id);
        var fileIds = await db.MessageAttachments.Where(a => messageIds.Contains(a.MessageId)).Select(a => a.FileId).ToListAsync(ct);
        await db.MessageAlerts.Where(a => ids.Contains(a.ConversationId)).ExecuteDeleteAsync(ct);
        await db.ConversationMutes.Where(a => ids.Contains(a.ConversationId)).ExecuteDeleteAsync(ct);
        await db.MessageReads.Where(r => messageIds.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.MessageEdits.Where(r => messageIds.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.MessageReports.Where(r => messageIds.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.MessageAttachments.Where(r => messageIds.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.Files.Where(f => fileIds.Contains(f.Id)).ExecuteDeleteAsync(ct);
        await db.Messages.Where(m => ids.Contains(m.ConversationId)).ExecuteDeleteAsync(ct);
        await db.Conversations.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync(ct);
        Audit.Add(db, "system", "Ecordia Assess", "messaging.retention_deleted", null, null, $"{ids.Count} conversation(s) older than {years} years");
        await db.SaveChangesAsync(ct);
        return ids.Count;
    }

    /// <summary>An attachment, for the conversation's two sides only.</summary>
    public async Task<StoredFile> OpenAttachmentAsync(Actor actor, Guid attachmentId, CancellationToken ct)
    {
        var a = await db.MessageAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId, ct) ?? throw ApiProblem.NotFound("That file");
        var m = await db.Messages.AsNoTracking().FirstAsync(x => x.Id == a.MessageId, ct);
        await LoadAsync(actor, m.ConversationId, ct);
        using var _ = DbScope.Use(DbScope.ForPlatform());
        return await db.Files.AsNoTracking().FirstAsync(f => f.Id == a.FileId, ct);
    }
}
