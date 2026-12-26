using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Web.Services;
using SPTarkov.Server.Web.Utils;

namespace Authenticator;

/// <summary>
/// Asks for the password of a web console (SIC) administrator before a mod is installed. The console lets visitors on the
/// server machine in without one, and those may even set passwords. So a password only counts when it is no starting
/// password and no account was changed since this server started. Who can change accounts and restart the server is not
/// kept out; only requireCredentialsOnLocalhost in http.json does that.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SicPassword(HttpConfig http, AuthService web, IServiceProvider services, ISptLogger<SicPassword> logger)
{
    private const string Shipped = "spt";
    // wrong tries here must not lock the sign-in page of anybody
    private static readonly IPAddress Address = IPAddress.Parse("127.83.73.67");
    // a new password is in memory a moment before it is in the file
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
    private static readonly string AccountsFile = Path.GetFullPath(Path.Combine("user", "credentials", "credentials.json"));

    private readonly SemaphoreSlim _one = new(1);
    private DateTime? _loaded;
#if SPTAUTH_UPDATE_TEST
    /// <summary>Only in test builds: the tests of the installation itself have no account.</summary>
    internal bool Trust { get; set; }
#endif

    /// <summary>The server has just loaded the accounts. Only the time of the file is looked at, never its content.</summary>
    public void Loaded() => _loaded ??= Changed();

    /// <summary>Throws <see cref="PackageException"/> unless this is the password of an administrator.</summary>
    public async Task CheckAsync(string user, string password)
    {
#if SPTAUTH_UPDATE_TEST
        if (Trust)
        {
            return;
        }
#endif
        await _one.WaitAsync();
        try
        {
            CheckUnchanged();
            if (password == Shipped || password == http.WebAuthenticationConfig?.DefaultUser?.Password)
            {
                throw new PackageException("password-starting");
            }
            var context = new DefaultHttpContext { RequestServices = services };
            context.Connection.RemoteIpAddress = context.Connection.LocalIpAddress = Address;
            context.Request.Host = new HostString("localhost");
            // the server has to see this as a request from its own machine, like the page that asks
            var app = new ApplicationBuilder(services);
            app.UseLocalVisitorDetection();
            app.Run(_ => Task.CompletedTask);
            await app.Build()(context);

            var attempt = await web.SignInAsync(user, password, context);
            if (attempt.Wait > TimeSpan.Zero)
            {
                throw new PackageException("password-wait", Math.Ceiling(attempt.Wait.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s");
            }
            if (attempt.User is not { } found || !found.HasClaim("isAdministrator", "true"))
            {
                logger.Warning($"[Authenticator] Wrong password for the installation of mods, user \"{Http.ForLog(user, 60)}\".");
                throw new PackageException("password");
            }
            if (AuthService.MustChangePassword(found))
            {
                throw new PackageException("password-starting");
            }
            // set while it was being checked
            await Task.Delay(Settle);
            CheckUnchanged();
        }
        finally
        {
            _one.Release();
        }
    }

    private void CheckUnchanged()
    {
        if (_loaded is not { } loaded)
        {
            throw new PackageException("password-early");
        }
        if (Changed() != loaded)
        {
            logger.Warning("[Authenticator] No mods are installed: accounts of the web console (SIC) were changed since the server started. They count after the next start.");
            throw new PackageException("password-changed");
        }
    }

    private static DateTime Changed() => File.GetLastWriteTimeUtc(AccountsFile);
}
