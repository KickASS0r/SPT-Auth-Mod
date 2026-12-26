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

    private long _nextWarning, _nextForeign;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (IsForeignPage(context))
                {
                    WarnForeign(context);
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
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

    /// <summary>
    /// The browser on the server machine is let into the console without a password, whichever page asks. The server does
    /// not look where the connection behind the console's pages comes from; a page of somebody else must not use it.
    /// </summary>
    private static bool IsForeignPage(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/_blazor") || !IsServerMachine(context) || context.Request.Headers.Origin.ToString() is not { Length: > 0 } origin)
        {
            return false;
        }
        return !Uri.TryCreate(origin, UriKind.Absolute, out var page) || !string.Equals(page.Authority, Authority(context), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Host and port as <see cref="Uri.Authority"/> spells them, without the usual port of the scheme.</summary>
    private static string Authority(HttpContext context) =>
        Uri.TryCreate($"{context.Request.Scheme}://{context.Request.Host.Value}", UriKind.Absolute, out var here) ? here.Authority : "";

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

    private static bool IsDue(ref long due)
    {
        long now = Environment.TickCount64;
        long next = Interlocked.Read(ref due);
        return now >= next && Interlocked.CompareExchange(ref due, now + 60_000, next) == next;
    }

    private void WarnForeign(HttpContext context)
    {
        if (IsDue(ref _nextForeign))
        {
            context.RequestServices.GetService<ISptLogger<SicSignInGuard>>()?
                .Warning($"[Authenticator] Refused a connection to the web console (SIC) from another web page: {Http.ForLog(context.Request.Headers.Origin)}");
        }
    }

    private void Warn(HttpContext context)
    {
        if (!IsDue(ref _nextWarning))
        {
            return;
        }
        string from = Http.ClientIp(context) + (Http.IsDirect(context) ? "" : " (through a proxy)");
        context.RequestServices.GetService<ISptLogger<SicSignInGuard>>()?
            .Warning($"[Authenticator] Refused a web console (SIC) starting password from {from}. The shipped password and the one in http.json work on this machine only; change it there.");
    }
}
