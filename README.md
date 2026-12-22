# SPT AUTH

Deutsche Fassung: [README.de.md](README.de.md)

Password sign-in, server host and launcher for SPT 5.0 (Bleeding Edge) and SPT 4.1 (4.1.6 or later) on Windows x64.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

| Folder | Content | Shipped in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.en.md) | **SPT AUTH Host**: runs the SPT server with a live console, players view, mod sync, backups, mod diagnosis and Fika headless clients | `SPT.Auth.Host-<version>.zip` |
| [`Authenticator`](Authenticator/README.en.md) | Server mod: password sign-in with session tokens, profile history with rollback, admin page in the server's web console | `SPT.Auth.Host-<version>.zip` |
| [`Auth Launcher`](Auth%20Launcher/README.en.md) | **SPT AUTH** launcher for the players: sign-in, mod sync, profile backups | `SPT.Auth.Launcher-<version>.zip` |
| `Auth Server` | Server mod `SptAuth.Server`: console commands, clean stop, mod sync | both packages |

The host package goes to the PC with the SPT server, the launcher package to every player. Packages for SPT 4.1 end in `-SPT4.1.zip`. All parts share one version.

## Screenshots

<details>
<summary><b>SPT AUTH Host</b> (13)</summary>

| | |
|---|---|
| Live console with commands<br>![Live console with commands](Auth%20Host/showcase/host-01-console.png) | Players: message, account, profile history<br>![Players: message, account, profile history](Auth%20Host/showcase/host-02-players.png) |
| Fika headless clients<br>![Fika headless clients](Auth%20Host/showcase/host-03-headless.png) | Client mods<br>![Client mods](Auth%20Host/showcase/host-04-mods-client.png) |
| Server mods<br>![Server mods](Auth%20Host/showcase/host-05-mods-server.png) | Mod diagnosis<br>![Mod diagnosis](Auth%20Host/showcase/host-06-diagnosis.png) |
| Mod sync: what clients get<br>![Mod sync: what clients get](Auth%20Host/showcase/host-07-modsync.png) | Full backups<br>![Full backups](Auth%20Host/showcase/host-08-backups.png) |
| Restore a backup<br>![Restore a backup](Auth%20Host/showcase/host-09-restore.png) | Settings<br>![Settings](Auth%20Host/showcase/host-10-settings.png) |
| Settings: protection, certificate, updates<br>![Settings: protection, certificate, updates](Auth%20Host/showcase/host-11-settings-more.png) | First start: password protection<br>![First start: password protection](Auth%20Host/showcase/host-12-password-protection.png) |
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
- SPT 5.0 or SPT 4.1 from 4.1.6, the game prepared once with the official SPT launcher.

Installation, settings, network access and uninstall are described in the read-me of each folder.

## Building

You need the .NET SDK 10 x64 and an SPT installation of the target line. The build only reads the server DLLs there.

```powershell
& '.\Auth Host\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Launcher\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
```

For SPT 4.1 add `-Spt 4.1` and point `-SptRuntime` to a 4.1 installation. The ZIP files are written to `Auth Host\dist` and `Auth Launcher\dist`. Run the builds one after the other, they share build folders.

## Origin and license

The launcher is a fork of [SPT Echo](https://github.com/ahav4ik/spt-echo-launcher) by ahav4ik, which is based on the [SPT Live-style Launcher](https://github.com/ZhsSHBear/spt-live-launcher.) by ZHSsh. Please do not report SPT AUTH bugs to the original projects.

MIT, see [LICENSE](LICENSE). Libraries: [THIRD-PARTY-NOTICES.txt](Auth%20Launcher/THIRD-PARTY-NOTICES.txt).

SPT AUTH is an independent fan project and is not affiliated with the SPT team or Battlestate Games.

This repository receives one commit per release. Please report bugs and ideas as issues.
