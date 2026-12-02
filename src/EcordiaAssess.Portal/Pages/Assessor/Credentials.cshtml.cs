using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class CredentialsModel(AssessDb db, AssessorService assessors) : AssessorPage(db)
{
    public List<Qualification> Qualifications { get; private set; } = [];
    public List<ComplianceDocument> Documents { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Qualifications = await Db.Qualifications.AsNoTracking().Where(q => q.AssessorId == Assessor.Id).OrderBy(q => q.CreatedUtc).ToListAsync(ct);
        Documents = await Db.ComplianceDocuments.AsNoTracking().Where(d => d.AssessorId == Assessor.Id).OrderBy(d => d.Kind).ThenBy(d => d.ExpiresOn).ToListAsync(ct);
    }

    public Task<IActionResult> OnPostQualificationAsync(string kind, string title, DateOnly? awardedOn, IFormFile? file, CancellationToken ct) => Try(async () =>
    {
        await assessors.AddQualificationAsync(Assessor, kind, title, awardedOn, ToUpload(file), ct);
        return Done("Qualification added. Centres can open the certificate from your profile.");
    });

    public Task<IActionResult> OnPostComplianceAsync(string kind, string? title, DateOnly? expiresOn, IFormFile? file, CancellationToken ct) => Try(async () =>
    {
        await assessors.AddComplianceAsync(Assessor, kind, title ?? "", expiresOn, ToUpload(file), ct);
        return Done("Document added. We'll remind you before it expires.");
    });

    public Task<IActionResult> OnPostRemoveAsync(string what, Guid id, CancellationToken ct) => Try(async () =>
    {
        await assessors.RemoveItemAsync(Assessor, what, id, ct);
        return Done("Removed.");
    });
}
