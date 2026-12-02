using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

public sealed class SearchModel(AssessDb db, CentreService centres) : CentrePage(db)
{
    public List<RegisterEntry> Register { get; private set; } = [];
    public List<AssessorCard> Results { get; private set; } = [];
    public string? Skill { get; private set; }
    public string? Q { get; private set; }
    public string? Mode { get; private set; }
    public string? Max { get; private set; }
    public string Sort { get; private set; } = "rating";
    public bool VerifiedOnly { get; private set; }
    public bool FavouritesOnly { get; private set; }
    public HashSet<Guid> Favourites { get; private set; } = [];

    public async Task OnGetAsync(string? skill, string? q, string? mode, string? max, string? sort, bool verified, bool fav, CancellationToken ct)
    {
        (Skill, Q, Mode, Max, Sort, VerifiedOnly) = (string.IsNullOrEmpty(skill) ? null : skill, q, mode, max, sort ?? "rating", verified);
        FavouritesOnly = fav;
        Favourites = await centres.FavouriteIdsAsync(Centre.Id, ct);
        // Only codes some assessor has chosen, so the list stays short.
        Register = await Db.Register.AsNoTracking().Where(r => !r.Retired && Db.AssessorSkills.Any(s => s.Kind == r.Kind && s.Code == r.Code)).OrderBy(r => r.Title).ToListAsync(ct);
        var parts = Skill?.Split(':', 2);
        Results = await centres.SearchAsync(new SearchFilter(parts?[0], parts?.ElementAtOrDefault(1), q, mode, verified, Money.Parse(max), Sort, fav ? Centre.Id : null), ct);
    }
}
