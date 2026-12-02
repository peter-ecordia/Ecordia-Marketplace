using System.Reflection;

namespace EcordiaAssess.Portal;

/// <summary>
/// Which build this is: when it was made and the commit it came from. A Release build stamps both into the assembly
/// (Directory.Build.targets at the top of the repo). /version.json gives them to anyone, signed in or not, so that
/// what is live can be told from outside (the guides-go-live check reads it). Nothing secret is in it.
/// </summary>
public static class BuildVersion
{
    /// <summary>When it was built (UTC), or empty for a build that was not stamped.</summary>
    public static readonly string Built = Stamp("BuildTimeUtc");

    /// <summary>The commit's first 7 characters, or empty when it is not known.</summary>
    public static readonly string Commit = FirstCommit(Stamp("BuildCommit"),
        Environment.GetEnvironmentVariable("SOURCE_COMMIT"), Environment.GetEnvironmentVariable("SCM_COMMIT_ID"));

    /// <summary>"time built-commit", the same shape as ecordiapp's app-files.json; "development" when not stamped.</summary>
    public static readonly string Version = Built == "" ? "development" : Commit == "" ? Built : $"{Built}-{Commit}";

    static string Stamp(string key) =>
        typeof(BuildVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";

    static string FirstCommit(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            var s = (c ?? "").Trim().ToLowerInvariant();
            if (s.Length is >= 7 and <= 40 && s.All(Uri.IsHexDigit)) return s[..7];
        }
        return "";
    }

    /// <summary>GET /version.json, with no sign-in.</summary>
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/version.json", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { version = Version, built = Built, commit = Commit });
        }).AllowAnonymous().ExcludeFromDescription();
}
