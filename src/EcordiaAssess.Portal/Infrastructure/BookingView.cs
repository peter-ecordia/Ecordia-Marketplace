using EcordiaAssess.Core;
using EcordiaAssess.Data;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>Everything a booking page shows, loaded within the person's own scope (row-level security applies).</summary>
public sealed class BookingView
{
    public Booking Booking { get; init; } = null!;
    public Centre Centre { get; init; } = null!;
    public Data.Assessor Assessor { get; init; } = null!;
    public Account AssessorAccount { get; init; } = null!;
    public Account? Requester { get; init; }
    public RegisterEntry? Skill { get; init; }
    public List<Quote> Quotes { get; init; } = [];
    public List<BookingEvidence> Evidence { get; init; } = [];
    public List<BookingDocument> Documents { get; init; } = [];
    public List<BookingEvent> Events { get; init; } = [];
    public List<BookingResult> Results { get; init; } = [];
    public BookingQuery? Query { get; init; }
    public List<Rating> Ratings { get; init; } = [];
    public List<Invoice> Invoices { get; init; } = [];
    public int EvidenceViews { get; init; }
    /// <summary>database/003: the latest dispute, and what both sides told the IQA.</summary>
    public Dispute? Dispute { get; init; }
    public List<DisputeStatement> Statements { get; init; } = [];
    public int DisputeFeePence { get; init; }

    public Quote? Current => Quotes.OrderByDescending(q => q.Version).FirstOrDefault();
    public Quote? Approved => Quotes.Where(q => q.Status == "approved").OrderByDescending(q => q.Version).FirstOrDefault();
    public Quote? PendingChange => Booking.Status == BookingStatus.ChangeRequested ? Current : null;
    /// <summary>Contact details are shared once the booking is confirmed (spec 9).</summary>
    public bool ContactShared => Booking.ApprovedUtc is not null;
    public List<BookingDocument> Guidance => Documents.Where(d => d.Kind != "receipt").ToList();
    public List<BookingDocument> Receipts => Documents.Where(d => d.Kind == "receipt").ToList();

    public static async Task<BookingView?> LoadAsync(AssessDb db, Guid id, CancellationToken ct)
    {
        var b = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return null;
        var assessor = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == b.AssessorId, ct);
        var dispute = await db.Disputes.AsNoTracking().Where(d => d.BookingId == id).OrderByDescending(d => d.CreatedUtc).FirstOrDefaultAsync(ct);
        return new BookingView
        {
            Booking = b,
            Centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == b.CentreId, ct),
            Assessor = assessor,
            AssessorAccount = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == assessor.AccountId, ct),
            Requester = b.RequestedBy is { } r ? await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == r, ct) : null,
            Skill = b.SkillCode is null ? null : await db.Register.AsNoTracking().FirstOrDefaultAsync(x => x.Kind == b.SkillKind && x.Code == b.SkillCode, ct),
            Quotes = await db.Quotes.AsNoTracking().Include(q => q.Lines).Where(q => q.BookingId == id).OrderBy(q => q.Version).ToListAsync(ct),
            Evidence = await db.BookingEvidence.AsNoTracking().Where(e => e.BookingId == id).OrderBy(e => e.SortOrder).ToListAsync(ct),
            Documents = await db.BookingDocuments.AsNoTracking().Where(d => d.BookingId == id).OrderBy(d => d.CreatedUtc).ToListAsync(ct),
            Events = await db.BookingEvents.AsNoTracking().Where(e => e.BookingId == id).OrderByDescending(e => e.Id).ToListAsync(ct),
            Results = await db.BookingResults.AsNoTracking().Where(r => r.BookingId == id).OrderBy(r => r.Round).ToListAsync(ct),
            Query = await db.BookingQueries.AsNoTracking().Where(q => q.BookingId == id).OrderByDescending(q => q.CreatedUtc).FirstOrDefaultAsync(ct),
            Ratings = await db.Ratings.AsNoTracking().Where(r => r.BookingId == id).ToListAsync(ct),
            Invoices = await db.Invoices.AsNoTracking().Where(i => i.BookingId == id).OrderBy(i => i.Number).ToListAsync(ct),
            EvidenceViews = await db.AccessLogs.AsNoTracking().CountAsync(l => l.BookingId == id && l.What == "evidence", ct),
            Dispute = dispute,
            Statements = dispute is null ? [] : await db.DisputeStatements.AsNoTracking().Where(s => s.DisputeId == dispute.Id).OrderBy(s => s.CreatedUtc).ToListAsync(ct),
            DisputeFeePence = await db.Settings.AsNoTracking().Where(s => s.Key == SettingsService.DisputeFee).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } f && int.TryParse(f, out var fee) ? fee : 2500,
        };
    }

    public static string Stars(int n) => new string('★', n) + new string('☆', 5 - n);
}
