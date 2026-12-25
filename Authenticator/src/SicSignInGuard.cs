using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Web.Services;

namespace Authenticator;

/// <summary>
/// The second half of <see cref="SicGuard"/>: a starting password is refused from other machines whatever the account is
/// called, because the server only knows the name that http.json holds today. Nothing is stored or changed.
/// Works also with Enabled = false.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SicSignInGuard(AuthSettings settings, HttpConfig http) : IStartupFilter
{
    private const string SignInPath = "/spt-web-auth/login";
    private const string ChangePasswordPath = "/spt-web-auth/change-password";
    private const string Scheme = "SptWebCookie";
    private const string Shipped = "spt";
    private const string PasswordField = "password";
    private const int MaxFormBytes = 64 * 1024;

    private long _nextWarning;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (settings.Options.ProtectSicDefaultUser && HttpMethods.IsPost(context.Request.Method) && http.WebAuthenticationConfig is { Enabled: true }
                    && !IsServerMachine(context) && !await AllowAsync(context))
                {
                    return;
                }
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>False when the request was answered here.</summary>
    private async Task<bool> AllowAsync(HttpContext context)
    {
        string path = (context.Request.Path.Value ?? "").TrimEnd('/');
        if (path.Equals(ChangePasswordPath, StringComparison.OrdinalIgnoreCase))
        {
            // signed in before this rule was there: the account is not taken over from outside either
            var signedIn = await context.AuthenticateAsync(Scheme);
            if (signedIn.Principal is not { } user || !AuthService.MustChangePassword(user))
            {
                return true;
            }
            Warn(context);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return false;
        }
        if (!path.Equals(SignInPath, StringComparison.OrdinalIgnoreCase) || !context.Request.HasFormContentType)
        {
            return true;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxFormBytes;
        }
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            context.Response.StatusCode = (ex as BadHttpRequestException)?.StatusCode ?? StatusCodes.Status400BadRequest;
            return false;
        }
        string password = form[PasswordField].ToString();
        if (password != Shipped && password != http.WebAuthenticationConfig.DefaultUser?.Password)
        {
            return true;
        }
        // the server checks a password that nobody has: same answer, same time and same limit on tries as for any wrong one
        var fields = form.ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
        fields[PasswordField] = new StringValues(Guid.NewGuid().ToString("N"));
        context.Request.Form = new FormCollection(fields);
        Warn(context);
        return true;
    }

    /// <summary>This runs before the server applies X-Forwarded-For, so a named proxy means somebody else.</summary>
    private static bool IsServerMachine(HttpContext context) => Http.IsLocal(context) && Http.IsDirect(context);

    private void Warn(HttpContext context)
    {
        long now = Environment.TickCount64;
        long next = Interlocked.Read(ref _nextWarning);
        if (now < next || Interlocked.CompareExchange(ref _nextWarning, now + 60_000, next) != next)
        {
            return;
        }
        string from = Http.ClientIp(context) + (Http.IsDirect(context) ? "" : " (through a proxy)");
        context.RequestServices.GetService<ISptLogger<SicSignInGuard>>()?
            .Warning($"[Authenticator] Refused a web console (SIC) starting password from {from}. The shipped password and the one in http.json work on this machine only; change it there.");
    }
}
