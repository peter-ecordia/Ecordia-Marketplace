using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data.Payments;

/// <summary>
/// Stripe over its REST API (API version pinned to 2024-06-20, as Ecordiatlas and Ecordiactive). Card holds are
/// PaymentIntents with capture_method=manual and a Connect destination (the assessor's account) and application fee
/// (Ecordia's booking fee with its VAT). Not yet run against a real Stripe account: test it in Stripe test mode first.
/// </summary>
public sealed class StripePayments(HttpClient http, IOptions<PaymentOptions> options, AssessDb db) : IPayments
{
    private const string Api = "https://api.stripe.com/v1/";
    public bool TestMode => false;
    public bool Available => !string.IsNullOrWhiteSpace(options.Value.SecretKey);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string>>? form, CancellationToken ct, string? idempotencyKey = null)
    {
        using var req = new HttpRequestMessage(method, Api + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.SecretKey);
        req.Headers.Add("Stripe-Version", "2024-06-20");
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        if (form is not null) req.Content = new FormUrlEncodedContent(form);
        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement.Clone();
        if (!res.IsSuccessStatusCode)
        {
            var err = root.TryGetProperty("error", out var e) ? e : default;
            var code = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("code", out var c) ? c.GetString() : null;
            var msg = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) ? m.GetString() : body;
            throw new PaymentException(code is "authentication_required" ? "authentication_required" : msg ?? "Stripe refused the request.");
        }
        return root;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static DateTime? Time(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(v.GetInt64()).UtcDateTime : null;
    private static string Id(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : Str(v, "id") ?? "" : "";

    private static IEnumerable<KeyValuePair<string, string>> Marks(string prefix) =>
        [new($"{prefix}[product]", StripeMarks.Product)];

    /// <summary>The 20% VAT tax rate, made once and remembered in asm.Setting.</summary>
    private async Task<string> VatRateIdAsync(CancellationToken ct)
    {
        var settings = new SettingsService(db);
        var all = await settings.AllAsync(ct);
        if (all.TryGetValue("stripe.vat_rate_id", out var id) && id.Length > 0) return id;
        var rate = await SendAsync(HttpMethod.Post, "tax_rates",
        [
            new("display_name", "VAT"), new("percentage", "20"), new("inclusive", "false"), new("country", "GB"),
            new("jurisdiction", "GB"), new("description", "UK VAT at 20% (Ecordia Assess)"), .. Marks("metadata"),
        ], ct);
        await settings.SetAsync("stripe.vat_rate_id", Str(rate, "id")!, "system", ct);
        await db.SaveChangesAsync(ct);
        return Str(rate, "id")!;
    }

    public async Task<(string ProductId, string PriceId)> EnsurePriceAsync(string item, string name, string interval, int amountPence, string? productId, CancellationToken ct)
    {
        if (productId is null)
        {
            var product = await SendAsync(HttpMethod.Post, "products", [new("name", $"Ecordia Assess: {name}"), new("metadata[item]", item), .. Marks("metadata")], ct);
            productId = Str(product, "id")!;
        }
        var price = await SendAsync(HttpMethod.Post, "prices",
        [
            new("product", productId), new("currency", "gbp"), new("unit_amount", amountPence.ToString(CultureInfo.InvariantCulture)),
            new("recurring[interval]", interval), new("tax_behavior", "exclusive"), new("metadata[item]", item), .. Marks("metadata"),
        ], ct);
        return (productId, Str(price, "id")!);
    }

    public async Task<(string CouponId, string PromotionCodeId)> CreateDiscountAsync(DiscountCode code, IReadOnlyList<string> productIds, CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>> { new("name", code.Code), new("duration", code.Duration) };
        if (code.PercentOff is { } p) form.Add(new("percent_off", p.ToString(CultureInfo.InvariantCulture)));
        else { form.Add(new("amount_off", (code.AmountOffPence ?? 0).ToString(CultureInfo.InvariantCulture))); form.Add(new("currency", "gbp")); }
        if (code.Duration == "repeating") form.Add(new("duration_in_months", ((code.Years ?? 1) * 12).ToString(CultureInfo.InvariantCulture)));
        // Only this product's own products, so the code can't be used on Pro Candidate, Ecordiatlas or Ecordiactive.
        for (var i = 0; i < productIds.Count; i++) form.Add(new($"applies_to[products][{i}]", productIds[i]));
        if (code.EndsOn is { } end) form.Add(new("redeem_by", new DateTimeOffset(end.ToDateTime(new TimeOnly(23, 59)), TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        if (code.MaxUses is { } max) form.Add(new("max_redemptions", max.ToString(CultureInfo.InvariantCulture)));
        form.AddRange(Marks("metadata"));
        var coupon = await SendAsync(HttpMethod.Post, "coupons", form, ct);
        var promo = await SendAsync(HttpMethod.Post, "promotion_codes", [new("coupon", Str(coupon, "id")!), new("code", code.Code), new("active", code.Active ? "true" : "false"), .. Marks("metadata")], ct);
        return (Str(coupon, "id")!, Str(promo, "id")!);
    }

    public async Task SetPromotionActiveAsync(string promotionCodeId, bool active, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"promotion_codes/{promotionCodeId}", [new("active", active ? "true" : "false")], ct);

    public async Task<CheckoutStart> StartSubscriptionAsync(SubscriptionCheckout i, CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("mode", "subscription"), new("line_items[0][price]", i.PriceId), new("line_items[0][quantity]", "1"),
            new("subscription_data[default_tax_rates][0]", await VatRateIdAsync(ct)),
            new("client_reference_id", $"{StripeMarks.ReferencePrefix}sub-{i.AssessorId}"),
            new("success_url", i.SuccessUrl), new("cancel_url", i.CancelUrl), new("payment_method_types[0]", "card"),
            new("custom_text[submit][message]", i.SubmitMessage),
            new("subscription_data[metadata][assessor_id]", i.AssessorId.ToString()), new("subscription_data[metadata][item]", i.Item),
            new("metadata[assessor_id]", i.AssessorId.ToString()),
        };
        form.AddRange(Marks("metadata"));
        form.AddRange(Marks("subscription_data[metadata]"));
        if (i.CustomerId is not null) form.Add(new("customer", i.CustomerId)); else form.Add(new("customer_email", i.Email));
        if (i.PromotionCodeId is not null) form.Add(new("discounts[0][promotion_code]", i.PromotionCodeId));
        if (i.FreeMonths > 0)
        {
            // A free period: nothing charged until it ends, the card still collected now (payment_method_collection always).
            form.Add(new("subscription_data[trial_end]", new DateTimeOffset(DateTime.UtcNow.AddMonths(i.FreeMonths)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
            form.Add(new("payment_method_collection", "always"));
        }
        var s = await SendAsync(HttpMethod.Post, "checkout/sessions", form, ct);
        return new CheckoutStart(Str(s, "id")!, Str(s, "url")!);
    }

    public async Task<CheckoutRead> ReadCheckoutAsync(string sessionId, CancellationToken ct)
    {
        var s = await SendAsync(HttpMethod.Get, $"checkout/sessions/{sessionId}?expand[]=payment_intent", null, ct);
        var pi = s.TryGetProperty("payment_intent", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        var discount = s.TryGetProperty("total_details", out var td) ? Int(td, "amount_discount") : 0;
        return new CheckoutRead(Str(s, "id")!, Str(s, "status") == "complete", Str(s, "client_reference_id"), Id(s, "customer"),
            Id(s, "subscription") is { Length: > 0 } sub ? sub : null,
            pi.ValueKind == JsonValueKind.Object ? Str(pi, "id") : null,
            pi.ValueKind == JsonValueKind.Object ? Id(pi, "payment_method") : null, discount);
    }

    public async Task<SubscriptionRead> ReadSubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        var s = await SendAsync(HttpMethod.Get, $"subscriptions/{subscriptionId}?expand[]=default_payment_method", null, ct);
        string? price = null;
        if (s.TryGetProperty("items", out var items) && items.TryGetProperty("data", out var data) && data.GetArrayLength() > 0)
            price = Id(data[0], "price");
        var meta = s.TryGetProperty("metadata", out var m) ? m : default;
        Guid? assessor = meta.ValueKind == JsonValueKind.Object && Guid.TryParse(Str(meta, "assessor_id"), out var a) ? a : null;
        string? fingerprint = null;
        if (s.TryGetProperty("default_payment_method", out var pm) && pm.ValueKind == JsonValueKind.Object && pm.TryGetProperty("card", out var card))
            fingerprint = Str(card, "fingerprint");
        var trialEnd = Time(s, "trial_end");
        return new SubscriptionRead(Str(s, "id")!, Str(s, "status")!, s.TryGetProperty("cancel_at_period_end", out var c) && c.GetBoolean(),
            Time(s, "current_period_end"), price, Id(s, "customer"), assessor, trialEnd > DateTime.UtcNow ? trialEnd : null, fingerprint);
    }

    public async Task SetCancelAtPeriodEndAsync(string subscriptionId, bool cancel, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"subscriptions/{subscriptionId}", [new("cancel_at_period_end", cancel ? "true" : "false")], ct);

    public async Task SetNextPaymentAsync(string subscriptionId, DateTime untilUtc, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"subscriptions/{subscriptionId}",
        [
            new("trial_end", untilUtc <= DateTime.UtcNow.AddMinutes(1) ? "now" : new DateTimeOffset(untilUtc).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new("proration_behavior", "none"),
        ], ct);

    public async Task<IReadOnlyList<InvoiceRead>> ReadInvoicesAsync(string subscriptionId, CancellationToken ct)
    {
        var list = await SendAsync(HttpMethod.Get, $"invoices?subscription={Uri.EscapeDataString(subscriptionId)}&limit=24", null, ct);
        var result = new List<InvoiceRead>();
        foreach (var inv in list.GetProperty("data").EnumerateArray())
        {
            var discount = inv.TryGetProperty("total_discount_amounts", out var tda) && tda.ValueKind == JsonValueKind.Array ? tda.EnumerateArray().Sum(d => Int(d, "amount")) : 0;
            result.Add(new InvoiceRead(Str(inv, "id")!, Str(inv, "status") ?? "", Int(inv, "subtotal"), discount, Int(inv, "tax"), Int(inv, "total"),
                Str(inv, "hosted_invoice_url"), Time(inv, "created") ?? DateTime.UtcNow));
        }
        return result;
    }

    public async Task<string> CardAndInvoicesUrlAsync(string customerId, string returnUrl, CancellationToken ct) =>
        Str(await SendAsync(HttpMethod.Post, "billing_portal/sessions", [new("customer", customerId), new("return_url", returnUrl)], ct), "url")!;

    public async Task<CheckoutStart> StartHoldAsync(HoldCheckout i, CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("mode", "payment"), new("payment_method_types[0]", "card"),
            new("line_items[0][price_data][currency]", "gbp"),
            new("line_items[0][price_data][unit_amount]", i.AmountPence.ToString(CultureInfo.InvariantCulture)),
            new("line_items[0][price_data][product_data][name]", i.Description),
            new("line_items[0][quantity]", "1"),
            new("payment_intent_data[capture_method]", "manual"),
            new("payment_intent_data[setup_future_usage]", "off_session"),
            new("payment_intent_data[application_fee_amount]", i.ApplicationFeePence.ToString(CultureInfo.InvariantCulture)),
            new("payment_intent_data[transfer_data][destination]", i.Destination),
            new("payment_intent_data[description]", $"Ecordia Assess booking {i.Reference}"),
            new("payment_intent_data[metadata][booking_id]", i.BookingId.ToString()),
            new("client_reference_id", $"{StripeMarks.ReferencePrefix}hold-{i.BookingId}"),
            new("success_url", i.SuccessUrl), new("cancel_url", i.CancelUrl),
            new("custom_text[submit][message]", "This places a hold on your card, not a charge. You're charged only for the work done, never more than this."),
        };
        form.AddRange(Marks("metadata"));
        form.AddRange(Marks("payment_intent_data[metadata]"));
        if (i.CustomerId is not null) form.Add(new("customer", i.CustomerId));
        else { form.Add(new("customer_creation", "always")); form.Add(new("customer_email", i.Email)); }
        var s = await SendAsync(HttpMethod.Post, "checkout/sessions", form, ct);
        return new CheckoutStart(Str(s, "id")!, Str(s, "url")!);
    }

    public async Task<HoldResult> PlaceHoldAsync(OffSessionHold i, CancellationToken ct)
    {
        try
        {
            var pi = await SendAsync(HttpMethod.Post, "payment_intents",
            [
                new("amount", i.AmountPence.ToString(CultureInfo.InvariantCulture)), new("currency", "gbp"),
                new("customer", i.CustomerId), new("payment_method", i.PaymentMethodId), new("off_session", "true"), new("confirm", "true"),
                new("capture_method", "manual"), new("application_fee_amount", i.ApplicationFeePence.ToString(CultureInfo.InvariantCulture)),
                new("transfer_data[destination]", i.Destination), new("description", $"Ecordia Assess booking {i.Reference}: {i.Description}"),
                new("metadata[booking_id]", i.BookingId.ToString()), .. Marks("metadata"),
            ], ct, idempotencyKey: $"hold-{i.BookingId}-{i.AmountPence}-{DateTime.UtcNow:yyyyMMddHH}");
            return Str(pi, "status") == "requires_capture" ? new HoldResult(true, Str(pi, "id"), false, null)
                : new HoldResult(false, Str(pi, "id"), true, "The bank wants the card holder to confirm this payment.");
        }
        catch (PaymentException e) when (e.Message == "authentication_required")
        {
            return new HoldResult(false, null, true, "The bank wants the card holder to confirm this payment.");
        }
        catch (PaymentException e)
        {
            return new HoldResult(false, null, false, e.Message);
        }
    }

    public async Task CaptureAsync(string paymentIntentId, int amountPence, int applicationFeePence, CancellationToken ct)
    {
        if (amountPence <= 0) { await ReleaseAsync(paymentIntentId, ct); return; }
        await SendAsync(HttpMethod.Post, $"payment_intents/{paymentIntentId}/capture",
            [new("amount_to_capture", amountPence.ToString(CultureInfo.InvariantCulture)), new("application_fee_amount", applicationFeePence.ToString(CultureInfo.InvariantCulture))],
            ct, idempotencyKey: $"capture-{paymentIntentId}");
    }

    public async Task ReleaseAsync(string paymentIntentId, CancellationToken ct)
    {
        try { await SendAsync(HttpMethod.Post, $"payment_intents/{paymentIntentId}/cancel", [], ct); }
        catch (PaymentException) { /* already released or captured */ }
    }

    public async Task<ChargeResult> ChargeSavedCardAsync(SavedCardCharge i, CancellationToken ct)
    {
        try
        {
            var pm = i.PaymentMethodId;
            if (pm is null)
            {
                // The customer's default card (an assessor's, saved with their listing subscription).
                var customer = await SendAsync(HttpMethod.Get, $"customers/{i.CustomerId}", null, ct);
                pm = customer.TryGetProperty("invoice_settings", out var inv) ? Id(inv, "default_payment_method") : "";
                if (string.IsNullOrEmpty(pm))
                {
                    var list = await SendAsync(HttpMethod.Get, $"payment_methods?customer={Uri.EscapeDataString(i.CustomerId)}&type=card&limit=1", null, ct);
                    pm = list.GetProperty("data").EnumerateArray().Select(x => Str(x, "id")).FirstOrDefault();
                }
                if (string.IsNullOrEmpty(pm)) return new ChargeResult(false, null, "There's no card on file.");
            }
            var pi = await SendAsync(HttpMethod.Post, "payment_intents",
            [
                new("amount", i.AmountPence.ToString(CultureInfo.InvariantCulture)), new("currency", "gbp"), new("customer", i.CustomerId),
                new("payment_method", pm), new("off_session", "true"), new("confirm", "true"), new("transfer_data[destination]", i.Destination),
                new("description", i.Description), new("metadata[reference]", i.Reference.ToString()), .. Marks("metadata"),
            ], ct, idempotencyKey: $"charge-{i.Reference}");
            return Str(pi, "status") == "succeeded" ? new ChargeResult(true, Str(pi, "id"), null) : new ChargeResult(false, Str(pi, "id"), "The bank wants the card holder to confirm this payment.");
        }
        catch (PaymentException e) { return new ChargeResult(false, null, e.Message); }
    }

    public async Task<string> CreatePayoutAccountAsync(Guid assessorId, string email, CancellationToken ct) =>
        Str(await SendAsync(HttpMethod.Post, "accounts",
        [
            new("type", "express"), new("country", "GB"), new("email", email), new("business_type", "individual"),
            new("capabilities[transfers][requested]", "true"), new("metadata[assessor_id]", assessorId.ToString()), .. Marks("metadata"),
        ], ct), "id")!;

    public async Task<string> PayoutOnboardingUrlAsync(string accountId, string refreshUrl, string returnUrl, CancellationToken ct) =>
        Str(await SendAsync(HttpMethod.Post, "account_links",
            [new("account", accountId), new("refresh_url", refreshUrl), new("return_url", returnUrl), new("type", "account_onboarding")], ct), "url")!;

    public async Task<bool> PayoutsReadyAsync(string accountId, CancellationToken ct)
    {
        var a = await SendAsync(HttpMethod.Get, $"accounts/{accountId}", null, ct);
        return a.TryGetProperty("capabilities", out var caps) && Str(caps, "transfers") == "active"
            && a.TryGetProperty("payouts_enabled", out var pe) && pe.GetBoolean();
    }

    public StripeEvent? ReadWebhook(string body, string? signatureHeader)
    {
        var secret = options.Value.WebhookSecret;
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signatureHeader)) return null;
        var parts = signatureHeader.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToList();
        var t = parts.FirstOrDefault(p => p[0] == "t")?[1];
        if (t is null || !long.TryParse(t, out var ts) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) > 300) return null;
        var expected = Secrets.Hmac(secret, $"{t}.{body}");
        if (!parts.Any(p => p[0] == "v1" && Secrets.SameHex(p[1], expected))) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new StripeEvent(Str(root, "id")!, Str(root, "type")!, root.GetProperty("data").GetProperty("object").Clone());
    }
}
