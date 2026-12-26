# SPT AUTH

Deutsche Fassung: [README.md](README.md)

Alternative launcher for Windows x64, Linux x86_64 and SPT 5.0 or SPT 4.1 (4.1.7 or later) with support for the server mod **Authenticator** (real password sign-in, game start with a session token instead of the profile ID).

![SPT AUTH Launcher](showcase/launcher-01-main.png)

## Origin (fork)

SPT AUTH is a fork of **SPT Echo** by ahav4ik. SPT Echo is based on the **SPT Live-style Launcher 1.5.1** by ZHSsh.

- [Original: SPT Echo (ahav4ik)](https://github.com/ahav4ik/spt-echo-launcher)
- [SPT Echo releases](https://github.com/ahav4ik/spt-echo-launcher/releases)
- [Based on: SPT Live-style Launcher (ZHSsh)](https://github.com/ZhsSHBear/spt-live-launcher.)

Please do not report SPT AUTH bugs to the original projects: the changes in this fork are not made by ahav4ik or ZHSsh.

The GitHub tile on the home page (settings → cards) leads to SPT AUTH itself: source code, releases, report a bug.

## What SPT AUTH changes compared to SPT Echo

- Port to SPT 5.0 (SPTushonka client, patching from `*.spt-bak` before the game starts).
- Sign-in to servers running the **Authenticator** mod: password dialog, setup code, change server password, sign out from the server. The game starts with a session token. Without Authenticator the launcher behaves like SPT Echo.
- **Remember password** (box in the sign-in window, off by default): the launcher signs in by itself on the next start. Windows encrypts the password for your user account, on Linux it is kept in the keyring. Unticking deletes it at once; after a new server certificate you have to enter it again.
- **Linux version** of the launcher: starts the game through `umu-run` (Proton) and takes prefix, Proton and launch options from the SPT launcher. Guide: [`README-release-linux.txt`](README-release-linux.txt), build: `build.ps1 -Linux`.
- Clean server shutdown through its own server mod `SptAuth.Server` (the 5.0 server ignores Ctrl+C).

## Requirements
- Windows x64.
- SPT 5.0 or SPT 4.1 (4.1.7 or later) with a prepared game client. The launcher detects the line from the client plugin (`SPTushonka.Core.dll` or `spt/spt-core.dll`).
- .NET 10 x64 runtime, 10.0.16 or later (the launcher is not self-contained).
- Servers with password sign-in must run the **Authenticator** mod; without it SPT AUTH signs in like the official launcher.
- The bundled server mod `SptAuth.Server` comes per line: `SPT.Auth.Launcher-<version>.zip` for server 5.0 (`~5.0.0-0`), `SPT.Auth.Launcher-<version>-SPT4.1.zip` for server 4.1 (`~4.1.7`). The exe is the same in both.
- To build: .NET SDK 10 (tested with 10.0.405) and an SPT installation of the target line.

## Installation

Requirements: SPT 5.0 or SPT 4.1 (4.1.7 or later) with a prepared game client and the .NET 10 x64 runtime. The ZIP must match the server line (`-SPT4.1` for 4.1).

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

### Joining with an invitation

If the server owner sent you an invitation (one line that starts with `SPTAUTH1:`), paste it at the top of "Add server". SPT AUTH shows the server name, address and expiry date and asks before it connects. Address, certificate and code are then filled in, you only choose a username and password.

- Accept an invitation only if it comes directly from the server owner. It works once and expires.
- If the server's certificate does not match the invitation, the launcher stops before it sends anything. Ask the owner for a new one.
- The code is not stored. If you close the launcher before creating the profile, paste the invitation again.
- If a server asks for an invitation and you have none, ask its owner. Needs a server with Authenticator 1.11.0 or later.

### Switching from SPT Echo

On the first start SPT AUTH takes over the data of SPT Echo:

- Settings: `SptLiveLauncher.Plus.json` is copied to `SptAuth.json` (the old file stays).
- Local profile lock: `SptLiveLauncher.Plus.access.json` is copied to `SptAuth.access.json`.
- Backups: `user\LivePlusBackups` is moved to `user\SptAuthBackups` the first time the launcher accesses them.

Afterwards `SPT.Echo.Launcher.exe` and the old server mod `user\mods\SptEcho.SaveConfirmation` can be deleted (stop the server first). The old mod has no function with SPT AUTH.

### Mod files (bundles)

Some server mods bring their own files for weapons, clothing or maps. If your PC does not have them, SPT AUTH shows list and size before the game starts and, after your click, downloads them from the server to `SPT_Runtime\user\cache\bundles`. Every file is checked. You do not need the official SPT launcher for this.

### Start the game right after opening

With settings → "Start the game right after opening the launcher" (off by default) you no longer have to press "Play": as soon as the server is ready, the big button counts down 5 seconds and the game starts with the profile shown. A click or any key cancels, a click on the button starts at once. This happens only once after opening, not after a game or a server change. If you are not signed in or the profile is locked, the launcher waits as usual; with "Remember password" it signs in by itself. Questions about mods and mod files still appear.

### Shut everything down after the game

With settings → "Close the launcher and its server after the game" (off by default) the launcher does not open again when the game ends: it lets the server save, stops it and exits completely, including the tray icon. If the server does not confirm the save, it keeps running and the launcher tells you. A server the launcher did not start (e.g. through SPT AUTH Host) keeps running. Leave the option off if others play on your server, they would be disconnected.

### BepInEx console

The BepInEx console window stays hidden while you play. Turn this off under settings → "Hide the BepInEx console while playing", then `BepInEx.cfg` decides again. The log `BepInEx\LogOutput.log` is written either way.

### Mod sync

If the server has `SptAuth.Server` 1.5.0 or later with mod sync on, SPT AUTH checks the client mods (`BepInEx\plugins`, `BepInEx\patchers`) before every game start. A window shows which files will be added or removed and how large they are, and while loading the file, total progress, speed and time left. Every file is checked by SHA-256 before it replaces the old one. Removed files are kept in `SptAuth-sync\backup` in the game folder (the last 5 syncs). "Play without sync" is only offered if the server does not require the sync. The server owner chooses what is handed out in SPT AUTH Host. Replaces NarcoNet.

**Important:** mods are programs. Files such as `.dll` run on your PC with your rights, and the server owner decides which ones you get. The checksum only shows that a file arrives as the server offers it, not that it is harmless. The window therefore lists program files first, marked ⚠. Only sync with servers whose owner you trust.

### Taking your profile along

The other server needs Authenticator 1.10.0 or later. If something is not possible right now, the launcher says why when you click.

**From your own PC, without switching servers:** with "Local" chosen at the bottom right, right-click your profile (or click your name at the top right):

- **"Send to server…"** sends the state on your PC to one of your saved servers.
- **"Fetch from server…"** brings your profile from there to your PC; an existing state is backed up first.
- You choose the server, sign in in the same window and see both states side by side before anything happens. Sending leaves your local server running if it is password protected. Otherwise, and always when fetching, it restarts briefly: the launcher does that itself, also when SPT AUTH Host started the server (both from the same version on). If somebody is in a raid there, nothing happens. Only a server in its own console window has to be closed by you; the launcher waits for it.
- Choose a new server once at the bottom right first and confirm its certificate.

**While connected to the other server** the entries are called "Download profile…" and "Upload profile…":

- **Download:** "Put into my SPT" places the profile directly in your local SPT; an existing state is backed up first. If your local server is still running, SPT AUTH stops it for this. It starts again when you choose "Local". Then play on at home with the same SPT version and the same server mods.
- **Upload:** the launcher finds your profile by itself and shows name, level and date. The server owner approves the upload (unless they switched the approval off), then it replaces the state on the server; nothing is merged.
- **Mods sent along:** with the upload the launcher (from 1.13.0) also sends names, identifiers and versions of your server mods and which items of your profile their files mention. This shows the server owner which mods are missing there. No files are transferred.
- **After the upload** the launcher shows at the bottom whether it still waits. Once it is in place, the new level appears by itself within seconds.
- This only works with the profile that came from this server. A profile created separately at home has another number, even with the same name.
- If the owner has switched the function off, both menu entries are missing.

### Updates

Settings, "Check now": SPT AUTH looks on GitHub for a new version for your SPT and shows version, size and changes.
It downloads only after "Update now". It looks by itself at startup, you can switch that off in the settings.

- Only files signed with the key of SPT AUTH are installed. Versions without a valid signature are only named as a
  warning. The game and SPT AUTH Host must be closed; SPT AUTH stops the server of the launcher by itself.
- An update replaces only files of SPT AUTH. Profiles, passwords, settings and other mods stay.
- Launcher and host are updated together when both are in the same SPT folder.
- The previous files are then in SptAuth-update/backup in the game folder (the last 3 states). Each state holds only
  the files the update replaced. To go back: close the programs and the server, then copy the contents of the
  subfolders over the game folder, one after the other from the newest to the wanted one.
- If an update is cut off, SPT AUTH restores the old version by itself, at the next start at the latest.

### Mod updates (Forge)

"Mods", "Check for updates" compares your installed mods with the Forge (sp-mod.com). SPT AUTH installs nothing, a click
on the status opens the page of the mod.

- From the first click on, SPT AUTH checks by itself when it opens and then once a day. If there are updates, their number
  is shown at the top next to "Mods". To switch it off, untick "Check once a day". Without that click it never asks.
- It checks by itself only with "Local". On the server of somebody else its owner decides about the versions, so the
  number is not shown there.
- Server part and plugin of a mod are compared one by one. If the author raised the number in one part only,
  the other one keeps showing "Update" although the mod is current.
- "Not checkable" and "Not on the Forge" do not mean that the mod is current.

### Network access

SPT AUTH collects no data and has no telemetry. It only connects to:

- The SPT server you choose: user name, profile requests and game start, with Authenticator also the
  password (over HTTPS). During mod sync the launcher downloads mods from it and reports the progress back.
  You see the files beforehand and can cancel.
- api.ipify.org: only after a click on "Get public IP" in the window for friends. The service sees your
  public IP address, nothing else is sent.
- GitHub (api.github.com, github.com and its download servers): the update check at startup (on by default, can be
  switched off in the settings) and after a click on "Check now". An update is downloaded only after "Update now".
  GitHub then sees your IP address and the name and version of the program.
- The Forge (sp-mod.com): mod updates, only after the first click on "Check for updates", from then on when SPT AUTH opens
  and once a day (can be switched off). The Forge then sees ids and versions of your mods, the SPT version, your IP address
  and the name and version of the program.

Links to The Forge, GitHub and the Fika wiki open your browser, only when you click them.

### Uninstall

1. Close the launcher, the game and the server.
2. In SPT_Runtime delete SPT.Auth.Launcher.exe, logo.png, the folder avatars and all files whose names start
   with "SptAuth." or "SptAuth-".
3. Delete the folder user/SptAuthChannel. user/SptAuthBackups holds your profile backups: delete it only if
   you no longer need them.
4. Delete the folder user/mods/SptAuth.Server, but not if you keep using SPT AUTH Host.
5. In the game folder delete, if present: SptAuth-sync, SptAuth-update, README.txt and the files `LICENSE-SPT-AUTH*.txt`.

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
