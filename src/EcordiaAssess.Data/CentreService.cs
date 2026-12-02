using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Data;

public sealed record CentreSignUp(string Email, string FirstName, string LastName, string CentreName, string Kind, string? Ukprn, string? Postcode, bool AcceptTerms);

/// <summary>FavouritesOf: only that centre's favourites.</summary>
/// <summary>ForCentre: hides assessors that centre has removed (11.6). ReplyWithinHours: average reply time filter (11.9).</summary>
public sealed record SearchFilter(string? Kind, string? Code, string? Text, string? Mode, bool VerifiedOnly, int? MaxHourlyPence, string Sort = "rating", Guid? FavouritesOf = null,
    Guid? ForCentre = null, int? ReplyWithinHours = null);

public sealed record FavouriteView(AssessorCard Card, bool Bookable, string? AddedBy, DateTime AddedUtc);

public sealed record AssessorCard(Assessor Assessor, IReadOnlyList<RegisterEntry> Skills, int Qualifications, int Expired, int Completed, IReadOnlyList<CustomSkill>? Custom = null);

/// <summary>
/// Centres (spec 4, 5 and 10): sign-up, their team, partner connections, verifying assessors, reporting problems.
/// And searching for assessors.
/// </summary>
public sealed class CentreService(AssessDb db, Notifier notify)
{
    public async Task<(Account Account, Centre Centre)> SignUpAsync(CentreSignUp s, CancellationToken ct)
    {
        var email = Secrets.NormaliseEmail(s.Email);
        if (string.IsNullOrWhiteSpace(s.FirstName) || string.IsNullOrWhiteSpace(s.LastName)) throw ApiProblem.Invalid("Enter your first and last name.");
        if (string.IsNullOrWhiteSpace(s.CentreName)) throw ApiProblem.Invalid("Enter your centre's name.");
        if (CentreKinds.All.All(k => k.Key != s.Kind)) throw ApiProblem.Invalid("Choose what kind of centre you are.");
        if (s.Ukprn is { Length: > 0 } u && !System.Text.RegularExpressions.Regex.IsMatch(u.Trim(), "^1[0-9]{7}$")) throw ApiProblem.Invalid("A UKPRN is 8 digits starting with 1. Leave it empty if you don't have one.");
        if (!s.AcceptTerms) throw ApiProblem.Invalid("Accept the marketplace terms to sign up.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == email, ct);
        if (account is null)
        {
            account = new Account { Id = Guid.CreateVersion7(), Email = email, FirstName = s.FirstName.Trim(), LastName = s.LastName.Trim(), CreatedUtc = DateTime.UtcNow };
            db.Accounts.Add(account);
        }
        var centre = new Centre
        {
            Id = Guid.CreateVersion7(), Name = s.CentreName.Trim(), Kind = s.Kind, Ukprn = s.Ukprn?.Trim(), Postcode = s.Postcode?.Trim().ToUpperInvariant(),
            MarketplaceTermsAcceptedUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow,
        };
        db.Centres.Add(centre);
        db.CentreUsers.Add(new CentreUser { Id = Guid.CreateVersion7(), CentreId = centre.Id, AccountId = account.Id, Role = CentreRoles.Admin, Status = "active", CreatedUtc = DateTime.UtcNow });
        Audit.Add(db, "centre", email, "centre.signed_up", "centre", centre.Id.ToString(), centre.Name);
        await db.SaveChangesAsync(ct);
        return (account, centre);
    }

    public async Task AddPersonAsync(Guid centreId, string email, string firstName, string lastName, string role, Actor by, CancellationToken ct)
    {
        if (role is not (CentreRoles.Admin or CentreRoles.Booker)) throw ApiProblem.Invalid("Choose admin or booker.");
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName)) throw ApiProblem.Invalid("Enter their first and last name.");
        var address = Secrets.NormaliseEmail(email);
        if (!address.Contains('@')) throw ApiProblem.Invalid("Enter their email address.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == address, ct);
        if (account is null)
        {
            account = new Account { Id = Guid.CreateVersion7(), Email = address, FirstName = firstName.Trim(), LastName = lastName.Trim(), CreatedUtc = DateTime.UtcNow };
            db.Accounts.Add(account);
        }
        var existing = await db.CentreUsers.FirstOrDefaultAsync(u => u.CentreId == centreId && u.AccountId == account.Id, ct);
        if (existing is { Status: "active" }) throw ApiProblem.Conflict("They're already on your team.");
        if (existing is null) db.CentreUsers.Add(new CentreUser { Id = Guid.CreateVersion7(), CentreId = centreId, AccountId = account.Id, Role = role, Status = "active", CreatedUtc = DateTime.UtcNow });
        else { existing.Status = "active"; existing.Role = role; }
        var centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == centreId, ct);
        Audit.Add(db, "centre", by.Name, "centre.person_added", "account", account.Id.ToString(), $"{address} as {role}");
        await db.SaveChangesAsync(ct);
        await notify.SendAsync(address, $"You've been added to {centre.Name} on Ecordia Assess",
            $"<p>{EmailHtml.E(by.Name)} added you to <strong>{EmailHtml.E(centre.Name)}</strong> on Ecordia Assess, the freelance assessor marketplace, as {(role == CentreRoles.Admin ? "an admin" : "a booker")}.</p><p>Sign in with this email address: we'll email you a link, there's no password.</p>",
            null, null, ct);
    }

    /// <summary>Centre admins choose which staff can message assessors (3.3, 11.3). Admins always can.</summary>
    public async Task SetCanMessageAsync(Guid centreId, Guid centreUserId, bool on, Actor by, CancellationToken ct)
    {
        var u = await db.CentreUsers.FirstOrDefaultAsync(x => x.Id == centreUserId && x.CentreId == centreId && x.Status == "active", ct) ?? throw ApiProblem.NotFound("That person");
        if (u.Role == CentreRoles.Admin) throw ApiProblem.Conflict("Admins can always message assessors.");
        if (u.CanMessage == on) return;
        u.CanMessage = on;
        Audit.Add(db, "centre", by.Name, on ? "centre.messaging_given" : "centre.messaging_taken", "account", u.AccountId.ToString());
        await db.SaveChangesAsync(ct);
    }

    public async Task RemovePersonAsync(Guid centreId, Guid centreUserId, Actor by, CancellationToken ct)
    {
        var u = await db.CentreUsers.FirstOrDefaultAsync(x => x.Id == centreUserId && x.CentreId == centreId, ct) ?? throw ApiProblem.NotFound("That person");
        if (u.AccountId == by.AccountId) throw ApiProblem.Conflict("You can't remove yourself. Ask another admin.");
        if (u.Role == CentreRoles.Admin && await db.CentreUsers.CountAsync(x => x.CentreId == centreId && x.Role == CentreRoles.Admin && x.Status == "active", ct) <= 1)
            throw ApiProblem.Conflict("A centre needs at least one admin.");
        u.Status = "removed";
        Audit.Add(db, "centre", by.Name, "centre.person_removed", "account", u.AccountId.ToString());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A one-off code the centre's admin gives its e-portfolio (Ecordia or a partner) to connect it (spec 10).</summary>
    public async Task<string> NewConnectionCodeAsync(Guid centreId, Actor by, CancellationToken ct)
    {
        var code = $"{Secrets.NewCode()}-{Secrets.NewCode()}";
        db.CentreConnections.Add(new CentreConnection { Id = Guid.CreateVersion7(), CentreId = centreId, CodeHash = Secrets.Hash(code), CodeExpiresUtc = DateTime.UtcNow.AddHours(24), CreatedUtc = DateTime.UtcNow });
        Audit.Add(db, "centre", by.Name, "centre.connection_code", "centre", centreId.ToString());
        await db.SaveChangesAsync(ct);
        return code;
    }

    public async Task RevokeConnectionAsync(Guid centreId, Guid connectionId, Actor by, CancellationToken ct)
    {
        var c = await db.CentreConnections.FirstOrDefaultAsync(x => x.Id == connectionId && x.CentreId == centreId, ct) ?? throw ApiProblem.NotFound("That connection");
        c.RevokedUtc = DateTime.UtcNow;
        Audit.Add(db, "centre", by.Name, "centre.connection_revoked", "connection", c.Id.ToString());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>"I've checked this assessor's credentials": the first centre makes them Verified; later ones are counted (spec 4).</summary>
    public async Task VerifyAsync(Guid centreId, Guid assessorId, Actor by, CancellationToken ct)
    {
        var a = await db.Assessors.FirstOrDefaultAsync(x => x.Id == assessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        if (await db.Verifications.AnyAsync(v => v.AssessorId == assessorId && v.CentreId == centreId, ct)) throw ApiProblem.Conflict("Your centre has already confirmed this assessor's credentials.");
        var centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == centreId, ct);
        db.Verifications.Add(new Verification { Id = Guid.CreateVersion7(), AssessorId = assessorId, CentreId = centreId, AccountId = by.AccountId ?? Guid.Empty, CreatedUtc = DateTime.UtcNow });
        a.VerifiedCount++;
        if (a.VerifiedUtc is null)
        {
            a.VerifiedUtc = DateTime.UtcNow;
            a.VerifiedByKind = centre.Kind;
        }
        Audit.Add(db, "centre", by.Name, "assessor.verified", "assessor", assessorId.ToString(), centre.Name);
        await db.SaveChangesAsync(ct);
        if (a.VerifiedCount == 1)
            await notify.ToAssessorAccountAsync(a.Id, "You're now Verified on Ecordia Assess",
                $"<p>A {EmailHtml.E(CentreKinds.Label(centre.Kind).ToLowerInvariant())} has checked your credentials, so your profile now shows <strong>Verified</strong>.</p>", "/Assessor", "Your profile", ct);
    }

    public static readonly (string Key, string Label)[] ProblemReasons =
    [
        ("credentials", "Credentials or certificates don't check out"),
        ("conduct", "Conduct or professionalism"),
        ("quality", "Quality of assessment"),
        ("safeguarding", "Safeguarding concern"),
        ("off_platform", "Asked to work or be paid outside the marketplace"),
        ("other", "Something else"),
    ];

    public async Task ReportProblemAsync(Guid centreId, Guid assessorId, string reason, string detail, Actor by, CancellationToken ct)
    {
        if (ProblemReasons.All(r => r.Key != reason)) throw ApiProblem.Invalid("Choose what the problem is about.");
        if (string.IsNullOrWhiteSpace(detail) || detail.Trim().Length < 20) throw ApiProblem.Invalid("Tell us what happened, so Ecordia can look into it.");
        var a = await db.Assessors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        var r = new ProblemReport { Id = Guid.CreateVersion7(), AssessorId = assessorId, CentreId = centreId, AccountId = by.AccountId ?? Guid.Empty, Reason = reason, Detail = detail.Trim(), Status = "open", CreatedUtc = DateTime.UtcNow };
        db.ProblemReports.Add(r);
        Audit.Add(db, "centre", by.Name, "assessor.problem_reported", "assessor", assessorId.ToString(), reason);
        await db.SaveChangesAsync(ct);
        await notify.ToEcordiaAsync($"Problem reported: {a.DisplayName}",
            $"<p>A centre reported a problem with {EmailHtml.E(a.DisplayName)}: <strong>{EmailHtml.E(ProblemReasons.First(p => p.Key == reason).Label)}</strong>.</p><p>{EmailHtml.E(detail.Trim())}</p><p>You can suspend the badge or the profile from the report.</p>",
            $"/Platform/Problems", ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Favourites (DB 005): the centre's own list, shared by its team
    // -----------------------------------------------------------------------------------------------------------

    public async Task AddFavouriteAsync(Guid centreId, Guid assessorId, Actor by, CancellationToken ct)
    {
        var a = await db.Assessors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        if (await db.CentreFavourites.AnyAsync(f => f.CentreId == centreId && f.AssessorId == assessorId, ct)) return;   // already a favourite
        db.CentreFavourites.Add(new CentreFavourite { CentreId = centreId, AssessorId = assessorId, AddedByAccountId = by.AccountId, AddedUtc = DateTime.UtcNow });
        Audit.Add(db, by.Type, by.Name, "assessor.favourite_added", "assessor", assessorId.ToString(), a.DisplayName);
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveFavouriteAsync(Guid centreId, Guid assessorId, Actor by, CancellationToken ct)
    {
        var f = await db.CentreFavourites.FirstOrDefaultAsync(x => x.CentreId == centreId && x.AssessorId == assessorId, ct);
        if (f is null) return;   // already removed (another of the team, or twice)
        db.CentreFavourites.Remove(f);
        Audit.Add(db, by.Type, by.Name, "assessor.favourite_removed", "assessor", assessorId.ToString());
        await db.SaveChangesAsync(ct);
    }

    public async Task<HashSet<Guid>> FavouriteIdsAsync(Guid centreId, CancellationToken ct) =>
        (await db.CentreFavourites.AsNoTracking().Where(f => f.CentreId == centreId).Select(f => f.AssessorId).ToListAsync(ct)).ToHashSet();

    /// <summary>
    /// The centre's favourites, newest first, each with whether they can be booked now (listed and paid up) and who
    /// added them. Favourites stay on the list while an assessor isn't taking bookings, so nobody has to find them again.
    /// </summary>
    public async Task<List<FavouriteView>> FavouritesAsync(Guid centreId, CancellationToken ct)
    {
        var favs = await db.CentreFavourites.AsNoTracking().Where(f => f.CentreId == centreId).OrderByDescending(f => f.AddedUtc).ToListAsync(ct);
        var ids = favs.Select(f => f.AssessorId).ToList();
        var assessors = await db.Assessors.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var bookable = (await Bookable(db.Assessors.AsNoTracking().Where(a => ids.Contains(a.Id))).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var who = favs.Where(f => f.AddedByAccountId != null).Select(f => f.AddedByAccountId!.Value).Distinct().ToList();
        var names = await db.Accounts.AsNoTracking().Where(x => who.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        var cards = (await CardsAsync(assessors, ct)).ToDictionary(c => c.Assessor.Id);
        return favs.Where(f => cards.ContainsKey(f.AssessorId)).Select(f => new FavouriteView(cards[f.AssessorId], bookable.Contains(f.AssessorId),
            f.AddedByAccountId is { } by ? names.GetValueOrDefault(by) : null, f.AddedUtc)).ToList();
    }

    /// <summary>Assessors centres can find and book now: listed, and paid up or arranged with Ecordia.</summary>
    private static IQueryable<Assessor> Bookable(IQueryable<Assessor> q)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        return q.Where(a => a.Status == AssessorStatus.Listed && ((a.PaidUntilUtc != null && a.PaidUntilUtc > now) || (a.ArrangedUntil != null && a.ArrangedUntil >= today)));
    }

    // -----------------------------------------------------------------------------------------------------------
    // Search (spec 5.1, 10 "Search")
    // -----------------------------------------------------------------------------------------------------------

    public async Task<List<AssessorCard>> SearchAsync(SearchFilter f, CancellationToken ct, int take = 50)
    {
        var q = Bookable(db.Assessors.AsNoTracking());
        if (f.FavouritesOf is { } centre) q = q.Where(a => db.CentreFavourites.Any(x => x.CentreId == centre && x.AssessorId == a.Id));
        if (f.ForCentre is { } forCentre) q = q.Where(a => !db.ConversationBlocks.Any(x => x.CentreId == forCentre && x.AssessorId == a.Id && x.BlockedBy == "centre" && x.Status == "active"));
        if (f.ReplyWithinHours is { } within)
        {
            var min = await db.Settings.AsNoTracking().Where(s => s.Key == MessagingService.ReplyMin).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } v && int.TryParse(v, out var n) ? n : 5;
            q = q.Where(a => a.ReplyMedianHours != null && a.ReplyMedianHours <= within && a.ReplyConversations >= min);
        }
        if (f.Kind is "aim" or "standard" && !string.IsNullOrWhiteSpace(f.Code))
            q = q.Where(a => db.AssessorSkills.Any(s => s.AssessorId == a.Id && s.Kind == f.Kind && s.Code == f.Code));
        if (!string.IsNullOrWhiteSpace(f.Text))
        {
            var t = f.Text.Trim();
            q = q.Where(a => a.DisplayName.Contains(t) || (a.Headline != null && a.Headline.Contains(t)) || (a.Bio != null && a.Bio.Contains(t))
                || db.AssessorSkills.Any(s => s.AssessorId == a.Id && db.Register.Any(r => r.Kind == s.Kind && r.Code == s.Code && (r.Title.Contains(t) || r.Code == t)))
                || db.CustomSkills.Any(s => s.AssessorId == a.Id && s.Title.Contains(t)));
        }
        if (f.Mode == "remote") q = q.Where(a => a.Remote);
        if (f.Mode == "in_person") q = q.Where(a => a.InPerson);
        if (f.VerifiedOnly) q = q.Where(a => a.VerifiedUtc != null && a.BadgeSuspendedUtc == null);
        if (f.MaxHourlyPence is { } max) q = q.Where(a => a.HourlyPence == null || a.HourlyPence <= max);
        q = f.Sort switch
        {
            "price" => q.OrderBy(a => a.HourlyPence ?? a.PerAssessmentPence ?? int.MaxValue),
            "verified" => q.OrderByDescending(a => a.VerifiedCount).ThenByDescending(a => a.RatingTotal),
            _ => q.OrderByDescending(a => a.RatingCount == 0 ? 0 : (double)a.RatingTotal / a.RatingCount).ThenByDescending(a => a.RatingCount),
        };
        var list = await q.Take(take).ToListAsync(ct);
        return await CardsAsync(list, ct);
    }

    public async Task<List<AssessorCard>> CardsAsync(List<Assessor> list, CancellationToken ct)
    {
        var ids = list.Select(a => a.Id).ToList();
        var skills = await (from s in db.AssessorSkills.AsNoTracking() join r in db.Register.AsNoTracking() on new { s.Kind, s.Code } equals new { r.Kind, r.Code }
                            where ids.Contains(s.AssessorId) select new { s.AssessorId, r }).ToListAsync(ct);
        var quals = await db.Qualifications.AsNoTracking().Where(x => ids.Contains(x.AssessorId)).GroupBy(x => x.AssessorId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var expired = await db.ComplianceDocuments.AsNoTracking().Where(x => ids.Contains(x.AssessorId) && x.ExpiresOn != null && x.ExpiresOn < today).GroupBy(x => x.AssessorId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        // Completed jobs across all centres: counted with the platform scope (no booking details leave it).
        Dictionary<Guid, int> done;
        using (DbScope.Use(DbScope.ForPlatform()))
            done = await db.Bookings.AsNoTracking().Where(b => ids.Contains(b.AssessorId) && b.Status == BookingStatus.Completed).GroupBy(b => b.AssessorId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var custom = await db.CustomSkills.AsNoTracking().Where(s => ids.Contains(s.AssessorId)).OrderBy(s => s.Title).ToListAsync(ct);
        return list.Select(a => new AssessorCard(a, skills.Where(s => s.AssessorId == a.Id).Select(s => s.r).ToList(),
            quals.GetValueOrDefault(a.Id), expired.GetValueOrDefault(a.Id), done.GetValueOrDefault(a.Id), custom.Where(s => s.AssessorId == a.Id).ToList())).ToList();
    }

    /// <summary>Whether the centre may see the assessor's contact details: only once a booking with them is confirmed (spec 9).</summary>
    public async Task<string> AssessorNameAsync(Guid assessorId, CancellationToken ct) =>
        await db.Assessors.AsNoTracking().Where(a => a.Id == assessorId).Select(a => a.DisplayName).FirstOrDefaultAsync(ct) ?? throw ApiProblem.NotFound("That assessor");

    public Task<bool> ContactSharedAsync(Guid centreId, Guid assessorId, CancellationToken ct) =>
        db.Bookings.AsNoTracking().AnyAsync(b => b.CentreId == centreId && b.AssessorId == assessorId && b.ApprovedUtc != null, ct);
}
