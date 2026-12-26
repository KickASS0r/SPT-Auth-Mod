using SPTarkov.Server.Core.Models.Spt.Mod;
using Authenticator.Admin;
using SPTarkov.Server.Web;

namespace Authenticator;

// IModBlazorMetadata makes the SIC load the admin page from this assembly; without the mod folder the page is gone
public sealed record Metadata : IModMetadata, IModBlazorMetadata
{
    public string ModGuid { get; init; } = "com.kickass0r.authenticator";
    public string Name { get; init; } = "Authenticator";
    public string Author { get; init; } = "KickASS0r";
    public SemanticVersioning.Version Version { get; init; } = new("1.13.0", false);
#if SPT41
    public SemanticVersioning.Range SptVersion { get; init; } = new("~4.1.7", false);
#else
    // the server reports a prerelease version (5.0.0-BLEEDINGEDGEMODS), which ~5.0.0 would not match
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0-0", false);
#endif
    public List<string>? Contributors { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/KickASS0r/SPT-Auth-Mod";
    public bool HasPrepatcher { get; init; }
    public string License { get; init; } = "MIT";
    public string? WWWRootUrl { get; init; }
    public string? HomePage { get; init; } = AdminRoutes.Page;
    public string? HomePageDescription { get; init; } = "Password sign-in: accounts, sessions, setup codes and audit log";
}
