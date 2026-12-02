using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data.Payments;

/// <summary>
/// Stripe, simulated, for development copies with no Stripe key. Its pages are the portal's /dev/stripe/* pages
/// (pay, or decline the card; set up payouts). State lives in one JSON file so the portal, API and worker share it.
/// Nothing leaves the machine.
/// </summary>
public sealed class FakePayments(IOptions<PaymentOptions> options, IOptions<SiteOptions> site) : IPayments
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public bool TestMode => true;
    public bool Available => true;

    public sealed class State
    {
        public Dictionary<string, Session> Sessions { get; set; } = [];
        public Dictionary<string, Sub> Subscriptions { get; set; } = [];
        public Dictionary<string, Intent> Intents { get; set; } = [];
        public Dictionary<string, bool> Accounts { get; set; } = [];
        public Dictionary<string, FakePrice> Prices { get; set; } = [];
        public Dictionary<string, Promo> Promos { get; set; } = [];
        public int Counter { get; set; }
    }

    public sealed class Session
    {
        public string Id { get; set; } = "";
        public string Mode { get; set; } = "subscription";
        public string Reference { get; set; } = "";
        public string? CustomerId { get; set; }
        public string? PriceId { get; set; }
        public string? PromotionCodeId { get; set; }
        public int AmountPence { get; set; }
        public int ApplicationFeePence { get; set; }
        public string? Destination { get; set; }
        public string Description { get; set; } = "";
        public string SuccessUrl { get; set; } = "";
        public string CancelUrl { get; set; } = "";
        public bool Complete { get; set; }
        public string? SubscriptionId { get; set; }
        public string? PaymentIntentId { get; set; }
        public int? DiscountPence { get; set; }
        public int FreeMonths { get; set; }
    }

    public sealed class Sub
    {
        public string Id { get; set; } = "";
        public string CustomerId { get; set; } = "";
        public string PriceId { get; set; } = "";
        public string Status { get; set; } = "active";
        public bool CancelAtPeriodEnd { get; set; }
        public DateTime PeriodEndUtc { get; set; }
        public Guid AssessorId { get; set; }
        public List<InvoiceRead> Invoices { get; set; } = [];
        public string? Fingerprint { get; set; }
        public string Interval { get; set; } = "year";
        public int AmountPence { get; set; }
    }

    public sealed class Intent
    {
        public string Id { get; set; } = "";
        public int AmountPence { get; set; }
        public int ApplicationFeePence { get; set; }
        public string Status { get; set; } = "requires_capture";
        public int? CapturedPence { get; set; }
        public string? Destination { get; set; }
    }

    public sealed record FakePrice(string ProductId, int AmountPence, string Interval);
    public sealed record Promo(string Code, decimal? PercentOff, int? AmountOffPence, bool Active);

    private string StateFile => Path.GetFullPath(options.Value.FakeStateFile ?? Path.Combine("dev-emails", "fake-stripe.json"));
    private string Portal => site.Value.PortalUrl.TrimEnd('/');

    public async Task<T> WithStateAsync<T>(Func<State, T> work, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            // A cross-process lock: the portal, API and worker can all touch the file. Synchronous inside it, because a
            // mutex must be released by the thread that took it.
            using var mutex = new Mutex(false, "EcordiaAssessFakeStripe");
            var owned = false;
            try { owned = mutex.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { owned = true; }
            try
            {
                var state = File.Exists(StateFile) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) ?? new() : new State();
                var result = work(state);
                Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
                File.WriteAllText(StateFile, JsonSerializer.Serialize(state));
                return result;
            }
            finally { if (owned) mutex.ReleaseMutex(); }
        }
        finally { Gate.Release(); }
    }

    private static string NewId(State s, string prefix) => $"{prefix}_fake{++s.Counter:D6}";

    public Task<(string ProductId, string PriceId)> EnsurePriceAsync(string item, string name, string interval, int amountPence, string? productId, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var product = productId ?? NewId(s, "prod");
            var price = NewId(s, "price");
            s.Prices[price] = new FakePrice(product, amountPence, interval);
            return (product, price);
        }, ct);

    public Task<(string CouponId, string PromotionCodeId)> CreateDiscountAsync(DiscountCode code, IReadOnlyList<string> productIds, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var coupon = NewId(s, "coupon");
            var promo = NewId(s, "promo");
            s.Promos[promo] = new Promo(code.Code, code.PercentOff, code.AmountOffPence, true);
            return (coupon, promo);
        }, ct);

    public Task SetPromotionActiveAsync(string promotionCodeId, bool active, CancellationToken ct) =>
        WithStateAsync(s => { if (s.Promos.TryGetValue(promotionCodeId, out var p)) s.Promos[promotionCodeId] = p with { Active = active }; return 0; }, ct);

    public Task<CheckoutStart> StartSubscriptionAsync(SubscriptionCheckout i, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var id = NewId(s, "cs");
            s.Sessions[id] = new Session
            {
                Id = id, Mode = "subscription", Reference = $"{StripeMarks.ReferencePrefix}sub-{i.AssessorId}",
                CustomerId = i.CustomerId ?? NewId(s, "cus"), PriceId = i.PriceId, PromotionCodeId = i.PromotionCodeId,
                AmountPence = s.Prices.TryGetValue(i.PriceId, out var p) ? p.AmountPence : 0,
                Description = i.SubmitMessage, SuccessUrl = i.SuccessUrl, CancelUrl = i.CancelUrl, FreeMonths = i.FreeMonths,
            };
            return new CheckoutStart(id, $"{Portal}/dev/stripe/checkout?session={id}");
        }, ct);

    /// <summary>The simulated checkout page's Pay button. <paramref name="fingerprint"/>: the test card used (null: a new card).</summary>
    public Task<string> CompleteAsync(string sessionId, bool decline, CancellationToken ct, string? fingerprint = null) =>
        WithStateAsync(s =>
        {
            var x = s.Sessions[sessionId];
            if (decline) return x.CancelUrl;
            if (!x.Complete)
            {
                x.Complete = true;
                if (x.Mode == "subscription")
                {
                    var price = s.Prices.GetValueOrDefault(x.PriceId ?? "");
                    var before = price?.AmountPence ?? x.AmountPence;
                    var off = 0;
                    if (x.PromotionCodeId is { } pc && s.Promos.TryGetValue(pc, out var promo))
                        off = Math.Min(before, promo.PercentOff is { } pct ? Core.Money.Round(before * pct / 100m) : promo.AmountOffPence ?? 0);
                    x.DiscountPence = off;
                    var vat = Core.Money.VatOn(before - off, Core.Money.VatRate);
                    var subId = NewId(s, "sub");
                    var trial = x.FreeMonths > 0;
                    s.Subscriptions[subId] = new Sub
                    {
                        Id = subId, CustomerId = x.CustomerId!, PriceId = x.PriceId!, Status = trial ? "trialing" : "active",
                        AssessorId = Guid.Parse(x.Reference[(StripeMarks.ReferencePrefix.Length + 4)..]),
                        PeriodEndUtc = trial ? DateTime.UtcNow.AddMonths(x.FreeMonths) : price?.Interval == "month" ? DateTime.UtcNow.AddMonths(1) : DateTime.UtcNow.AddYears(1),
                        Invoices = [trial ? new InvoiceRead(NewId(s, "in"), "paid", 0, 0, 0, 0, null, DateTime.UtcNow) : new InvoiceRead(NewId(s, "in"), "paid", before, off, vat, before - off + vat, null, DateTime.UtcNow)],
                        Fingerprint = fingerprint ?? "fp_" + Guid.NewGuid().ToString("N")[..12], Interval = price?.Interval ?? "year", AmountPence = before,
                    };
                    x.SubscriptionId = subId;
                }
                else
                {
                    var pi = NewId(s, "pi");
                    s.Intents[pi] = new Intent { Id = pi, AmountPence = x.AmountPence, ApplicationFeePence = x.ApplicationFeePence, Destination = x.Destination };
                    x.PaymentIntentId = pi;
                }
            }
            return x.SuccessUrl.Replace("{CHECKOUT_SESSION_ID}", sessionId);
        }, ct);

    public Task<Session?> SessionAsync(string id, CancellationToken ct) => WithStateAsync(s => s.Sessions.GetValueOrDefault(id), ct);

    public Task<CheckoutRead> ReadCheckoutAsync(string sessionId, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var x = s.Sessions.GetValueOrDefault(sessionId) ?? throw new PaymentException("No such checkout.");
            return new CheckoutRead(x.Id, x.Complete, x.Reference, x.CustomerId, x.SubscriptionId, x.PaymentIntentId,
                x.Complete && x.Mode == "payment" ? "pm_fake_card" : null, x.DiscountPence);
        }, ct);

    /// <summary>Like Stripe, renews when the paid (or free) time runs out: a free period ends with the first real payment.</summary>
    public Task<SubscriptionRead> ReadSubscriptionAsync(string subscriptionId, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var x = s.Subscriptions.GetValueOrDefault(subscriptionId) ?? throw new PaymentException("No such subscription.");
            var guard = 0;
            while (x.Status is "active" or "trialing" && x.PeriodEndUtc <= DateTime.UtcNow && guard++ < 50)
            {
                if (x.CancelAtPeriodEnd) { x.Status = "canceled"; break; }
                var vat = Core.Money.VatOn(x.AmountPence, Core.Money.VatRate);
                x.Invoices.Add(new InvoiceRead(NewId(s, "in"), "paid", x.AmountPence, 0, vat, x.AmountPence + vat, null, x.PeriodEndUtc));
                x.Status = "active";
                x.PeriodEndUtc = x.Interval == "month" ? x.PeriodEndUtc.AddMonths(1) : x.PeriodEndUtc.AddYears(1);
            }
            return new SubscriptionRead(x.Id, x.Status, x.CancelAtPeriodEnd, x.PeriodEndUtc, x.PriceId, x.CustomerId, x.AssessorId,
                x.Status == "trialing" ? x.PeriodEndUtc : null, x.Fingerprint);
        }, ct);

    public Task SetNextPaymentAsync(string subscriptionId, DateTime untilUtc, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var x = s.Subscriptions[subscriptionId];
            x.PeriodEndUtc = untilUtc;
            if (untilUtc > DateTime.UtcNow) x.Status = "trialing";   // Stripe shows free time as a trial
            return 0;
        }, ct);

    public Task SetCancelAtPeriodEndAsync(string subscriptionId, bool cancel, CancellationToken ct) =>
        WithStateAsync(s => { s.Subscriptions[subscriptionId].CancelAtPeriodEnd = cancel; return 0; }, ct);

    /// <summary>Test helper (dev page): end a subscription now, or make its next renewal fail.</summary>
    public Task SetSubscriptionStatusAsync(string subscriptionId, string status, CancellationToken ct) =>
        WithStateAsync(s => { s.Subscriptions[subscriptionId].Status = status; return 0; }, ct);

    public Task<IReadOnlyList<InvoiceRead>> ReadInvoicesAsync(string subscriptionId, CancellationToken ct) =>
        WithStateAsync<IReadOnlyList<InvoiceRead>>(s => s.Subscriptions.GetValueOrDefault(subscriptionId)?.Invoices ?? [], ct);

    public Task<string> CardAndInvoicesUrlAsync(string customerId, string returnUrl, CancellationToken ct) =>
        Task.FromResult($"{Portal}/dev/stripe/portal?return={Uri.EscapeDataString(returnUrl)}");

    public Task<CheckoutStart> StartHoldAsync(HoldCheckout i, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var id = NewId(s, "cs");
            s.Sessions[id] = new Session
            {
                Id = id, Mode = "payment", Reference = $"{StripeMarks.ReferencePrefix}hold-{i.BookingId}", CustomerId = i.CustomerId ?? NewId(s, "cus"),
                AmountPence = i.AmountPence, ApplicationFeePence = i.ApplicationFeePence, Destination = i.Destination,
                Description = i.Description, SuccessUrl = i.SuccessUrl, CancelUrl = i.CancelUrl,
            };
            return new CheckoutStart(id, $"{Portal}/dev/stripe/checkout?session={id}");
        }, ct);

    public Task<HoldResult> PlaceHoldAsync(OffSessionHold i, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            if (i.PaymentMethodId == "pm_fake_needs_auth") return new HoldResult(false, null, true, "The bank wants the card holder to confirm this payment.");
            var pi = NewId(s, "pi");
            s.Intents[pi] = new Intent { Id = pi, AmountPence = i.AmountPence, ApplicationFeePence = i.ApplicationFeePence, Destination = i.Destination };
            return new HoldResult(true, pi, false, null);
        }, ct);

    public Task CaptureAsync(string paymentIntentId, int amountPence, int applicationFeePence, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            var pi = s.Intents.GetValueOrDefault(paymentIntentId) ?? throw new PaymentException("No such payment.");
            if (pi.Status == "succeeded" && pi.CapturedPence == amountPence) return 0;   // the same capture again (as Stripe's idempotency key)
            if (pi.Status != "requires_capture") throw new PaymentException($"The payment is {pi.Status}.");
            if (amountPence > pi.AmountPence) throw new PaymentException("Can't take more than the hold.");
            pi.Status = amountPence == 0 ? "canceled" : "succeeded";
            pi.CapturedPence = amountPence;
            pi.ApplicationFeePence = applicationFeePence;
            return 0;
        }, ct);

    public Task ReleaseAsync(string paymentIntentId, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            if (s.Intents.TryGetValue(paymentIntentId, out var pi) && pi.Status == "requires_capture") pi.Status = "canceled";
            return 0;
        }, ct);

    public Task<ChargeResult> ChargeSavedCardAsync(SavedCardCharge i, CancellationToken ct) =>
        WithStateAsync(s =>
        {
            if (i.PaymentMethodId == "pm_fake_needs_auth") return new ChargeResult(false, null, "The bank wants the card holder to confirm this payment.");
            var pi = NewId(s, "pi");
            s.Intents[pi] = new Intent { Id = pi, AmountPence = i.AmountPence, Status = "succeeded", CapturedPence = i.AmountPence, Destination = i.Destination };
            return new ChargeResult(true, pi, null);
        }, ct);

    public Task<Intent?> IntentAsync(string id, CancellationToken ct) => WithStateAsync(s => s.Intents.GetValueOrDefault(id), ct);

    public Task<string> CreatePayoutAccountAsync(Guid assessorId, string email, CancellationToken ct) =>
        WithStateAsync(s => { var id = NewId(s, "acct"); s.Accounts[id] = false; return id; }, ct);

    public Task<string> PayoutOnboardingUrlAsync(string accountId, string refreshUrl, string returnUrl, CancellationToken ct) =>
        Task.FromResult($"{Portal}/dev/stripe/connect?account={Uri.EscapeDataString(accountId)}&return={Uri.EscapeDataString(returnUrl)}");

    public Task SetPayoutsReadyAsync(string accountId, CancellationToken ct) => WithStateAsync(s => { s.Accounts[accountId] = true; return 0; }, ct);

    public Task<bool> PayoutsReadyAsync(string accountId, CancellationToken ct) => WithStateAsync(s => s.Accounts.GetValueOrDefault(accountId), ct);

    public StripeEvent? ReadWebhook(string body, string? signatureHeader) => null;
}
