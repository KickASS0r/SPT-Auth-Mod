using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Hosting;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Dialogue;
using SPTarkov.Server.Core.Helpers.Dialogue.Commando;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Dialog;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;
using SptAuth.Shared;

namespace SptAuth.Server;

/// <summary>
/// Console commands for the SPT server. The server itself reads nothing from its console, so this mod reads standard input
/// (the console window, or the pipe of SPT AUTH Host) line by line and runs the commands below.
/// Replies are written to standard output with the prefix "[Console]" so a host can tell them apart from server output.
/// Whoever can write to the server's standard input already controls the process, so the commands need no extra login.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ConsoleCommands(
    SaveServer saves,
    ProfileActivityService activity,
    MailSendService mail,
    SptCommandoCommands commando,
    CommandoDialogChatBot commandoBot,
    IHostApplicationLifetime lifetime,
    IServiceProvider services) : IOnLoad
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _started;
    private List<Provider>? _providers;
    private Func<string, string?>? _stateCheck;

    /// <summary>Commands of another mod, found by convention (see <see cref="Providers"/>).</summary>
    private sealed record Provider(object Instance, MethodInfo Run, (string Name, string Args, string Help)[] Commands);

    /// <summary>Command name, arguments, description (shown by "help", same order as in SPT AUTH Host).</summary>
    public static readonly (string Name, string Args, string Help)[] Commands =
    [
        ("help", "", "List all commands"),
        ("status", "", "Server version, uptime and profile counts"),
        ("players", "[--json]", "List profiles with level, side and activity"),
        ("save", "", "Save all profiles now"),
        ("stop", "", "Save all profiles, then shut the server down"),
        ("msg", "<profile|all> <text>", "Send a system message to a player's mailbox"),
        ("spt", "<profile> <command>", "Run an SPT commando command for a player, e.g. spt Alice give <tpl> 10 (\"spt help\" lists them)"),
    ];

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return Task.CompletedTask;
        var reader = new Thread(ReadLoop) { IsBackground = true, Name = "SPT AUTH console" };
        reader.Start();
        return Task.CompletedTask;
    }

    private void ReadLoop()
    {
        TextReader input;
        try
        {
            // a pipe from SPT AUTH Host is UTF-8; a real console keeps its own code page
            input = Console.IsInputRedirected
                ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))
                : Console.In;
        }
        catch (Exception ex)
        {
            ConsoleChannel.WriteLine("Console commands unavailable: " + ex.Message);
            return;
        }

        while (true)
        {
            string? line;
            try { line = input.ReadLine(); }
            catch (Exception) { return; }
            if (line is null) return; // input closed: no host attached anymore
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 2000) { Reply("Command too long."); continue; }
            _ = RunAsync(line);
        }
    }

    private async Task RunAsync(string line)
    {
        await _gate.WaitAsync();
        try { await Execute(line); }
        catch (Exception ex) { Reply("Command failed: " + ex.Message); }
        finally { _gate.Release(); }
    }

    private static void Reply(string text)
    {
        // only the first line may be machine-readable ("@json", "@secret"): the others can contain names chosen by players
        bool first = true;
        foreach (var part in text.Split('\n'))
        {
            ConsoleChannel.WriteLine(!first && part.StartsWith('@') ? " " + part : part.TrimEnd('\r'));
            first = false;
        }
    }

    private async Task Execute(string line)
    {
        var (name, rest) = Split(line);
        switch (name.ToLowerInvariant())
        {
            case "help":
            case "?":
                var all = Commands.Concat(Providers().SelectMany(p => p.Commands)).ToList();
                var width = all.Max(c => (c.Name + " " + c.Args).Length);
                var help = new StringBuilder("Commands:");
                foreach (var c in all) help.Append('\n').Append("  " + (c.Name + " " + c.Args).PadRight(width) + "  " + c.Help);
                Reply(help.ToString());
                break;
            case "status":
                Status();
                break;
            case "players":
            case "profiles":
                if (rest.Equals("--json", StringComparison.OrdinalIgnoreCase)) PlayersJson();
                else Players();
                break;
            case "save":
                await saves.SaveAsync(CancellationToken.None);
                Reply("All profiles saved.");
                break;
            case "stop":
            case "exit":
            case "quit":
                try { await saves.SaveAsync(CancellationToken.None); }
                catch (Exception ex)
                {
                    // never stop without a save: a host can retry or stop the server another way
                    Reply("Save failed, the server keeps running: " + ex.Message);
                    return;
                }
                Reply("All profiles saved, server is shutting down.");
                lifetime.StopApplication();
                break;
            case "msg":
                Message(rest);
                break;
            case "spt":
                await Commando(rest);
                break;
            default:
                foreach (var provider in Providers())
                {
                    if (!provider.Commands.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                    if (provider.Run.Invoke(provider.Instance, [name, rest]) is Task<string?> task && await task is { } answer)
                    {
                        Reply(answer);
                        return;
                    }
                }
                Reply($"Unknown command \"{name}\". Type \"help\" for a list.");
                break;
        }
    }

    /// <summary>
    /// Console commands of other mods without a reference between them: every type whose name ends with
    /// "ConsoleCommandProvider", that the server's DI container resolves, and that has
    /// <c>string[] ConsoleCommandHelp()</c> ("name|arguments|help" per line) and
    /// <c>Task&lt;string?&gt; RunConsoleCommand(string name, string args)</c>. Used by the Authenticator (profile history).
    /// </summary>
    private List<Provider> Providers()
    {
        if (_providers is { } known) return known;
        var found = new List<Provider>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
            catch { continue; }
            foreach (var type in types)
            {
                if (!type.IsClass || type.IsAbstract || !type.Name.EndsWith("ConsoleCommandProvider", StringComparison.Ordinal)) continue;
                var help = type.GetMethod("ConsoleCommandHelp", Type.EmptyTypes);
                var run = type.GetMethod("RunConsoleCommand", [typeof(string), typeof(string)]);
                if (help?.ReturnType != typeof(string[]) || run?.ReturnType != typeof(Task<string?>)) continue;
                try
                {
                    if (services.GetService(type) is not { } instance) continue;
                    var commands = ((string[])help.Invoke(instance, null)!)
                        // name up to the first '|', help after the last one: the arguments may contain '|' themselves
                        .Where(line => line.IndexOf('|') is > 0 and var first && line.LastIndexOf('|') > first)
                        .Select(line => (line[..line.IndexOf('|')], line[(line.IndexOf('|') + 1)..line.LastIndexOf('|')], line[(line.LastIndexOf('|') + 1)..]))
                        .Where(c => !Commands.Any(own => own.Name == c.Item1))
                        .ToArray();
                    if (commands.Length > 0) found.Add(new Provider(instance, run, commands));
                }
                catch (Exception ex)
                {
                    ConsoleChannel.WriteLine($"Console commands of {type.FullName} unavailable: {ex.Message}");
                }
            }
        }
        return _providers = found;
    }

    private static (string Head, string Tail) Split(string text)
    {
        text = text.Trim();
        int space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }

    private void Status()
    {
        var profiles = saves.GetProfiles();
        var states = profiles.Keys.Select(State).ToList();
        var up = DateTime.Now - Process.GetCurrentProcess().StartTime;
        var text = new StringBuilder();
        text.Append("SPT ").Append(ProgramStatics.SPT_VERSION()).Append(", up ")
            .Append($"{(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}");
        text.Append($"\nProfiles: {profiles.Count}, online: {states.Count(s => s != "offline")}");
#if !SPT41
        text.Append($", in raid: {states.Count(s => s == "raid")}");
#endif
        Reply(text.ToString());
    }

    private void Players()
    {
        var profiles = saves.GetProfiles();
        if (profiles.Count == 0) { Reply("No profiles."); return; }
        var rows = new List<string[]> { new[] { "Nickname", "Account", "Level", "Side", "State", "Id" } };
        foreach (var (id, profile) in profiles.OrderBy(p => Nickname(p.Value), StringComparer.OrdinalIgnoreCase))
        {
            var info = profile.CharacterData?.PmcData?.Info;
            string state = State(id) switch { "raid" => "in raid", "online" => "online", _ => "-" };
            rows.Add([Nickname(profile), profile.ProfileInfo?.Username ?? "", info?.Level?.ToString() ?? "", info?.Side ?? "", state, id.ToString()]);
        }
        var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => r[i].Length)).ToArray();
        Reply(string.Join("\n", rows.Select(r => string.Join("  ", r.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd())));
    }

    /// <summary>One machine-readable line for SPT AUTH Host: "@json players [...]".</summary>
    private void PlayersJson()
    {
        var list = saves.GetProfiles().Select(p =>
        {
            var info = p.Value.CharacterData?.PmcData?.Info;
            return new
            {
                id = p.Key.ToString(),
                nickname = Nickname(p.Value),
                account = p.Value.ProfileInfo?.Username ?? "",
                level = info?.Level,
                side = info?.Side ?? "",
                state = State(p.Key),
            };
        }).OrderBy(p => p.nickname, StringComparer.OrdinalIgnoreCase);
        Reply("@json players " + System.Text.Json.JsonSerializer.Serialize(list));
    }

    /// <summary>
    /// "raid", "online" or "offline". The Authenticator decides when it is there (type named "PlayerStateProvider" with
    /// <c>string ResolvePlayerState(string profileId)</c>): it knows who is signed in. Otherwise the server's activity
    /// times count; its raid flag only together with them, because it stays set when a game ends during a raid.
    /// </summary>
    private string State(MongoId id)
    {
        _stateCheck ??= FindStateCheck() ?? (_ => null);
        if (_stateCheck(id.ToString()) is { } known) return known;
#if !SPT41
        if (activity.IsInRaid(id) && activity.ActiveWithinLastMinutes(id, 10)) return "raid";
#endif
        return activity.ActiveWithinLastMinutes(id, 5) ? "online" : "offline";
    }

    private Func<string, string?>? FindStateCheck()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
            catch { continue; }
            foreach (var type in types)
            {
                if (!type.IsClass || type.IsAbstract || !type.Name.EndsWith("PlayerStateProvider", StringComparison.Ordinal)) continue;
                var method = type.GetMethod("ResolvePlayerState", [typeof(string)]);
                if (method?.ReturnType == typeof(string) && services.GetService(type) is { } instance)
                    return id => (string?)method.Invoke(instance, [id]);
            }
        }
        return null;
    }

    private static string Nickname(SptProfile profile) =>
        profile.CharacterData?.PmcData?.Info?.Nickname is { Length: > 0 } nick ? nick : profile.ProfileInfo?.Username ?? "?";

    /// <summary>Finds a profile by id, PMC nickname or account name (case-insensitive). Writes the reason when none or several match.</summary>
    private MongoId? FindProfile(string key)
    {
        var profiles = saves.GetProfiles();
        foreach (var id in profiles.Keys)
            if (string.Equals(id.ToString(), key, StringComparison.OrdinalIgnoreCase)) return id;
        var matches = profiles.Where(p =>
                string.Equals(p.Value.CharacterData?.PmcData?.Info?.Nickname, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Value.ProfileInfo?.Username, key, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key).Distinct().ToList();
        if (matches.Count == 1) return matches[0];
        Reply(matches.Count == 0
            ? $"No profile \"{key}\". \"players\" lists them."
            : $"\"{key}\" matches {matches.Count} profiles, use the profile id.");
        return null;
    }

    private void Message(string args)
    {
        var (target, text) = Split(args);
        if (target.Length == 0 || text.Length == 0) { Reply("Usage: msg <profile|all> <text>"); return; }
        List<MongoId> ids;
        if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase)) ids = saves.GetProfiles().Keys.ToList();
        else if (FindProfile(target) is { } id) ids = [id];
        else return;
        foreach (var id in ids) mail.SendSystemMessageToPlayer(id, text, [], null, null);
        Reply($"Message sent to {ids.Count} profile(s).");
    }

    private async Task Commando(string args)
    {
        var (target, command) = Split(args);
        if (target.Length == 0 || string.Equals(target, "help", StringComparison.OrdinalIgnoreCase))
        {
            var names = commando.Commands;
            Reply("SPT commando commands (reply arrives in the player's chat with \"Commando\"):");
            foreach (var known in names) Reply("  " + known + ": " + (commando.GetCommandHelp(known) ?? "").Replace("\n", " "));
            Reply("Usage: spt <profile> <command> [arguments]");
            return;
        }
        if (command.Length == 0) { Reply("Usage: spt <profile> <command> [arguments]"); return; }
        if (FindProfile(target) is not { } id) return;
        var (name, _) = Split(command);
        if (!commando.Commands.Contains(name, StringComparer.Ordinal))
        {
            Reply($"Unknown SPT command \"{name}\". Known: {string.Join(", ", commando.Commands)}");
            return;
        }
        var request = new SendMessageRequest
        {
            DialogId = commandoBot.GetChatBot().Id.ToString(),
            Type = MessageType.UserMessage,
            Text = commando.CommandPrefix + " " + command,
            ReplyTo = "",
        };
        await commando.Handle(name, commandoBot.GetChatBot(), id, request);
        Reply($"\"{request.Text}\" run for profile {id}. The result is in that player's chat with \"Commando\".");
    }
}

/// <summary>Writes one line when the server is up, so SPT AUTH Host knows it may send commands.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class ConsoleReady : IOnUpdate
{
    private int _done;

    public Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _done, 1) == 0)
            ConsoleChannel.WriteLine("Server ready. Type \"help\" for console commands.");
        return Task.FromResult(false);
    }
}
