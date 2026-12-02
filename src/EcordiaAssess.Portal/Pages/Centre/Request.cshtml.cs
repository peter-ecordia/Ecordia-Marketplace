using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

/// <summary>A request for a quote (spec 5.2). A problem re-draws the form with everything typed still in it.</summary>
public sealed class RequestModel(AssessDb db, BookingService bookings, SettingsService settings, MessagingService messaging) : CentrePage(db)
{
    public Data.Assessor Assessor { get; private set; } = null!;
    public List<RegisterEntry> Skills { get; private set; } = [];
    public int RespondHours { get; private set; }
    public bool Connected { get; private set; }
    /// <summary>Why this centre can't send a request (it removed the assessor, or the assessor blocked it: section 11.6).</summary>
    public string? CannotContact { get; private set; }
    /// <summary>Filled from an enquiry ("Turn into a booking request", section 11.2).</summary>
    public bool FromEnquiry { get; private set; }

    public sealed class EvidenceRow
    {
        public string? Title { get; set; }
        public string? LearnerRef { get; set; }
        public string? ViewUrl { get; set; }
    }

    public sealed class InputModel
    {
        public string? Title { get; set; }
        public string? Skill { get; set; }
        public string Mode { get; set; } = "remote";
        public string? Location { get; set; }
        public DateOnly? WantedBy { get; set; }
        public int Learners { get; set; } = 1;
        public string? Details { get; set; }
        public List<EvidenceRow> Evidence { get; set; } = [];
        public bool AllowAdding { get; set; }
        public List<string> AddTypes { get; set; } = [];
        public string DocKind { get; set; } = "guidance";
    }

    [BindProperty] public InputModel Input { get; set; } = new();

    private async Task<bool> LoadAsync(Guid id, CancellationToken ct)
    {
        var a = await Db.Assessors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null || !a.InSearch(DateTime.UtcNow)) return false;
        Assessor = a;
        Skills = await (from s in Db.AssessorSkills.AsNoTracking() join r in Db.Register.AsNoTracking() on new { s.Kind, s.Code } equals new { r.Kind, r.Code }
                        where s.AssessorId == id orderby r.Title select r).ToListAsync(ct);
        RespondHours = (await settings.TimesAsync(ct)).RespondHours;
        Connected = await Db.CentreConnections.AsNoTracking().AnyAsync(c => c.CentreId == Centre.Id && c.ConnectedUtc != null && c.RevokedUtc == null, ct);
        CannotContact = await messaging.CannotContactAsync(Centre.Id, id, ct);
        while (Input.Evidence.Count < 6) Input.Evidence.Add(new EvidenceRow());
        return true;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, string? skill, Guid? enquiry, CancellationToken ct)
    {
        Input.Skill = skill;
        if (!await LoadAsync(id, ct)) return NotFound();
        if (enquiry is { } e)
        {
            try
            {
                var (assessorId, text) = await messaging.EnquiryForRequestAsync(Session.Actor, e, ct);
                if (assessorId == id) { Input.Details = text; FromEnquiry = true; }
            }
            catch (ApiProblem) { }
        }
        if (!Assessor.Remote) Input.Mode = "in_person";
        return Page();
    }

    public Task<IActionResult> OnPostAsync(Guid id, IFormFile? doc, CancellationToken ct) => TryKeep(async () =>
    {
        var i = Input;
        var parts = string.IsNullOrEmpty(i.Skill) ? null : i.Skill.Split(':', 2);
        var items = i.Evidence.Where(e => !string.IsNullOrWhiteSpace(e.Title))
            .Select(e => new EvidenceInput(e.Title!, null, string.IsNullOrWhiteSpace(e.LearnerRef) ? null : e.LearnerRef.Trim(), string.IsNullOrWhiteSpace(e.ViewUrl) ? null : e.ViewUrl.Trim())).ToList();
        var upload = ToUpload(doc);
        var b = await bookings.RequestAsync(Session.Actor, Centre.Id, new BookingRequest(id, i.Title ?? "", i.Details, parts?[0], parts?.ElementAtOrDefault(1), i.Mode,
            i.Location, i.WantedBy, i.Learners, i.AllowAdding, i.AddTypes, items), ct);
        if (upload is not null) await bookings.AttachDocumentAsync(Session.Actor, b.Id, i.DocKind, upload.FileName, upload, ct);
        Flash = $"Request {b.Reference} sent. The assessor has until {b.RespondByUtc.ToLocalTime():dddd d MMMM, HH:mm} to quote.";
        return Redirect($"/Centre/Bookings/{b.Id}");
    }, async () => await LoadAsync(id, ct));
}
