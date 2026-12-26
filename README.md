# SPT AUTH

Deutsche Fassung: [README.de.md](README.de.md)

**Password sign-in for your SPT server, a control panel for the person who runs it and a launcher for everyone who plays on it.** For SPT 5.0 and SPT 4.1 (4.1.7 or later) on Windows x64, works with Fika. Server and launcher are also available for Linux.

Out of the box SPT has no passwords: anyone who can reach your server can open any profile. SPT AUTH closes that gap and takes care of the daily work around a shared server.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

## Download

| You are... | Package | The Forge | Download |
|---|---|---|---|
| running the server | **SPT AUTH Host** | [Mod page](https://sp-mod.com/mod/3659/spt-auth) | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-host-v1.13.0/SPT.Auth.Host-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-host-v1.13.0/SPT.Auth.Host-1.13.0-SPT4.1.zip) |
| running it on Linux | **SPT AUTH for Linux** | - | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-linux-v1.13.0/SPT.Auth.Linux-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-linux-v1.13.0/SPT.Auth.Linux-1.13.0-SPT4.1.zip) |
| playing on it | **SPT AUTH Launcher** | [Mod page](https://sp-mod.com/mod/3661/spt-auth-launcher) | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-1.13.0-SPT4.1.zip) |
| playing on it on Linux | **SPT AUTH Launcher for Linux** (experimental) | - | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-Linux-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-Linux-1.13.0-SPT4.1.zip) |

Doing both on one PC? Take both. Pick the package for your SPT version: a server mod for the wrong version makes SPT switch off all server mods. Keep host and launcher on the same version. Older and newer versions: [Releases](https://github.com/KickASS0r/SPT-Auth-Mod/releases).

## Features

- **Password protection:** accounts with hashed passwords, one-time setup codes, session tokens instead of the profile ID, lockout after failed attempts. Optional, the host asks on first start.
- **Invitations:** one line of text brings a new player to your server, with address, certificate and one-time code. On new installations nobody can create a profile without one.
- **Security notices:** the host reports lockouts, new accounts, reset passwords and sign-ins from new addresses. The starting password of the web console works on the server PC only.
- **Server control:** live console with commands, start, stop and restart with save, players view, daily restart, performance monitor.
- **Mod sync:** players get the server's client mods before the game starts, with file list, progress and SHA-256 check.
- **Take your profile along:** players download their profile, play on their own server and upload it again. The server owner approves uploads and can switch the function off. If the server lacks mods of the player, the web console lists them and can install them from the Forge.
- **Launcher comfort:** remembers your password on request, can start the game right after opening, and can save, stop its own server and exit completely after the game. All of this is off by default.
- **Safety net:** profile history with rollback, full backups with restore, mod diagnosis.
- **Fika headless clients:** create, set up, start and monitor them.
- **Status tools:** tools such as Fika Hub may read players, raids and the Fika version on the server PC without signing in, nothing else.
- **Updates:** host, launcher (Windows and Linux) and the Linux server (`sudo sptauth update`) install new versions on request. Nothing is downloaded before you confirm, only packages signed with the SPT AUTH key are accepted, and the previous files are kept.
- **Mod updates:** host and launcher compare your mods with the Forge on request and show which ones have a newer version. Nothing is installed that way.
- **Linux server:** runs as a system service without a screen, with the command `sptauth` for console, backups, daily restart and moving over from Windows.
- **Linux launcher (experimental):** starts the game through `umu-run` (Proton) and takes prefix, Proton and launch options from the SPT launcher. Please report problems as issues.
- **Languages:** English, German, Russian and Chinese.

## Quick start

1. **Server owner:** stop the server, extract the host ZIP into the SPT folder (the one that contains `SPT_Runtime`) and run `SPT_Runtime\SPT.Auth.Host.exe`.
   On Linux take the Linux package instead and follow its [read-me](Auth%20Linux/README.en.md).
2. **Players:** extract the launcher ZIP into the SPT folder, run `SPT_Runtime\SPT.Auth.Launcher.exe` and paste the owner's invitation into "Add server" (or enter the server address).
   On Linux take the Linux launcher, run `SPT_Runtime/SPT.Auth.Launcher.Linux` and follow its [read-me](Auth%20Launcher/README-release-linux.txt).
3. With password protection on, invite new players in the host under "Players". Owners of existing profiles sign in the first time with a setup code. The official SPT launcher cannot sign in to such a server.

Settings, network access and uninstall are described in the read-me of each part:

| Folder | Content | Shipped in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.en.md) | Program for the server owner | Host |
| [`Authenticator`](Authenticator/README.en.md) | Server mod for sign-in, profile history and the admin page | Host, Linux |
| [`Auth Linux`](Auth%20Linux/README.en.md) | Service and command `sptauth` for a Linux server | Linux |
| [`Auth Launcher`](Auth%20Launcher/README.en.md) | Launcher for the players | Launcher |
| `Auth Server` | Server mod `SptAuth.Server`: console commands, clean stop, mod sync | all |

## Screenshots

| | |
|---|---|
| Main window<br>![Main window](Auth%20Launcher/showcase/launcher-01-main.png) | Sign-in<br>![Sign-in](Auth%20Launcher/showcase/launcher-02-signin.png) |
| Players: message, account, profile history<br>![Players: message, account, profile history](Auth%20Host/showcase/host-02-players.png) | Mod sync progress<br>![Mod sync progress](Auth%20Launcher/showcase/launcher-06-modsync-progress.png) |
| Performance monitor<br>![Performance monitor](Auth%20Host/showcase/host-13-monitor.png) | Full backups<br>![Full backups](Auth%20Host/showcase/host-08-backups.png) |

All views:

<details>
<summary><b>SPT AUTH Host</b> (13)</summary>

| | |
|---|---|
| Live console with commands<br>![Live console with commands](Auth%20Host/showcase/host-01-console.png) | Players: message, account, profile history<br>![Players: message, account, profile history](Auth%20Host/showcase/host-02-players.png) |
| Fika headless clients<br>![Fika headless clients](Auth%20Host/showcase/host-03-headless.png) | Client mods<br>![Client mods](Auth%20Host/showcase/host-04-mods-client.png) |
| Server mods<br>![Server mods](Auth%20Host/showcase/host-05-mods-server.png) | Mod diagnosis<br>![Mod diagnosis](Auth%20Host/showcase/host-06-diagnosis.png) |
| Mod sync: what clients get<br>![Mod sync: what clients get](Auth%20Host/showcase/host-07-modsync.png) | Full backups<br>![Full backups](Auth%20Host/showcase/host-08-backups.png) |
| Restore a backup<br>![Restore a backup](Auth%20Host/showcase/host-09-restore.png) | Settings<br>![Settings](Auth%20Host/showcase/host-10-settings.png) |
| Settings: security<br>![Settings: security](Auth%20Host/showcase/host-11-settings-more.png) | First start: password protection<br>![First start: password protection](Auth%20Host/showcase/host-12-password-protection.png) |
| Performance monitor<br>![Performance monitor](Auth%20Host/showcase/host-13-monitor.png) |  |

</details>

<details>
<summary><b>Launcher</b> (15)</summary>

| | |
|---|---|
| Main window<br>![Main window](Auth%20Launcher/showcase/launcher-01-main.png) | Sign-in<br>![Sign-in](Auth%20Launcher/showcase/launcher-02-signin.png) |
| New profile<br>![New profile](Auth%20Launcher/showcase/launcher-03-create-profile.png) | Account menu<br>![Account menu](Auth%20Launcher/showcase/launcher-04-account.png) |
| Mod sync before the game starts<br>![Mod sync before the game starts](Auth%20Launcher/showcase/launcher-05-modsync.png) | Mod sync progress<br>![Mod sync progress](Auth%20Launcher/showcase/launcher-06-modsync-progress.png) |
| Client mods<br>![Client mods](Auth%20Launcher/showcase/launcher-07-mods-client.png) | Server mods<br>![Server mods](Auth%20Launcher/showcase/launcher-08-mods-server.png) |
| Profile backups<br>![Profile backups](Auth%20Launcher/showcase/launcher-09-backups.png) | Add a server<br>![Add a server](Auth%20Launcher/showcase/launcher-10-add-server.png) |
| Host for friends<br>![Host for friends](Auth%20Launcher/showcase/launcher-11-host-for-friends.png) | Server log<br>![Server log](Auth%20Launcher/showcase/launcher-12-server-log.png) |
| Settings<br>![Settings](Auth%20Launcher/showcase/launcher-13-settings.png) | Settings: appearance<br>![Settings: appearance](Auth%20Launcher/showcase/launcher-14-settings-appearance.png) |
| Settings: animations<br>![Settings: animations](Auth%20Launcher/showcase/launcher-15-settings-animations.png) |  |

</details>

<details>
<summary><b>Admin page in the web console</b> (5)</summary>

| | |
|---|---|
| Accounts<br>![Accounts](Authenticator/showcase/authenticator-01-accounts.jpg) | Profile history with rollback<br>![Profile history with rollback](Authenticator/showcase/authenticator-02-profile-history.jpg) |
| Audit log<br>![Audit log](Authenticator/showcase/authenticator-03-audit-log.jpg) | Service tokens for headless clients<br>![Service tokens for headless clients](Authenticator/showcase/authenticator-04-service-tokens.jpg) |
| Active sessions<br>![Active sessions](Authenticator/showcase/authenticator-05-sessions.jpg) |  |

</details>

## Requirements

- Windows x64 and the .NET 10 x64 runtime.
- For the Linux server package: Linux x86_64 with systemd. Headless clients still need Windows.
- For the Linux launcher: Linux x86_64 with a desktop and umu-launcher. .NET is included.
- SPT 5.0 or SPT 4.1 from 4.1.7, the game prepared once with the official SPT launcher.

## Building

You need the .NET SDK 10 x64 and an SPT installation of the target line. The build only reads the server DLLs there.

```powershell
& '.\Auth Host\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Launcher\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Linux\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
```

For the Linux launcher add `-Linux` to the launcher build. For SPT 4.1 add `-Spt 4.1` and point `-SptRuntime` to a 4.1 installation. The ZIP files are written to the `dist` folder of each part. Run the builds one after the other, they share build folders.

## Origin and license

The launcher is a fork of [SPT Echo](https://github.com/ahav4ik/spt-echo-launcher) by ahav4ik, which is based on the [SPT Live-style Launcher](https://github.com/ZhsSHBear/spt-live-launcher.) by ZHSsh. Please do not report SPT AUTH bugs to the original projects.

MIT, see [LICENSE](LICENSE). Libraries: [THIRD-PARTY-NOTICES.txt](Auth%20Launcher/THIRD-PARTY-NOTICES.txt).

SPT AUTH is an independent fan project and is not affiliated with the SPT team or Battlestate Games.

This repository receives one commit per release. Please report bugs and ideas as issues.
