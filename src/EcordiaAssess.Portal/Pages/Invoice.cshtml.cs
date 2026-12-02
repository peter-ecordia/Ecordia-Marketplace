using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages;

/// <summary>An invoice: only the booking's centre and assessor (row-level security), or the platform team.</summary>
[Authorize]
public sealed class InvoiceModel(AssessDb db) : PortalPage(db)
{
    public Invoice Invoice { get; private set; } = null!;
    public string Reference { get; private set; } = "";
    public string Back { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (Session.Mode is not (PortalSession.Centre or PortalSession.Assessor)) return NotFound();
        var inv = await Db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (inv is null) return NotFound();
        Invoice = inv;
        Reference = await Db.Bookings.AsNoTracking().Where(b => b.Id == inv.BookingId).Select(b => b.Reference).FirstAsync(ct);
        Back = Session.Mode == PortalSession.Centre ? $"/Centre/Bookings/{inv.BookingId}" : $"/Assessor/Jobs/{inv.BookingId}";
        return Page();
    }
}
