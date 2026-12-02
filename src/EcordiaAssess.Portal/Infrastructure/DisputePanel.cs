namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>The dispute part of a booking page. Side: "centre" or "assessor". CanAct: a centre booker can't accept or dispute (it moves money).</summary>
public sealed record DisputePanel(BookingView View, string Side, bool CanAct, string? PostedStatement);
