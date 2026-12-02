using System.Threading.RateLimiting;
using EcordiaAssess.Api;
using EcordiaAssess.Data;

// The Ecordia Assess partner API (spec 10): search, bookings, quotes and card holds, results and account linking for
// e-portfolio systems. Ecordia is its first client; other systems connect through the same API with their own keys.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAssess(builder.Configuration, builder.Environment);
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info = new() { Title = "Ecordia Assess partner API", Version = "v1",
        Description = "Send a key as 'Authorization: Bearer ea_…'. Act for a centre that has connected your system by sending your id for it in the 'Ecordia-Centre' header. Errors are RFC 7807 problem details. Booking events are posted to your webhook address, signed in the 'Ecordia-Signature' header." };
    return Task.CompletedTask;
}));
// snake_case in and out, as the documented fields (assessor_id, external_ref…).
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        var key = http.Request.Headers.Authorization.ToString();
        return RateLimitPartition.GetFixedWindowLimiter(key.Length > 20 ? key[..20] : http.Connection.RemoteIpAddress?.ToString() ?? "anon",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) });
    });
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.Use(async (http, next) =>
{
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    try { await next(); }
    catch (ApiProblem p) when (!http.Response.HasStarted)
    {
        http.Response.StatusCode = p.Status;
        await http.Response.WriteAsJsonAsync(new { type = "about:blank", title = p.Title, status = p.Status, detail = p.Detail }, options: null, contentType: "application/problem+json");
    }
    catch (EcordiaAssess.Data.Payments.PaymentException p) when (!http.Response.HasStarted)
    {
        http.Response.StatusCode = 402;
        await http.Response.WriteAsJsonAsync(new { type = "about:blank", title = "Payment problem", status = 402, detail = p.Message }, options: null, contentType: "application/problem+json");
    }
});

app.MapOpenApi("/openapi/v1.json");
app.UseSwaggerUI(o => { o.RoutePrefix = "docs"; o.SwaggerEndpoint("/openapi/v1.json", "Ecordia Assess partner API v1"); o.DocumentTitle = "Ecordia Assess partner API"; });
app.MapGet("/", () => Results.Redirect("/docs")).ExcludeFromDescription();
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).ExcludeFromDescription();
BuildVersion.Map(app);
PartnerApi.Map(app);
if (app.Environment.IsDevelopment()) PracticePortfolio.Map(app);

app.Run();
