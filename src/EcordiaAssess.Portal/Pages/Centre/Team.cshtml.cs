using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

public sealed class TeamModel(AssessDb db, CentreService centres) : CentrePage(db)
{
    public List<(CentreUser User, Account Account)> People { get; private set; } = [];
    public string[] Help => ["Add and Remove: only your centre's admins manage the team.", "Let them message or Stop messaging: only your centre's admins choose who can message assessors."];

    public async Task OnGetAsync(CancellationToken ct) =>
        People = (await (from u in Db.CentreUsers.AsNoTracking() join a in Db.Accounts.AsNoTracking() on u.AccountId equals a.Id
                         where u.CentreId == Centre.Id && u.Status == "active" orderby u.Role, a.FirstName select new { u, a }).ToListAsync(ct))
            .Select(x => (x.u, x.a)).ToList();

    public Task<IActionResult> OnPostAddAsync(string email, string firstName, string lastName, string role, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await centres.AddPersonAsync(Centre.Id, email, firstName, lastName, role, Session.Actor, ct);
        return Done($"{firstName} {lastName} added. They sign in with {email}.");
    });

    public Task<IActionResult> OnPostMessagingAsync(Guid userId, bool on, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await centres.SetCanMessageAsync(Centre.Id, userId, on, Session.Actor, ct);
        return Done(on ? "They can now see and reply in your centre's messages." : "They can no longer see or send your centre's messages.", "/Centre/Team", "Team");
    });

    public Task<IActionResult> OnPostRemoveAsync(Guid userId, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await centres.RemovePersonAsync(Centre.Id, userId, Session.Actor, ct);
        return Done("Removed from the team.");
    });
}
