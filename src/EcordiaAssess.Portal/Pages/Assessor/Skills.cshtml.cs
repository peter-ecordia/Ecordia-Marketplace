using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class SkillsModel(AssessDb db, AssessorService assessors) : AssessorPage(db)
{
    public string Kind { get; private set; } = "standard";
    public string? Q { get; private set; }
    public List<RegisterEntry> List { get; private set; } = [];
    public HashSet<string> Chosen { get; private set; } = [];

    public async Task OnGetAsync(string? kind, string? q, CancellationToken ct)
    {
        Kind = kind == "aim" ? "aim" : "standard";
        Q = q;
        Chosen = (await Db.AssessorSkills.AsNoTracking().Where(s => s.AssessorId == Assessor.Id && s.Kind == Kind).Select(s => s.Code).ToListAsync(ct)).ToHashSet();
        var query = Db.Register.AsNoTracking().Where(r => r.Kind == Kind && (!r.Retired || Chosen.Contains(r.Code)));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.Title.Contains(q) || r.Code.Contains(q));
        List = await query.OrderByDescending(r => Chosen.Contains(r.Code)).ThenBy(r => r.Title).Take(200).ToListAsync(ct);
    }

    public Task<IActionResult> OnPostAsync(string kind, List<string> codes, CancellationToken ct) => Try(async () =>
    {
        await assessors.SetSkillsAsync(Assessor, kind, codes, ct);
        return Done("Saved. Centres searching for these will find you.", "/Assessor", "See your dashboard", null, new { kind });
    }, new { kind });
}
