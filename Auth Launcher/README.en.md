# SPT AUTH

Deutsche Fassung: [README.md](README.md)

Alternative launcher for Windows x64 and SPT 5.0 or SPT 4.1 (4.1.6 or later) with support for the server mod **Authenticator** (real password sign-in, game start with a session token instead of the profile ID).

![SPT AUTH Launcher](showcase/launcher-01-main.png)

## Origin (fork)

SPT AUTH is a fork of **SPT Echo** by ahav4ik. SPT Echo is based on the **SPT Live-style Launcher 1.5.1** by ZHSsh.

- [Original: SPT Echo (ahav4ik)](https://github.com/ahav4ik/spt-echo-launcher)
- [SPT Echo releases](https://github.com/ahav4ik/spt-echo-launcher/releases)
- [Based on: SPT Live-style Launcher (ZHSsh)](https://github.com/ZhsSHBear/spt-live-launcher.)

Please do not report SPT AUTH bugs to the original projects: the changes in this fork are not made by ahav4ik or ZHSsh.

The launcher shows this note on its home page as well, in the GitHub tile ("fork of SPT Echo").

## What SPT AUTH changes compared to SPT Echo

- Port to SPT 5.0 (SPTushonka client, patching from `*.spt-bak` before the game starts).
- Sign-in to servers running the **Authenticator** mod: password dialog, setup code, change server password, sign out from the server. The game starts with a session token. Without Authenticator the launcher behaves like SPT Echo.
- Clean server shutdown through its own server mod `SptAuth.Server` (the 5.0 server ignores Ctrl+C).

## Requirements
- Windows x64.
- SPT 5.0 or SPT 4.1 (4.1.6 or later) with a prepared game client. The launcher detects the line from the client plugin (`SPTushonka.Core.dll` or `spt/spt-core.dll`).
- .NET 10 x64 runtime (the launcher is not self-contained).
- Servers with password sign-in must run the **Authenticator** mod; without it SPT AUTH signs in like the official launcher.
- The bundled server mod `SptAuth.Server` comes per line: `SPT.Auth.Launcher-<version>.zip` for server 5.0 (`~5.0.0-0`), `SPT.Auth.Launcher-<version>-SPT4.1.zip` for server 4.1 (`~4.1.6`). The exe is the same in both.
- To build: .NET SDK 10 (tested with 10.0.405) and an SPT installation of the target line.

## Installation

Requirements: SPT 5.0 or SPT 4.1 (4.1.6 or later) with a prepared game client and the .NET 10 x64 runtime. The ZIP must match the server line (`-SPT4.1` for 4.1).

1. Extract the `SPT_Runtime` folder from the ZIP into the SPT game folder and merge it with the existing `SPT_Runtime` (keep the folder structure including `user/mods`).
2. Start `SPT_Runtime\SPT.Auth.Launcher.exe`.

```text
SPT.Auth.Launcher-<version>.zip
├── README.txt
└── SPT_Runtime/
    ├── SPT.Auth.Launcher.exe
    ├── logo.png
    └── user/
        └── mods/
            └── SptAuth.Server/
                └── SptAuth.Server.dll
```

### Switching from SPT Echo

On the first start SPT AUTH takes over the data of SPT Echo:

- Settings: `SptLiveLauncher.Plus.json` is copied to `SptAuth.json` (the old file stays).
- Local profile lock: `SptLiveLauncher.Plus.access.json` is copied to `SptAuth.access.json`.
- Backups: `user\LivePlusBackups` is moved to `user\SptAuthBackups` the first time the launcher accesses them.

Afterwards `SPT.Echo.Launcher.exe` and the old server mod `user\mods\SptEcho.SaveConfirmation` can be deleted (stop the server first). The old mod has no function with SPT AUTH.

### Mod files (bundles)

Some server mods bring their own files for weapons, clothing or maps. If your PC does not have them, SPT AUTH shows list and size before the game starts and, after your click, downloads them from the server to `SPT_Runtime\user\cache\bundles`. Every file is checked. You do not need the official SPT launcher for this.

### BepInEx console

The BepInEx console window stays hidden while you play. Turn this off under settings → "Hide the BepInEx console while playing", then `BepInEx.cfg` decides again. The log `BepInEx\LogOutput.log` is written either way.

### Mod sync

If the server has `SptAuth.Server` 1.5.0 or later with mod sync on, SPT AUTH checks the client mods (`BepInEx\plugins`, `BepInEx\patchers`) before every game start. A window shows which files will be added or removed and how large they are, and while loading the file, total progress, speed and time left. Every file is checked by SHA-256 before it replaces the old one. Removed files are kept in `SptAuth-sync\backup` in the game folder (the last 5 syncs). "Play without sync" is only offered if the server does not require the sync. The server owner chooses what is handed out in SPT AUTH Host. Replaces NarcoNet.

### Network access

SPT AUTH collects no data and has no telemetry. It only connects to:

- The SPT server you choose: user name, profile requests and game start, with Authenticator also the
  password (over HTTPS). During mod sync the launcher downloads mods from it and reports the progress back.
  You see the files beforehand and can cancel.
- api.ipify.org: only after a click on "Get public IP" in the window for friends. The service sees your
  public IP address, nothing else is sent.

Links to The Forge, GitHub and the Fika wiki open your browser, only when you click them.

### Uninstall

1. Close the launcher, the game and the server.
2. In SPT_Runtime delete SPT.Auth.Launcher.exe, logo.png, the folder avatars and all files whose names start
   with "SptAuth." or "SptAuth-".
3. Delete the folder user/SptAuthChannel. user/SptAuthBackups holds your profile backups: delete it only if
   you no longer need them.
4. Delete the folder user/mods/SptAuth.Server, but not if you keep using SPT AUTH Host.
5. In the game folder delete, if present: SptAuth-sync, README.txt and the files `LICENSE-SPT-AUTH*.txt`.

Profiles are kept. Mods that came with mod sync stay in BepInEx.

### Server on another machine

SPT AUTH can connect to a server running on another machine (server list in the launcher). It talks to that server over HTTPS only: sign-in, profiles, starting the game. Save confirmation and clean shutdown use a file in the server folder, so they only work when the launcher started the server itself on the same machine. SPT AUTH never stops a server it did not start.

| Machine | What belongs there |
|---|---|
| Player PC | This ZIP and the prepared game. `user/mods/SptAuth.Server` stays idle there as long as no server runs on that PC. |
| Host | SPT server with the **SPT AUTH Host** package (includes the **Authenticator** mod for password sign-in), optionally **Gift Code Lock**. |
| Host, server started through SPT AUTH | This ZIP as well. Only then does the launcher confirm saves and stop the server cleanly. |
| Host, server started directly or as a service | `SptAuth.Server` is not needed; without a start through the launcher it does nothing. |

Reaching it from outside: passwords then travel over the network and the server's certificate is self-signed. Make the server reachable only through a VPN (e.g. WireGuard), never directly on the internet. Before that, change the default admin `webAuthenticationConfig.defaultUser` (`spt`/`spt`, allowed from any IP) in `SPT_Data/configs/http.json`.

So far only running everything on one machine has been tested.

## Building

You need the .NET SDK 10 x64 and an SPT installation of the target line (for the server libraries of the mod).

```powershell
.\build.ps1 -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
.\build.ps1 -Spt 4.1 -SptRuntime 'D:\Games\SPT-4.1\SPT_Runtime'   # package for SPT 4.1
```

Output in `dist`: `SPT_Runtime\SPT.Auth.Launcher.exe`, `logo.png`, the server mod in `user\mods\SptAuth.Server` and the ZIP `SPT.Auth.Launcher-<version>.zip`. With `-Spt 4.1` the folder is `dist\SPT4.1` and the ZIP is `SPT.Auth.Launcher-<version>-SPT4.1.zip`.

## Layout

- `SptAuthLauncher.csproj` with the C# and AXAML files (namespace `SptAuth`, assembly `SPT.Auth.Launcher`).
- `assets` holds the icon, the built-in logo and the play button image.
- The server mod lives in the neighbouring folder `../Auth Server` (`AuthServer.csproj`, assembly `SptAuth.Server`); `build.ps1` builds it as well.

## Files next to the exe

| File/folder | Content |
|---|---|
| `SptAuth.json` | Settings |
| `SptAuth.access.json` | Local profile lock |
| `SptAuth-server.log`, `SptAuth-error.log` | Server output and launcher errors |
| `avatars` | Custom profile pictures |
| `user\SptAuthBackups` | Profile backups |
| `user\SptAuthChannel` | Channel to the server mod (confirm saving, stop the server) |

## Languages

The interface is available in English, German, Russian and Simplified Chinese.

## License

MIT, the copyright notice of ZHSsh in `LICENSE` is preserved. The "Escape From Tushonka" logo and Battlestate Games trademarks are not covered by the MIT license (see `LICENSE`).

SPT AUTH is an independent fan project and is not affiliated with the SPT team or Battlestate Games.
