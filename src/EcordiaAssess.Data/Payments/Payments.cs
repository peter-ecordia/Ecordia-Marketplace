namespace EcordiaAssess.Data.Payments;

/// <summary>
/// Settings for card payments (secrets from the server's environment: Payments__Stripe__SecretKey,
/// Payments__Stripe__WebhookSecret). A development copy with no key gets test mode: Stripe is simulated
/// (FakePayments) and nothing leaves the machine. A live copy with no key takes no payments.
/// </summary>
public sealed class PaymentOptions
{
    public const string Section = "Payments";

    public string? SecretKey { get; set; }
    public string? WebhookSecret { get; set; }
    /// <summary>Set at start-up: a development copy with no key.</summary>
    public bool TestMode { get; set; }
    /// <summary>Development: where the simulated Stripe keeps its state, shared by the portal, API and worker.</summary>
    public string? FakeStateFile { get; set; }

    public bool Available => TestMode || !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>
/// Everything in the Stripe account this product makes is marked metadata[product]=ecordia-assess and its
/// client_reference_id starts "assess-", so Pro Candidate's, Ecordiatlas's and Ecordiactive's webhooks ignore it if
/// they share the account; coupons apply only to this product's own products.
/// </summary>
public static class StripeMarks
{
    public const string Product = "ecordia-assess";
    public const string ReferencePrefix = "assess-";
}

public sealed record CheckoutStart(string SessionId, string Url);

/// <param name="Reference">client_reference_id: "assess-sub-{assessorId}" or "assess-hold-{bookingId}".</param>
public sealed record CheckoutRead(string Id, bool Complete, string? Reference, string? CustomerId, string? SubscriptionId,
    string? PaymentIntentId, string? PaymentMethodId, int? DiscountPence);

/// <param name="FreeMonths">A free period before the first payment (a Stripe trial; the card is still taken now). 0: none.</param>
public sealed record SubscriptionCheckout(Guid AssessorId, string? CustomerId, string Email, string PriceId, string Item,
    string? PromotionCodeId, string SuccessUrl, string CancelUrl, string SubmitMessage, int FreeMonths = 0);

/// <param name="TrialEndUtc">When the free period (or free months from referrals) ends, if it hasn't.</param>
/// <param name="CardFingerprint">The card's fingerprint, to spot the same card on another sign-up.</param>
public sealed record SubscriptionRead(string Id, string Status, bool CancelAtPeriodEnd, DateTime? PeriodEndUtc, string? PriceId,
    string? CustomerId, Guid? AssessorId, DateTime? TrialEndUtc = null, string? CardFingerprint = null);

public sealed record InvoiceRead(string Id, string Status, int SubtotalPence, int DiscountPence, int TaxPence, int TotalPence,
    string? Url, DateTime CreatedUtc);

/// <summary>A card hold for a booking (spec 5: "This places a hold, not a charge").</summary>
public sealed record HoldCheckout(Guid BookingId, string Reference, string? CustomerId, string Email, int AmountPence,
    int ApplicationFeePence, string Destination, string Description, string SuccessUrl, string CancelUrl);

public sealed record OffSessionHold(Guid BookingId, string Reference, string CustomerId, string PaymentMethodId, int AmountPence,
    int ApplicationFeePence, string Destination, string Description);

/// <param name="NeedsCard">The bank wants the card holder present (3-D Secure): the centre is sent to pay again.</param>
public sealed record HoldResult(bool Placed, string? PaymentIntentId, bool NeedsCard, string? Problem);

/// <summary>A one-off charge to a saved card, paid to a Connect account (the IQA's review fee). PaymentMethodId null: the customer's default card.</summary>
public sealed record SavedCardCharge(Guid Reference, string CustomerId, string? PaymentMethodId, int AmountPence, string Destination, string Description);

public sealed record ChargeResult(bool Charged, string? PaymentIntentId, string? Problem);

public sealed record StripeEvent(string Id, string Type, System.Text.Json.JsonElement Object);

public sealed class PaymentException(string message) : Exception(message);

public interface IPayments
{
    bool TestMode { get; }
    bool Available { get; }

    // Products, prices and discount codes (the platform's price and code screens)
    Task<(string ProductId, string PriceId)> EnsurePriceAsync(string item, string name, string interval, int amountPence, string? productId, CancellationToken ct);
    Task<(string CouponId, string PromotionCodeId)> CreateDiscountAsync(DiscountCode code, IReadOnlyList<string> productIds, CancellationToken ct);
    Task SetPromotionActiveAsync(string promotionCodeId, bool active, CancellationToken ct);

    // Assessor subscriptions
    Task<CheckoutStart> StartSubscriptionAsync(SubscriptionCheckout input, CancellationToken ct);
    Task<CheckoutRead> ReadCheckoutAsync(string sessionId, CancellationToken ct);
    Task<SubscriptionRead> ReadSubscriptionAsync(string subscriptionId, CancellationToken ct);
    Task SetCancelAtPeriodEndAsync(string subscriptionId, bool cancel, CancellationToken ct);
    /// <summary>Moves the next payment to <paramref name="untilUtc"/> with nothing charged meanwhile (free months; a time in the past ends a free period now).</summary>
    Task SetNextPaymentAsync(string subscriptionId, DateTime untilUtc, CancellationToken ct);
    Task<IReadOnlyList<InvoiceRead>> ReadInvoicesAsync(string subscriptionId, CancellationToken ct);
    Task<string> CardAndInvoicesUrlAsync(string customerId, string returnUrl, CancellationToken ct);

    // Booking holds, captures and payouts (Stripe Connect destination charges)
    Task<CheckoutStart> StartHoldAsync(HoldCheckout input, CancellationToken ct);
    Task<HoldResult> PlaceHoldAsync(OffSessionHold input, CancellationToken ct);
    /// <summary>Takes <paramref name="amountPence"/> of the hold (never more); the assessor gets it less the application fee. 0 releases it.</summary>
    Task CaptureAsync(string paymentIntentId, int amountPence, int applicationFeePence, CancellationToken ct);
    Task ReleaseAsync(string paymentIntentId, CancellationToken ct);
    /// <summary>Charges a saved card at once (no hold), all of it to the destination (Ecordia keeps nothing).</summary>
    Task<ChargeResult> ChargeSavedCardAsync(SavedCardCharge input, CancellationToken ct);

    // Assessor payouts
    Task<string> CreatePayoutAccountAsync(Guid assessorId, string email, CancellationToken ct);
    Task<string> PayoutOnboardingUrlAsync(string accountId, string refreshUrl, string returnUrl, CancellationToken ct);
    Task<bool> PayoutsReadyAsync(string accountId, CancellationToken ct);

    /// <summary>A Stripe webhook, checked against the signing secret. Null when the signature is wrong.</summary>
    StripeEvent? ReadWebhook(string body, string? signatureHeader);
}
