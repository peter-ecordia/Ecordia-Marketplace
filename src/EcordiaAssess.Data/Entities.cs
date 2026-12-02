namespace EcordiaAssess.Data;

#pragma warning disable CS1591

public sealed class Account
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>First and last name for anything others read (never just an email when a name is known).</summary>
    public string FullName => string.Join(' ', new[] { FirstName, LastName }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } n ? n : Email;
}

public sealed class MagicLink
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime ExpiresUtc { get; set; }
    public DateTime? UsedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Partner
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? WebhookUrl { get; set; }
    public string WebhookSecret { get; set; } = "";
    public string? LaunchUrl { get; set; }
    public DateTime? DpaAcceptedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ApiKey
{
    public Guid Id { get; set; }
    public Guid PartnerId { get; set; }
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}

public sealed class Centre
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "training_provider";
    public string? Ukprn { get; set; }
    public string? Postcode { get; set; }
    public string? StripeCustomerId { get; set; }
    public string? PaymentMethodId { get; set; }
    /// <summary>database/004: the free bookings offered (copied on its first quote) and when the offer ends.</summary>
    public int? FreeBookings { get; set; }
    public DateTime? FreeBookingsUntil { get; set; }
    public DateTime? MarketplaceTermsAcceptedUtc { get; set; }
    public DateTime? SuspendedUtc { get; set; }
    /// <summary>database/006: alert emails about this centre's conversations include the message text.</summary>
    public bool AlertsIncludeText { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
}

public static class CentreRoles
{
    public const string Admin = "admin";
    public const string Booker = "booker";
}

public sealed class CentreUser
{
    public Guid Id { get; set; }
    public Guid CentreId { get; set; }
    public Guid AccountId { get; set; }
    public string Role { get; set; } = CentreRoles.Booker;
    public string Status { get; set; } = "active";
    /// <summary>database/006: may message assessors (centre admins choose; admins always can).</summary>
    public bool CanMessage { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
}

public sealed class CentreConnection
{
    public Guid Id { get; set; }
    public Guid CentreId { get; set; }
    public Guid? PartnerId { get; set; }
    public string? ExternalCentreId { get; set; }
    public string? CodeHash { get; set; }
    public DateTime? CodeExpiresUtc { get; set; }
    public DateTime? ConnectedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Assessor
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string DisplayName { get; set; } = "";
    public string? Headline { get; set; }
    public string? Bio { get; set; }
    public string? Phone { get; set; }
    public string? ContactEmail { get; set; }
    public string? Postcode { get; set; }
    public int? TravelMiles { get; set; }
    public bool Remote { get; set; } = true;
    public bool InPerson { get; set; }
    public int? HourlyPence { get; set; }
    public int? PerAssessmentPence { get; set; }
    public int? MileagePence { get; set; }
    public int? TravelHourPence { get; set; }
    public int? DayPence { get; set; }
    public int? HalfDayPence { get; set; }
    public string? VatNumber { get; set; }
    public int? Capacity { get; set; }
    public string? Availability { get; set; }
    public string Status { get; set; } = Core.AssessorStatus.Unpaid;
    public string? SuspendedReason { get; set; }
    public DateTime? VerifiedUtc { get; set; }
    public string? VerifiedByKind { get; set; }
    public int VerifiedCount { get; set; }
    public DateTime? BadgeSuspendedUtc { get; set; }
    public DateTime? TermsAcceptedUtc { get; set; }
    public DateTime? DpaAcceptedUtc { get; set; }
    public string? StripeCustomerId { get; set; }
    public string? SubscriptionId { get; set; }
    public string? SubscriptionItem { get; set; }
    public string? SubscriptionStatus { get; set; }
    public DateTime? PaidUntilUtc { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public DateOnly? ArrangedUntil { get; set; }
    public string? ArrangedNote { get; set; }
    public DateTime? RenewalReminderForUtc { get; set; }
    public Guid? DiscountCodeId { get; set; }
    public string? ConnectAccountId { get; set; }
    public bool PayoutsReady { get; set; }
    public string? LinkCodeHash { get; set; }
    public DateTime? LinkCodeExpiresUtc { get; set; }
    public int RatingCount { get; set; }
    public int RatingTotal { get; set; }
    /// <summary>database/003: an IQA who has opted in to reviewing disputes.</summary>
    public bool ReviewsDisputes { get; set; }
    /// <summary>database/004: launch incentives.</summary>
    public string? Mobile { get; set; }
    public string? ReferralCode { get; set; }
    public int? FreePeriodMonths { get; set; }
    public DateTime? TrialEndsUtc { get; set; }
    public DateTime? TrialReminderSentUtc { get; set; }
    public string? CardFingerprint { get; set; }
    public DateTime? TermStartUtc { get; set; }
    public DateTime? FirstPaidUtc { get; set; }
    /// <summary>database/006: away status (dates inclusive, UK) and average reply time (median working hours).</summary>
    public DateOnly? AwayFrom { get; set; }
    public DateOnly? AwayUntil { get; set; }
    public string? AwayMessage { get; set; }
    public bool AwayPausesReviews { get; set; }
    public decimal? ReplyMedianHours { get; set; }
    public int ReplyConversations { get; set; }
    public DateTime? ReplyStatsUtc { get; set; }
    public DateTime CreatedUtc { get; set; }

    public bool IsAway(DateOnly today) => AwayFrom is { } f && AwayUntil is { } u && today >= f && today <= u;
    public bool VatRegistered => !string.IsNullOrWhiteSpace(VatNumber);
    public decimal VatRate => VatRegistered ? Core.Money.VatRate : 0m;
    public double? Rating => RatingCount == 0 ? null : Math.Round((double)RatingTotal / RatingCount, 1);
    public Core.VerificationView Verification => new(VerifiedUtc is not null, VerifiedByKind, VerifiedUtc, VerifiedCount, BadgeSuspendedUtc is not null);
    public bool InSearch(DateTime nowUtc) => Core.Searchable.Is(Status, PaidUntilUtc, ArrangedUntil, nowUtc);
}

public sealed class StoredFile
{
    public Guid Id { get; set; }
    public Guid? AssessorId { get; set; }
    public Guid? CentreId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public int Size { get; set; }
    public string Sha256 { get; set; } = "";
    public byte[] Bytes { get; set; } = [];
    public DateTime CreatedUtc { get; set; }
}

public sealed class Qualification
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public string Kind { get; set; } = "other";
    public string Title { get; set; } = "";
    public DateOnly? AwardedOn { get; set; }
    public Guid? FileId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ComplianceDocument
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public string Kind { get; set; } = "insurance";
    public string Title { get; set; } = "";
    public DateOnly? ExpiresOn { get; set; }
    public Guid? FileId { get; set; }
    public DateOnly? ReminderSentFor { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class RegisterEntry
{
    public string Kind { get; set; } = "standard";
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Level { get; set; }
    /// <summary>Missing from the latest feed. Still selectable: nothing is removed from the lists.</summary>
    public bool Retired { get; set; }
    public string? Version { get; set; }
    public string? Status { get; set; }
    public string? AwardingBody { get; set; }
    public string? SectorSubjectArea { get; set; }
    public string? QualificationNumber { get; set; }
    public DateOnly? OperationalStartDate { get; set; }
    public DateOnly? RegulationStartDate { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    public bool Selectable(DateOnly today) => Core.RegisterRules.Selectable(Kind, RegulationStartDate, OperationalStartDate, today);
}

public sealed class AssessorSkill
{
    public Guid AssessorId { get; set; }
    public string Kind { get; set; } = "standard";
    public string Code { get; set; } = "";
}

public sealed class Verification
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AccountId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ProblemReport
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AccountId { get; set; }
    public string Reason { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Status { get; set; } = "open";
    public string? Outcome { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
}

public sealed class AccountLink
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public Guid PartnerId { get; set; }
    public string ExternalUserId { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? RemovedUtc { get; set; }
}

public sealed class Price
{
    public string Item { get; set; } = "";
    public string Name { get; set; } = "";
    public string Interval { get; set; } = "year";
    public int? AmountPence { get; set; }
    public string? StripeProductId { get; set; }
    public string? StripePriceId { get; set; }
    public int? StripePriceAmount { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

public sealed class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

public sealed class DiscountCode
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string? Description { get; set; }
    public decimal? PercentOff { get; set; }
    public int? AmountOffPence { get; set; }
    public string AppliesTo { get; set; } = "";
    public string Duration { get; set; } = "once";
    public int? Years { get; set; }
    public DateOnly? EndsOn { get; set; }
    public int? MaxUses { get; set; }
    public bool Active { get; set; } = true;
    public string? StripeCouponId { get; set; }
    public string? StripePromotionCodeId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }

    public Core.DiscountTerms Terms => new(PercentOff, AmountOffPence, Duration, Years);
    public IReadOnlyList<string> Items => AppliesTo.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool AppliesToItem(string item) => Items.Count == 0 || Items.Contains(item);
}

public sealed class DiscountUse
{
    public Guid Id { get; set; }
    public Guid DiscountCodeId { get; set; }
    public Guid AssessorId { get; set; }
    public string Item { get; set; } = "";
    public int? OffPence { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class SubscriptionPayment
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public string StripeInvoiceId { get; set; } = "";
    public string? Item { get; set; }
    public int BeforeVatPence { get; set; }
    public int DiscountPence { get; set; }
    public int VatPence { get; set; }
    public int TotalPence { get; set; }
    public string Status { get; set; } = "paid";
    public string? InvoiceUrl { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class PendingCheckout
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "subscription";
    public Guid? AssessorId { get; set; }
    public Guid? BookingId { get; set; }
    public string? Item { get; set; }
    public Guid? DiscountCodeId { get; set; }
    public int? FreeMonths { get; set; }
    public string? StripeSessionId { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Booking
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = "";
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public Guid? RequestedBy { get; set; }
    public string RequestedByName { get; set; } = "";
    public Guid? PartnerId { get; set; }
    public string? ExternalRef { get; set; }
    public string Status { get; set; } = Core.BookingStatus.Requested;
    public string Title { get; set; } = "";
    public string? Details { get; set; }
    public string? SkillKind { get; set; }
    public string? SkillCode { get; set; }
    public string Mode { get; set; } = "remote";
    public string? Location { get; set; }
    public DateOnly? WantedBy { get; set; }
    public int LearnerCount { get; set; } = 1;
    public bool AllowAdding { get; set; }
    public string AddTypes { get; set; } = "";
    public DateTime RespondByUtc { get; set; }
    public string? DeclineReason { get; set; }
    public DateTime? GuidanceConfirmedUtc { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? SubmittedUtc { get; set; }
    public DateTime? ReviewEndsUtc { get; set; }
    public DateTime? FixDueUtc { get; set; }
    public DateTime? AccessEndsUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
    public string? PaymentIntentId { get; set; }
    public int? HoldPence { get; set; }
    public DateTime? HoldPlacedUtc { get; set; }
    public int? CapturedPence { get; set; }
    public int? FeeTakenPence { get; set; }
    public string? CancelledBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    /// <summary>database/003: the automatic outcome waiting for the dispute window ("pay" or "refund").</summary>
    public string? PendingOutcome { get; set; }
    public DateTime? DisputeWindowEndsUtc { get; set; }
}

public sealed class BookingEvidence
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string? ExternalId { get; set; }
    public string? LearnerRef { get; set; }
    public string Title { get; set; } = "";
    public string? ViewUrl { get; set; }
    public int SortOrder { get; set; }
}

public sealed class BookingDocument
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string Kind { get; set; } = "guidance";
    public string Title { get; set; } = "";
    public Guid FileId { get; set; }
    public Guid? QuoteLineId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Quote
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public int Version { get; set; }
    public string Status { get; set; } = "sent";
    public string? Note { get; set; }
    public string? Reason { get; set; }
    public decimal VatRate { get; set; }
    public string? VatNumber { get; set; }
    public int SubtotalPence { get; set; }
    public int VatPence { get; set; }
    public int TotalPence { get; set; }
    public int FeePence { get; set; }
    public int FeeVatPence { get; set; }
    public int HoldPence { get; set; }
    public decimal FeePercent { get; set; }
    public int FeeMinimumPence { get; set; }
    /// <summary>database/004: no booking fee (one of the centre's free bookings).</summary>
    public bool FeeWaived { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public List<QuoteLine> Lines { get; set; } = [];

    public Core.FeeSettings Fee => new(FeePercent, FeeMinimumPence);
}

public sealed class QuoteLine
{
    public Guid Id { get; set; }
    public Guid QuoteId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    public decimal Quantity { get; set; }
    public int UnitPence { get; set; }
    public int AmountPence { get; set; }
    public decimal? ClaimedQuantity { get; set; }
    public int? ClaimedPence { get; set; }
    public int SortOrder { get; set; }
}

public sealed class BookingResult
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public int Round { get; set; }
    public string Decision { get; set; } = "";
    public string Feedback { get; set; } = "";
    public decimal? HoursWorked { get; set; }
    public int ClaimPence { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class BookingQuery
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string Ground { get; set; } = "";
    public string Detail { get; set; } = "";
    public Guid? RaisedBy { get; set; }
    public string? Outcome { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
}

public sealed class Rating
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string From { get; set; } = "centre";
    public byte Stars { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class AccessLog
{
    public long Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public Guid? AccountId { get; set; }
    public string What { get; set; } = "";
    public Guid? ItemId { get; set; }
    public string? Ip { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class BookingEvent
{
    public long Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string Type { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Actor { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Invoice
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Kind { get; set; } = "work";
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string FromName { get; set; } = "";
    public string? FromVatNumber { get; set; }
    public string ToName { get; set; } = "";
    public int BeforeVatPence { get; set; }
    public int VatPence { get; set; }
    public int TotalPence { get; set; }
    public string LinesJson { get; set; } = "[]";
    public DateTime IssuedUtc { get; set; }
}

public sealed class WebhookDelivery
{
    public Guid Id { get; set; }
    public Guid PartnerId { get; set; }
    public Guid? BookingId { get; set; }
    public string EventType { get; set; } = "";
    public string Payload { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public DateTime? DeliveredUtc { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class AuditLog
{
    public long Id { get; set; }
    public string ActorType { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? Details { get; set; }
    public string? Ip { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Dispute
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string RaisedBy { get; set; } = "centre";
    public Guid? RaisedByAccount { get; set; }
    public string AutomaticOutcome { get; set; } = Core.Outcomes.Pay;
    public string Status { get; set; } = Core.DisputeStatus.FindingReviewer;
    public Guid? ReviewerId { get; set; }
    public int FeePence { get; set; }
    public decimal? FeeVatRate { get; set; }
    public string? Decision { get; set; }
    public string? DecisionReasons { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? FeePaidBy { get; set; }
    public string? FeeStatus { get; set; }
    public int? FeeTotalPence { get; set; }
    public string? FeePaymentIntentId { get; set; }
    public string? FeeProblem { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class DisputeStatement
{
    public Guid Id { get; set; }
    public Guid DisputeId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string From { get; set; } = "centre";
    public Guid? AccountId { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

public sealed class DisputeInvite
{
    public Guid Id { get; set; }
    public Guid DisputeId { get; set; }
    public Guid ReviewerId { get; set; }
    public string Status { get; set; } = "invited";
    public string? DeclineReason { get; set; }
    public DateTime RespondByUtc { get; set; }
    public DateTime? DecideByUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class FreePeriodClaim
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public string Email { get; set; } = "";
    public string? Mobile { get; set; }
    public string? CardFingerprint { get; set; }
    public int Months { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Referral
{
    public Guid Id { get; set; }
    public Guid ReferrerId { get; set; }
    public Guid ReferredId { get; set; }
    public string Code { get; set; } = "";
    public string Status { get; set; } = Core.ReferralStatus.SignedUp;
    public bool Manual { get; set; }
    public string? AddedBy { get; set; }
    public int? RewardMonths { get; set; }
    public DateTime? EarnedUtc { get; set; }
    public DateTime? RewardAppliedUtc { get; set; }
    public DateTime? RewardFromUtc { get; set; }
    public DateTime? RewardToUtc { get; set; }
    public string? FirstInvoiceId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class RegisterSync
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string Status { get; set; } = "running";
    public int Added { get; set; }
    public int Changed { get; set; }
    public int Withdrawn { get; set; }
    public string? Error { get; set; }
    public string RunBy { get; set; } = "";
}

public sealed class CustomSkill
{
    public Guid Id { get; set; }
    public Guid AssessorId { get; set; }
    public string Title { get; set; } = "";
    public string? AwardingBody { get; set; }
    public string? Level { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class JobLockRow
{
    public string Name { get; set; } = "";
    public string? Holder { get; set; }
    public DateTime UntilUtc { get; set; }
}

/// <summary>An assessor a centre has marked as a favourite (DB 005). Shared by the centre's team; only the centre sees it.</summary>
public sealed class CentreFavourite
{
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public Guid? AddedByAccountId { get; set; }
    public DateTime AddedUtc { get; set; }
}

// ---------------------------------------------------------------------------------------------------------------
// Messaging (database/006, build plan v3 section 11)
// ---------------------------------------------------------------------------------------------------------------

public sealed class Conversation
{
    public Guid Id { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    /// <summary>'general' (one per centre-assessor pair) or 'booking' (one per booking).</summary>
    public string Kind { get; set; } = "general";
    public Guid? BookingId { get; set; }
    public Guid? OpenedByAccountId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastMessageUtc { get; set; }
    public DateTime? FirstCentreMessageUtc { get; set; }
    public DateTime? FirstReplyUtc { get; set; }
    public DateTime? AutoReplySentUtc { get; set; }
}

public sealed class Message
{
    public Guid Id { get; set; }
    public long Seq { get; set; }
    public Guid ConversationId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    /// <summary>'centre', 'assessor' or 'system' (an away auto-reply).</summary>
    public string SenderType { get; set; } = "";
    public Guid? SenderAccountId { get; set; }
    public string? SenderName { get; set; }
    /// <summary>'message', 'enquiry' (a pre-booking enquiry) or 'auto_reply'.</summary>
    public string Kind { get; set; } = "message";
    public string Body { get; set; } = "";
    /// <summary>'web', 'email' (reply by email), 'api' (a partner e-portfolio) or 'app'.</summary>
    public string SentVia { get; set; } = "web";
    public Guid? EnquiryBatchId { get; set; }
    public bool OffPlatformFlag { get; set; }
    public bool LearnerDataPromptShown { get; set; }
    public DateTime? EditedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class MessageEdit
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string PreviousBody { get; set; } = "";
    public DateTime EditedUtc { get; set; }
}

public sealed class MessageAttachment
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int Size { get; set; }
    /// <summary>'clean' (a virus scanner passed it) or 'basic_check' (no scanner set up: type and test-virus checks only).</summary>
    public string ScanStatus { get; set; } = "clean";
    public DateTime ScannedUtc { get; set; }
}

public sealed class MessageRead
{
    public Guid MessageId { get; set; }
    public Guid AccountId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public string Side { get; set; } = "";
    public string? ReaderName { get; set; }
    public DateTime ReadUtc { get; set; }
}

public sealed class EnquiryBatch
{
    public Guid Id { get; set; }
    public Guid CentreId { get; set; }
    public Guid? SentByAccountId { get; set; }
    public int AssessorCount { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ConversationBlock
{
    public Guid Id { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    /// <summary>'centre' (the centre removed the assessor) or 'assessor' (the assessor blocked the centre).</summary>
    public string BlockedBy { get; set; } = "";
    public Guid? AccountId { get; set; }
    public string? ByName { get; set; }
    /// <summary>'pending' (waits for open bookings to close), 'active' or 'lifted'.</summary>
    public string Status { get; set; } = "active";
    public DateTime CreatedUtc { get; set; }
    public DateTime? ActiveUtc { get; set; }
    public DateTime? LiftedUtc { get; set; }
}

public sealed class ConversationMute
{
    public Guid ConversationId { get; set; }
    public Guid AccountId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class MessageReport
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid CentreId { get; set; }
    public Guid AssessorId { get; set; }
    public Guid? ReportedByAccountId { get; set; }
    public string ReportedBySide { get; set; } = "";
    public string? ReportedByName { get; set; }
    public string Reason { get; set; } = "";
    public string? Detail { get; set; }
    public string Status { get; set; } = "open";
    public string? Outcome { get; set; }
    public string? OutcomeNote { get; set; }
    public string? HandledBy { get; set; }
    public DateTime? HandledUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class NotificationPreference
{
    public Guid AccountId { get; set; }
    public string Channel { get; set; } = "email";
    public string Frequency { get; set; } = "instant";
    public TimeOnly? QuietFrom { get; set; }
    public TimeOnly? QuietUntil { get; set; }
    public DateTime? LastDigestUtc { get; set; }
}

public sealed class MessageAlert
{
    public Guid ConversationId { get; set; }
    public Guid AccountId { get; set; }
    public string Channel { get; set; } = "email";
    public long CoveredSeq { get; set; }
    public DateTime LastSentUtc { get; set; }
    public string? ReplyToken { get; set; }
}

public sealed class PushSubscriptionRow
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public string? UserAgent { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastErrorUtc { get; set; }
    public DateTime? RemovedUtc { get; set; }
}
