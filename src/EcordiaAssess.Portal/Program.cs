using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

// The Ecordia Assess portal: freelance assessors, centres and Ecordia's platform team. Server-rendered Razor Pages
// calling the same services as the partner API, in the same style as Ecordiatlas and Ecordiactive's console.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAssess(builder.Configuration, builder.Environment);
if (builder.Configuration.GetValue("Jobs:Enabled", builder.Environment.IsDevelopment())) builder.Services.AddAssessJobs();
// Sign-in cookie keys live in the database, so every copy of the portal reads the same cookies (no sign-outs on update).
builder.Services.AddDataProtection().SetApplicationName("EcordiaAssess.Portal").PersistKeysToDbContext<AssessDb>();
builder.Services.AddMemoryCache();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "ecordiaassess";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.LoginPath = "/SignIn";
        o.AccessDeniedPath = "/Choose";
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Assessor", p => p.RequireAuthenticatedUser().RequireClaim(PortalSession.ModeClaim, PortalSession.Assessor))
    .AddPolicy("Centre", p => p.RequireAuthenticatedUser().RequireClaim(PortalSession.ModeClaim, PortalSession.Centre))
    .AddPolicy("Platform", p => p.RequireAuthenticatedUser().RequireClaim(PortalSession.ModeClaim, PortalSession.Platform));
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Assessor", "Assessor");
    o.Conventions.AuthorizeFolder("/Centre", "Centre");
    o.Conventions.AuthorizeFolder("/Platform", "Platform");
    o.Conventions.AuthorizePage("/Choose");
    o.Conventions.AuthorizePage("/Alerts");
});
builder.Services.AddAntiforgery(o => o.Cookie.Name = "ecordiaassess.af");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    await DevSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AssessDb>());
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.Use(async (http, next) =>
{
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers.XFrameOptions = "DENY";
    // Forms may go on to Stripe's payment, payouts and card pages: a redirect after a form counts as its destination.
    http.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'; form-action 'self' https://checkout.stripe.com https://billing.stripe.com https://connect.stripe.com";
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<PortalSessionMiddleware>();
app.UseAuthorization();
app.MapRazorPages();
PortalEndpoints.Map(app);
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
EcordiaAssess.Portal.BuildVersion.Map(app);

app.Run();
