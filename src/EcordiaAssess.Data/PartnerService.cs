using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>
/// Partner e-portfolio systems (spec 10): Ecordia first, others through the same public API. A partner authenticates
/// with its API key; it acts for a centre only once that centre's admin has given it a connection code; and an assessor
/// links their own centre account in the partner system with a 6-digit code from their freelance portal.
/// </summary>
public sealed class PartnerService(AssessDb db, IOptions<SiteOptions> site)
{
    public async Task<Partner?> AuthenticateAsync(string? key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("ea_")) return null;
        var hash = Secrets.Hash(key.Trim());
        var row = await db.ApiKeys.FirstOrDefaultAsync(k => k.KeyHash == hash && k.RevokedUtc == null, ct);
        if (row is null) return null;
        if (row.LastUsedUtc is null || row.LastUsedUtc < DateTime.UtcNow.AddMinutes(-5))
        {
            row.LastUsedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return await db.Partners.AsNoTracking().FirstAsync(p => p.Id == row.PartnerId, ct);
    }

    /// <summary>The centre's admin gave the partner a connection code; the partner says which of its centres it is.</summary>
    public async Task<Centre> ConnectCentreAsync(Partner partner, string code, string externalCentreId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalCentreId)) throw ApiProblem.Invalid("external_centre_id is required.");
        var hash = Secrets.Hash(code.Trim());
        var c = await db.CentreConnections.FirstOrDefaultAsync(x => x.CodeHash == hash && x.ConnectedUtc == null && x.CodeExpiresUtc > DateTime.UtcNow, ct)
            ?? throw ApiProblem.Invalid("That connection code isn't right or has expired. The centre's admin can make a new one in Ecordia Assess (Centre settings › Connections).");
        var others = await db.CentreConnections.Where(x => x.PartnerId == partner.Id && x.ExternalCentreId == externalCentreId && x.ConnectedUtc != null && x.RevokedUtc == null).ToListAsync(ct);
        foreach (var o in others) o.RevokedUtc = DateTime.UtcNow;   // reconnecting replaces the old link
        c.PartnerId = partner.Id;
        c.ExternalCentreId = externalCentreId.Trim();
        c.ConnectedUtc = DateTime.UtcNow;
        c.CodeHash = null;
        Audit.Add(db, "partner", partner.Name, "centre.connected", "centre", c.CentreId.ToString(), externalCentreId);
        await db.SaveChangesAsync(ct);
        return await db.Centres.AsNoTracking().FirstAsync(x => x.Id == c.CentreId, ct);
    }

    public async Task<Guid> CentreForAsync(Partner partner, string? externalCentreId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalCentreId)) throw ApiProblem.Invalid("Send the centre in the Ecordia-Centre header (your id for it).");
        return await db.CentreConnections.AsNoTracking()
            .Where(x => x.PartnerId == partner.Id && x.ExternalCentreId == externalCentreId && x.ConnectedUtc != null && x.RevokedUtc == null)
            .Select(x => (Guid?)x.CentreId).FirstOrDefaultAsync(ct)
            ?? throw ApiProblem.Forbidden("That centre hasn't connected your system. Its admin makes a connection code in Ecordia Assess.");
    }

    /// <summary>The assessor proved both sides: signed in to their centre account in the partner system and typed the code from their portal.</summary>
    public async Task<AccountLink> LinkAccountAsync(Partner partner, string code, string externalUserId, string label, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalUserId)) throw ApiProblem.Invalid("external_user_id is required.");
        var hash = Secrets.Hash(code.Trim());
        var a = await db.Assessors.FirstOrDefaultAsync(x => x.LinkCodeHash == hash && x.LinkCodeExpiresUtc > DateTime.UtcNow, ct)
            ?? throw ApiProblem.Invalid("That code isn't right or has expired. Make a new one in Ecordia Assess (Your account › Linked accounts).");
        a.LinkCodeHash = null;
        a.LinkCodeExpiresUtc = null;
        var existing = await db.AccountLinks.FirstOrDefaultAsync(l => l.PartnerId == partner.Id && l.ExternalUserId == externalUserId && l.RemovedUtc == null, ct);
        if (existing is not null && existing.AssessorId != a.Id) throw ApiProblem.Conflict("That centre account is already linked to another freelance account.");
        if (existing is not null) { existing.Label = label.Trim(); await db.SaveChangesAsync(ct); return existing; }
        var link = new AccountLink { Id = Guid.CreateVersion7(), AssessorId = a.Id, PartnerId = partner.Id, ExternalUserId = externalUserId.Trim(), Label = string.IsNullOrWhiteSpace(label) ? partner.Name : label.Trim(), CreatedUtc = DateTime.UtcNow };
        db.AccountLinks.Add(link);
        Audit.Add(db, "partner", partner.Name, "account.linked", "assessor", a.Id.ToString(), label);
        await db.SaveChangesAsync(ct);
        return link;
    }

    /// <summary>A centre closed the account (or it was unlinked in the partner system): only that link goes.</summary>
    public async Task UnlinkAccountAsync(Partner partner, string externalUserId, CancellationToken ct)
    {
        var link = await db.AccountLinks.FirstOrDefaultAsync(l => l.PartnerId == partner.Id && l.ExternalUserId == externalUserId && l.RemovedUtc == null, ct)
            ?? throw ApiProblem.NotFound("That linked account");
        link.RemovedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The switcher from the partner's side: a one-time link (valid 2 minutes) that signs the linked assessor straight
    /// in to their freelance portal.
    /// </summary>
    public async Task<string> LaunchAsync(Partner partner, string externalUserId, CancellationToken ct)
    {
        var link = await db.AccountLinks.AsNoTracking().FirstOrDefaultAsync(l => l.PartnerId == partner.Id && l.ExternalUserId == externalUserId && l.RemovedUtc == null, ct)
            ?? throw ApiProblem.NotFound("That linked account");
        var a = await db.Assessors.AsNoTracking().FirstAsync(x => x.Id == link.AssessorId, ct);
        var token = Secrets.NewToken();
        db.MagicLinks.Add(new MagicLink { Id = Guid.CreateVersion7(), AccountId = a.AccountId, TokenHash = Secrets.Hash(token), ExpiresUtc = DateTime.UtcNow.AddMinutes(2), CreatedUtc = DateTime.UtcNow });
        Audit.Add(db, "partner", partner.Name, "account.launch", "assessor", a.Id.ToString());
        await db.SaveChangesAsync(ct);
        return $"{site.Value.PortalUrl.TrimEnd('/')}/SignInLink?token={Uri.EscapeDataString(token)}&to=assessor";
    }
}
