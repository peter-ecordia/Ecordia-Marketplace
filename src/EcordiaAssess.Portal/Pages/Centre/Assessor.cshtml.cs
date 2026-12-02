using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

public sealed class AssessorProfileModel(AssessDb db, CentreService centres, MessagingService messaging, SettingsService settings) : CentrePage(db)
{
    public AssessorCard Card { get; private set; } = null!;
    public string Email { get; private set; } = "";
    public bool Bookable { get; private set; }
    public bool ContactShared { get; private set; }
    public bool VerifiedByUs { get; private set; }
    public bool Favourite { get; private set; }
    public List<Qualification> Qualifications { get; private set; } = [];
    public List<ComplianceDocument> Documents { get; private set; } = [];
    public List<Rating> Comments { get; private set; } = [];
    /// <summary>Messaging (section 11): the pair's general thread, a removal by this centre, a block by the assessor, reply time.</summary>
    public Guid? GeneralId { get; private set; }
    public ConversationBlock? Removed { get; private set; }
    public ConversationBlock? Blocked { get; private set; }
    public int ReplyMin { get; private set; } = 5;
    public bool OpenBookings { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var a = await Db.Assessors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        Favourite = await Db.CentreFavourites.AsNoTracking().AnyAsync(f => f.CentreId == Centre.Id && f.AssessorId == id, ct);
        // Suspended or never-paid profiles aren't shown, except to a centre that has booked them or kept them as a favourite.
        if (a is null || (a.Status is Core.AssessorStatus.Unpaid or Core.AssessorStatus.Suspended && !Favourite && !await Db.Bookings.AsNoTracking().AnyAsync(b => b.AssessorId == id, ct))) return NotFound();
        Card = (await centres.CardsAsync([a], ct))[0];
        Email = await Db.Accounts.AsNoTracking().Where(x => x.Id == a.AccountId).Select(x => x.Email).FirstAsync(ct);
        Bookable = a.InSearch(DateTime.UtcNow);
        ContactShared = await centres.ContactSharedAsync(Centre.Id, id, ct);
        if (CanMessage) GeneralId = await Db.Conversations.AsNoTracking().Where(c => c.AssessorId == id && c.Kind == "general").Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        (Removed, Blocked) = await messaging.BlocksAsync(Centre.Id, id, ct);
        ReplyMin = await settings.IntAsync(MessagingService.ReplyMin, 5, ct);
        OpenBookings = await Db.Bookings.AsNoTracking().AnyAsync(b => b.AssessorId == id && Core.BookingStatus.Open.Contains(b.Status), ct);
        VerifiedByUs = await Db.Verifications.AsNoTracking().AnyAsync(v => v.AssessorId == id && v.CentreId == Centre.Id, ct);
        Qualifications = await Db.Qualifications.AsNoTracking().Where(q => q.AssessorId == id).ToListAsync(ct);
        Documents = await Db.ComplianceDocuments.AsNoTracking().Where(d => d.AssessorId == id).OrderBy(d => d.Kind).ToListAsync(ct);
        using (DbScope.Use(DbScope.ForPlatform()))
            Comments = await Db.Ratings.AsNoTracking().Where(r => r.AssessorId == id && r.From == "centre" && r.Comment != null && r.Comment != "").OrderByDescending(r => r.CreatedUtc).Take(10).ToListAsync(ct);
        return Page();
    }

    public Task<IActionResult> OnPostVerifyAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await centres.VerifyAsync(Centre.Id, id, Session.Actor, ct);
        return Done("Thanks: your centre's check is recorded on the assessor's profile.", null, null, null, new { id });
    }, new { id });

    /// <summary>Why a button isn't showing ("Can't find a button?").</summary>
    public List<string> ButtonHelp()
    {
        var list = new List<string>();
        if (!CanMessage) list.Add("Send an enquiry, Messages and Remove this assessor: your centre's admin hasn't given you messaging. They can turn it on for you on the Team page.");
        if (Blocked is { Status: "active" }) list.Add("Request a quote and Send an enquiry: this assessor isn't taking enquiries or requests from your centre.");
        if (Removed is { Status: "active" }) list.Add("Request a quote and Send an enquiry: your centre removed this assessor. Restore them to contact them again.");
        if (!Bookable) list.Add("Request a quote: this assessor isn't taking bookings at the moment.");
        return list;
    }

    /// <summary>Remove (11.6): they can't message the centre and drop out of its searches; waits while bookings are open.</summary>
    public Task<IActionResult> OnPostRemoveAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        var row = await messaging.BlockAsync(Session.Actor, Centre.Id, id, ct);
        var name = await centres.AssessorNameAsync(id, ct);
        return Done(row.Status == "pending" ? $"{name} will be removed when all your bookings with them close." : $"{name} is removed: they can't message your centre and won't show in your searches.", null, null, null, new { id });
    }, new { id });

    public Task<IActionResult> OnPostRestoreAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await messaging.LiftAsync(Session.Actor, Centre.Id, id, ct);
        return Done($"{await centres.AssessorNameAsync(id, ct)} is restored.", null, null, null, new { id });
    }, new { id });

    public Task<IActionResult> OnPostReportAsync(Guid id, string reason, string detail, CancellationToken ct) => Try(async () =>
    {
        await centres.ReportProblemAsync(Centre.Id, id, reason, detail, Session.Actor, ct);
        return Done("Sent to Ecordia. We'll look into it and may suspend the badge or profile while we do.", null, null, null, new { id });
    }, new { id });
}
