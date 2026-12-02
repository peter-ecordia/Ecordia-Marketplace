using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

/// <summary>A pre-booking enquiry (section 11.2) to one assessor or up to [10] at once, each a separate private conversation.</summary>
public sealed class EnquiryModel(AssessDb db, MessagingService messaging, SettingsService settings) : CentrePage(db)
{
    public List<Data.Assessor> Chosen { get; private set; } = [];
    public int Max { get; private set; } = 10;
    public bool TooMany { get; private set; }
    public string? Body { get; private set; }

    protected override async Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context)
    {
        await base.LoadAsync(context);
        if (!CanMessage)
        {
            TempData["FlashError"] = "Your centre's admin hasn't given you messaging, so you can't send enquiries. Ask them to turn it on for you on the Team page.";
            return Redirect("/Centre/Search");
        }
        Max = await settings.IntAsync(MessagingService.EnquiryMax, 10);
        return null;
    }

    public async Task OnGetAsync(List<Guid> ids, CancellationToken ct) => await LoadChosenAsync(ids, ct);

    private async Task LoadChosenAsync(List<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        TooMany = distinct.Count > Max;
        var take = distinct.Take(Max).ToList();
        var found = await Db.Assessors.AsNoTracking().Where(a => take.Contains(a.Id)).ToListAsync(ct);
        Chosen = take.Select(id => found.FirstOrDefault(a => a.Id == id)).Where(a => a is not null).Select(a => a!).ToList();
    }

    public async Task<IActionResult> OnPostAsync(List<Guid> ids, string? body, CancellationToken ct)
    {
        try
        {
            var list = await messaging.SendEnquiryAsync(Session.Actor, Centre.Id, ids, body, "web", ct);
            if (list.Count == 1) return Done("Enquiry sent. You'll see the reply here and get an alert.", null, null, "/Centre/Messages/Thread", new { id = list[0].Id });
            return Done($"Enquiry sent to {list.Count} assessors, each as a separate conversation.", "/Centre/Messages?show=general", "See them in Messages", "/Centre/Messages/Index");
        }
        catch (ApiProblem p)
        {
            Db.ChangeTracker.Clear();
            TempData["FlashError"] = p.Detail ?? p.Title;
            Body = body;
            await LoadChosenAsync(ids, ct);
            return Page();
        }
    }
}
