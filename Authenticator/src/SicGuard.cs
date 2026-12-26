using System.Net;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Web.Services;

namespace Authenticator;

/// <summary>
/// The server ships with a web console user whose password is the same everywhere, and accepts it from every address.
/// Until the owner has changed that password, this keeps it usable on the server machine only.
/// The switch AllowDefaultUserFromAnyIp is changed in memory, never in http.json, so removing the mod removes the effect.
/// <see cref="SicSignInGuard"/> does the same for accounts that http.json does not name any more.
/// Works also with Enabled = false.
/// </summary>
// runs before the server starts to listen (load order below GameCallbacks), so there is no unprotected moment
[Injectable(InjectionType.Singleton, typePriority: OnLoadOrder.Preload + 100)]
public sealed class SicGuard(HttpConfig http, AuthService web, AuthSettings settings, SicPassword password, ISptLogger<SicGuard> logger) : IOnLoad, IOnUpdate
{
    private const int CheckSeconds = 10;
    private readonly object _lock = new();

    // the object this class switched off; the web console's editor puts a new object there when somebody applies a change
    private WebAuthenticationConfig? _switchedOff;
    private bool _announced;
    private bool _known;
    private bool _starting;
    private string? _toldProblem;

    /// <summary>True while the default user is refused from other machines because of its starting password.</summary>
    public bool Locked
    {
        get
        {
            lock (_lock)
            {
                // without sign-in there is nothing a password could keep out
                return _switchedOff is not null && _announced && http.WebAuthenticationConfig is { Enabled: true };
            }
        }
    }

    /// <summary>
    /// What this mod does not prevent: "open" (http.json lets everybody into the console without a sign-in) or "starting"
    /// (the starting password works from other machines, ProtectSicDefaultUser is off). Null when there is nothing to say.
    /// </summary>
    public string? Problem
    {
        get
        {
            if (http.WebAuthenticationConfig is not { } config)
            {
                return null;
            }
            // also when the server listens on this machine only: a proxy or tunnel here lets everybody in
            if (!config.Enabled)
            {
                return "open";
            }
            if (IPAddress.TryParse(http.Ip, out var ip) && IPAddress.IsLoopback(ip))
            {
                return null;
            }
            lock (_lock)
            {
                return _starting && !settings.Options.ProtectSicDefaultUser && config is { EnableDefaultUser: true, AllowDefaultUserFromAnyIp: true } ? "starting" : null;
            }
        }
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        // the credentials are not loaded yet: lock first, the first check afterwards lifts it when it is not needed
        lock (_lock)
        {
            if (settings.Options.ProtectSicDefaultUser)
            {
                SwitchOff();
            }
        }
        return Task.CompletedTask;
    }

    public Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (_known && secondsSinceLastRun < CheckSeconds)
        {
            return Task.FromResult(false);
        }
        bool starting;
        try
        {
            starting = web.DefaultUserRequiresPasswordChange();
        }
        catch (Exception ex)
        {
            // not known: stay locked and ask again
            logger.Debug($"[Authenticator] Web console password state not available yet: {ex.Message}");
            return Task.FromResult(true);
        }
        password.Loaded();
        lock (_lock)
        {
            _starting = starting;
            _known = true;
        }
        TellProblem();
        if (!settings.Options.ProtectSicDefaultUser)
        {
            return Task.FromResult(true);
        }
        lock (_lock)
        {
            if (starting)
            {
                SwitchOff();
                if (_switchedOff is not null && !_announced && http.WebAuthenticationConfig.Enabled)
                {
                    logger.Warning("[Authenticator] The web console (SIC) user still has its starting password. It is accepted on this machine only until you change it: open the SIC here and sign in.");
                }
            }
            else if (_switchedOff is { } mine)
            {
                // a new object with "false" is somebody's decision; only the own change is taken back
                if (ReferenceEquals(mine, http.WebAuthenticationConfig))
                {
                    mine.AllowDefaultUserFromAnyIp = true;
                }
                _switchedOff = null;
                if (_announced)
                {
                    logger.Success("[Authenticator] The web console (SIC) password was changed, the setting from http.json applies again.");
                }
            }
            _announced = starting;
        }
        return Task.FromResult(true);
    }

    private void TellProblem()
    {
        string? problem = Problem;
        if (problem == _toldProblem)
        {
            return;
        }
        _toldProblem = problem;
        if (problem == "open")
        {
            logger.Warning("[Authenticator] The web console (SIC) is open to everybody who reaches this server: sign-in is switched off in http.json (webAuthenticationConfig.enabled).");
        }
        else if (problem == "starting")
        {
            logger.Warning("[Authenticator] The web console (SIC) user still has its starting password and works from other machines (config.json: ProtectSicDefaultUser is off). Change the password.");
        }
    }

    private void SwitchOff()
    {
        var config = http.WebAuthenticationConfig;
        if (config is { AllowDefaultUserFromAnyIp: true })
        {
            config.AllowDefaultUserFromAnyIp = false;
            _switchedOff = config;
        }
        else if (!ReferenceEquals(config, _switchedOff))
        {
            _switchedOff = null; // false by the owner's choice
        }
    }
}
