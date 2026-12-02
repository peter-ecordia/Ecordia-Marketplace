using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Centre;

/// <summary>The centre's favourite assessors (DB 005): one list for the whole team, so anyone can book them quickly.</summary>
public sealed class FavouritesModel(AssessDb db, CentreService centres) : CentrePage(db)
{
    public List<FavouriteView> List { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => List = await centres.FavouritesAsync(Centre.Id, ct);

    /// <summary>Why a button isn't showing ("Can't find a button?").</summary>
    public List<string> ButtonHelp() => List.Any(f => !f.Bookable)
        ? ["Request a quote isn't shown for a favourite who isn't taking bookings at the moment (hidden from search, listing not paid, or suspended). They stay on your list."]
        : [];

    /// <summary>Add or remove a favourite from any page, then go back to the same page and card.</summary>
    public async Task<IActionResult> OnPostToggleAsync(Guid id, bool on, string? back, CancellationToken ct)
    {
        var to = !string.IsNullOrEmpty(back) && Url.IsLocalUrl(back) && back.StartsWith("/Centre", StringComparison.OrdinalIgnoreCase) ? back : "/Centre/Favourites";
        try
        {
            var name = await centres.AssessorNameAsync(id, ct);
            if (on) await centres.AddFavouriteAsync(Centre.Id, id, Session.Actor, ct);
            else await centres.RemoveFavouriteAsync(Centre.Id, id, Session.Actor, ct);
            Flash = on ? $"{name} is in your favourites." : $"{name} is no longer one of your favourites.";
            (FlashLink, FlashLinkText) = on ? ("/Centre/Favourites#a-" + id, "See your favourites") : ($"/Centre/Assessor/{id}", $"Open {name}'s profile");
        }
        catch (ApiProblem e) { FlashError = e.Message; }
        return Redirect(to + (to.Contains('#') ? "" : "#a-" + id));
    }
}
