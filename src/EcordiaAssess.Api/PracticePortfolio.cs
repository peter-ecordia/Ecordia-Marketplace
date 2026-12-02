using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EcordiaAssess.Data;

namespace EcordiaAssess.Api;

/// <summary>
/// A pretend e-portfolio for development copies (like Ecordiactive's /dev-idp): it stands in for Ecordia so the whole
/// API-first flow can be tried before Ecordia's side is built. It calls this API over HTTP with the practice key, as a
/// real partner would; receives and checks the signed webhooks; opens evidence with the signed token; and links an
/// assessor's account. Never mapped outside Development.
/// </summary>
public static class PracticePortfolio
{
    private static readonly ConcurrentQueue<(DateTime When, string Type, bool Signed, string Body)> Received = new();

    private static readonly (string Id, string Learner, string Title)[] Evidence =
    [
        ("ev-101", "Amy Clarke", "Unit 1: Reflective account on person-centred care"),
        ("ev-102", "Amy Clarke", "Unit 2: Witness statement from team leader"),
        ("ev-201", "Ben Hughes", "Unit 1: Professional discussion recording notes"),
        ("ev-202", "Ben Hughes", "Unit 4: Safeguarding case study"),
        ("ev-301", "Cara Singh", "Unit 3: Observation plan"),
    ];

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/dev/portfolio").ExcludeFromDescription();

        g.MapGet("", async (HttpContext http, IHttpClientFactory f, string? sent, string? error, string? user) =>
        {
            var api = Client(http, f);
            var assessors = await api.GetFromJsonAsync<JsonElement>("/v1/assessors");
            var options = string.Join("", assessors.EnumerateArray().Select(a => $"<option value=\"{a.GetProperty("id")}\">{E(a.GetProperty("name").GetString())} ({E(a.GetProperty("verification").GetProperty("status").GetString())})</option>"));
            var bookings = await api.GetFromJsonAsync<JsonElement>("/v1/bookings");
            var rows = string.Join("", bookings.EnumerateArray().Take(10).Select(b => $"<tr><td>{E(b.GetProperty("reference").GetString())}</td><td>{E(b.GetProperty("title").GetString())}</td><td>{E(b.GetProperty("status").GetString())}</td></tr>"));
            var events = string.Join("", Received.Reverse().Take(15).Select(e => $"<tr><td>{e.When.ToLocalTime():HH:mm:ss}</td><td>{E(e.Type)}</td><td>{(e.Signed ? "✓ signature checked" : "✗ bad signature")}</td></tr>"));
            var who = E(user ?? "practice-user-alex");
            var evidence = string.Join("", Evidence.Select(e => $"<label class=\"check\"><input type=\"checkbox\" name=\"evidence\" value=\"{e.Id}\"> {E(e.Learner)}: {E(e.Title)}</label>"));
            return Html("Practice e-portfolio", $"""
                <p class="muted">This stands in for Ecordia on a development copy. It books through the Ecordia Assess API with the practice key, as a centre's e-portfolio would. Practice Training Centre is connected.</p>
                {(sent is null ? "" : $"<p class=\"ok\">{E(sent)}</p>")}{(error is null ? "" : $"<p class=\"err\">{E(error)}</p>")}
                <section><h2>Book an assessor for this evidence</h2>
                <form method="post" action="/dev/portfolio/book">
                  <label>Assessor <select name="assessor">{options}</select></label>
                  <label>Title <input name="title" value="Practice evidence for assessment"></label>
                  <fieldset><legend>Evidence</legend>{evidence}</fieldset>
                  <label class="check"><input type="checkbox" name="allowAdding" value="true"> Let the assessor add observation records</label>
                  <label>Booked by <input name="by" value="Sam Patel"></label>
                  <button type="submit">Send request through the API</button>
                </form></section>
                <section><h2>Bookings (from GET /v1/bookings)</h2><table><tr><th>Reference</th><th>Title</th><th>Status</th></tr>{rows}</table>
                <p class="muted">Approve and pay from Ecordia Assess (centre@assess.test), or POST /v1/bookings/(id)/quote/approve.</p></section>
                <section><h2>Webhooks received</h2><table><tr><th>When</th><th>Event</th><th>Check</th></tr>{events}</table></section>
                <section><h2>Link an assessor's account</h2>
                <p class="muted">Signed in here as a centre user, the assessor types the code from their freelance portal (Linked accounts).</p>
                <form method="post" action="/dev/portfolio/link">
                  <label>Practice user id <input name="user" value="{who}"></label>
                  <label>Code <input name="code" inputmode="numeric"></label>
                  <button type="submit">Link to my freelance account</button>
                </form>
                <form method="post" action="/dev/portfolio/launch"><input type="hidden" name="user" value="{who}"><button type="submit">Switch to my freelance portal</button></form>
                </section>
                """);
        });

        g.MapPost("/book", async (HttpContext http, IHttpClientFactory f) =>
        {
            var form = await http.Request.ReadFormAsync();
            var chosen = form["evidence"].ToArray();
            var items = Evidence.Where(e => chosen.Contains(e.Id)).Select(e => new
            {
                title = e.Title, external_id = e.Id, learner_ref = e.Learner, view_url = $"{http.Request.Scheme}://{http.Request.Host}/dev/portfolio/evidence/{e.Id}",
            });
            var res = await Client(http, f).PostAsJsonAsync("/v1/bookings", new
            {
                assessor_id = Guid.Parse(form["assessor"]!), title = form["title"].ToString(), mode = "remote", learner_count = items.Select(i => i.learner_ref).Distinct().Count(),
                allow_adding = form["allowAdding"] == "true", add_types = form["allowAdding"] == "true" ? new[] { "observation" } : [],
                evidence = items, external_ref = $"practice-{Guid.NewGuid():N}"[..20], requested_by = new { name = form["by"].ToString() },
            });
            return await Back(res, "Request sent through POST /v1/bookings.");
        }).DisableAntiforgery();

        g.MapPost("/link", async (HttpContext http, IHttpClientFactory f) =>
        {
            var form = await http.Request.ReadFormAsync();
            var res = await Client(http, f).PostAsJsonAsync("/v1/account-links", new { code = form["code"].ToString(), external_user_id = form["user"].ToString(), label = "Practice Training Centre (Practice e-portfolio)" });
            return await Back(res, "Linked. The freelance portal now shows this account in its switcher.", form["user"]);
        }).DisableAntiforgery();

        g.MapPost("/launch", async (HttpContext http, IHttpClientFactory f) =>
        {
            var form = await http.Request.ReadFormAsync();
            var res = await Client(http, f).PostAsync($"/v1/account-links/{Uri.EscapeDataString(form["user"]!)}/launch", null);
            if (!res.IsSuccessStatusCode) return await Back(res, "");
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            return Results.Redirect(body.GetProperty("url").GetString()!);
        }).DisableAntiforgery();

        // A piece of evidence, opened through the assessor's signed, time-limited link.
        g.MapGet("/evidence/{id}", (string id, string? assess_token) =>
        {
            var e = Evidence.FirstOrDefault(x => x.Id == id);
            if (e.Id is null) return Results.NotFound();
            var claims = assess_token is null ? null : EvidenceLinks.Read(assess_token, DevSeeder.PracticeWebhookSecret);
            if (claims is not { } c)
                return Html("Sign in to the e-portfolio", "<p>This evidence opens for a centre user, or for a booked assessor through their link from Ecordia Assess. That link has expired or isn't valid.</p>");
            var add = c.GetProperty("add").GetBoolean();
            var who = c.TryGetProperty("reviewer", out var rv) && rv.ValueKind == JsonValueKind.String ? "the independent IQA reviewing a dispute" : "the booked assessor";
            return Html(e.Title, $"""
                <p class="muted">Practice evidence for {E(e.Learner)}. View only: no download. Opened by {who} through Ecordia Assess (booking {E(c.GetProperty("reference").GetString())}).</p>
                <section><p>Lorem ipsum practice content standing in for the learner's real evidence.</p></section>
                <p>{(add ? $"You may add: {E(c.GetProperty("types").GetString() is { Length: > 0 } t ? t : "any evidence")}. It's marked as added by you." : "View only: this centre hasn't allowed you to add evidence.")}</p>
                """);
        });

        // The webhook receiver: checks the signature as a partner must.
        g.MapPost("/webhook", async (HttpContext http) =>
        {
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var sig = http.Request.Headers["Ecordia-Signature"].ToString();
            var t = sig.Split(',').FirstOrDefault(p => p.StartsWith("t="))?[2..];
            var ok = t is not null && long.TryParse(t, out var unix) && Webhooks.Sign(DevSeeder.PracticeWebhookSecret, body, unix) == sig;
            Received.Enqueue((DateTime.UtcNow, http.Request.Headers["Ecordia-Event"].ToString(), ok, body));
            while (Received.Count > 100) Received.TryDequeue(out _);
            return ok ? Results.Ok() : Results.Unauthorized();
        }).DisableAntiforgery();

        g.MapGet("/webhooks.json", () => Results.Json(Received.Select(r => new { r.When, r.Type, r.Signed })));
    }

    private static HttpClient Client(HttpContext http, IHttpClientFactory f)
    {
        var c = f.CreateClient();
        c.BaseAddress = new Uri($"{http.Request.Scheme}://{http.Request.Host}");
        c.DefaultRequestHeaders.Authorization = new("Bearer", DevSeeder.PracticeApiKey);
        c.DefaultRequestHeaders.Add("Ecordia-Centre", DevSeeder.PracticeCentreExternalId);
        return c;
    }

    private static async Task<IResult> Back(HttpResponseMessage res, string ok, string? user = null)
    {
        if (res.IsSuccessStatusCode) return Results.Redirect($"/dev/portfolio?sent={Uri.EscapeDataString(ok)}{(user is null ? "" : "&user=" + Uri.EscapeDataString(user))}");
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        var detail = problem.TryGetProperty("detail", out var d) ? d.GetString() : res.StatusCode.ToString();
        return Results.Redirect($"/dev/portfolio?error={Uri.EscapeDataString(detail ?? "")}");
    }

    private const string Css = """
        <style>body{font-family:system-ui,sans-serif;max-width:900px;margin:24px auto;padding:0 16px;line-height:1.5;color:#1d1a17}section{border:1px solid #ddd;border-radius:8px;padding:12px 16px;margin:12px 0}
        label{display:block;margin:6px 0}.check{display:flex;gap:8px}input,select{font:inherit;padding:4px 8px;border:2px solid #6b7a73;border-radius:6px}button{font:inherit;padding:6px 14px;border:2px solid #6b7a73;border-radius:6px;background:#fff;cursor:pointer;margin:6px 0;min-height:36px}
        table{border-collapse:collapse;width:100%}td,th{text-align:left;padding:4px 8px;border-bottom:1px solid #ddd}.muted{color:#5f5850}.ok{background:#e7f5ee;border:1px solid #146c43;padding:8px;border-radius:8px}.err{background:#fdecea;border:1px solid #b42318;padding:8px;border-radius:8px}</style>
        """;

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static IResult Html(string title, string body) => Results.Content($"""
        <!DOCTYPE html><html lang="en-GB"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{E(title)}</title>
        {Css}</head>
        <body><h1>{E(title)}</h1>{body}</body></html>
        """, "text/html");
}
