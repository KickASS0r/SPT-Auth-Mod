using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using SPTarkov.DI.Annotations;
using SptAuth.Shared;

namespace SptAuth.Server;

/// <summary>
/// The web server waits up to 30 seconds for open requests before it ends, and says nothing about it. A browser page
/// with a live view (Satellite, "text/event-stream") keeps its request open until the page is closed. So this counts
/// the open requests and, once the server is stopping, ends those that would never end by themselves, gives the others
/// a moment to finish, and names in the console what the server is waiting for.
/// Nothing is lost by that: "stop" saves the profiles before the server starts to stop.
/// </summary>
// first of all filters: a mod that answers its own requests in front of this one would not be counted
[Injectable(InjectionType.Singleton, int.MinValue)]
public sealed class OpenRequests(IHostApplicationLifetime lifetime) : IStartupFilter
{
    /// <summary>WebSockets of the web console close themselves when the server stops.</summary>
    private static readonly TimeSpan SocketGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RequestGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Repeat = TimeSpan.FromSeconds(10);

    private sealed class Entry(HttpContext context, string name, bool socket)
    {
        public readonly HttpContext Context = context;
        public readonly string Name = name;
        public readonly bool Socket = socket;
        public bool Ended;
    }

    private readonly ConcurrentDictionary<Entry, byte> _open = new();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            lifetime.ApplicationStopping.Register(OnStopping);
            app.Use(async (context, nextMiddleware) =>
            {
                var entry = new Entry(context, NameOf(context), context.WebSockets.IsWebSocketRequest || context.Request.Headers.Upgrade.Count > 0);
                _open.TryAdd(entry, 0);
                try { await nextMiddleware(context); }
                finally
                {
                    // the context is used again for the next request: never touch it after this
                    lock (entry) entry.Ended = true;
                    _open.TryRemove(entry, out _);
                }
            });
            next(app);
        };
    }

    /// <summary>Path and address only, without ids: the path of the game's WebSocket ends with the session token.</summary>
    private static string NameOf(HttpContext context)
    {
        string path = Regex.Replace(context.Request.Path.Value ?? "/", "[A-Za-z0-9_-]{20,}", "...");
        if (path.Length > 100) path = path[..100] + "...";
        var ip = context.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();
        return $"{path} ({ip})";
    }

    private void OnStopping()
    {
        // a background thread: it never keeps the process alive and also works when the thread pool is busy
        new Thread(Watch) { IsBackground = true, Name = "SPT AUTH shutdown" }.Start();
    }

    private void Watch()
    {
        var clock = Stopwatch.StartNew();
        var said = TimeSpan.Zero;
        bool waitingSaid = false;
        while (true)
        {
            try
            {
                var closed = new List<string>();
                foreach (var entry in _open.Keys)
                {
                    bool stream = false;
                    lock (entry)
                    {
                        if (entry.Ended) continue;
                        stream = entry.Context.Response.ContentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;
                        if (entry.Context.RequestAborted.IsCancellationRequested) continue;
                        if (!stream && clock.Elapsed < (entry.Socket ? SocketGrace : RequestGrace)) continue;
                        // inside the lock: afterwards the context may already belong to the next request. The web server
                        // tells the mod that serves the request on another thread, so this does not wait for it.
                        entry.Context.Abort();
                    }
                    closed.Add(entry.Name);
                }
                if (closed.Count > 0) Say("Closed connections that were still open: " + List(closed));

                var open = _open.Keys.Where(e => !e.Ended).Select(e => e.Name).ToList();
                if (!waitingSaid && clock.Elapsed > TimeSpan.FromSeconds(1))
                {
                    waitingSaid = true;
                    said = clock.Elapsed;
                    if (open.Count > 0) Say(ConsoleChannel.ShutdownWaits + List(open));
                }
                else if (clock.Elapsed - said > Repeat)
                {
                    said = clock.Elapsed;
                    Say(ConsoleChannel.ShutdownWaits + (open.Count > 0 ? List(open) : "the server, one of its mods or an unfinished connection (no request is open)"));
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or NullReferenceException or AggregateException)
            {
                // the request ended at this very moment
            }
            Thread.Sleep(200);
        }
    }

    private static string List(List<string> names)
    {
        var groups = names.GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key).ToList();
        return string.Join(", ", groups.Take(5)) + (groups.Count > 5 ? $" and {groups.Count - 5} more" : "");
    }

    private static void Say(string text) => ConsoleChannel.WriteLine(text);
}
