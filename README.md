# SPT AUTH

Deutsche Fassung: [README.de.md](README.de.md)

Password sign-in, server host and launcher for SPT 5.0 (Bleeding Edge) and SPT 4.1 (4.1.6 or later) on Windows x64.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

| Folder | Content | Shipped in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.en.md) | **SPT AUTH Host**: runs the SPT server with a live console, players view, mod sync, backups, mod diagnosis and Fika headless clients (SPT 4.1) | `SPT.Auth.Host-<version>.zip` |
| [`Authenticator`](Authenticator/README.en.md) | Server mod: password sign-in with session tokens, profile history with rollback, admin page in the server's web console | `SPT.Auth.Host-<version>.zip` |
| [`Auth Launcher`](Auth%20Launcher/README.en.md) | **SPT AUTH** launcher for the players: sign-in, mod sync, profile backups | `SPT.Auth.Launcher-<version>.zip` |
| `Auth Server` | Server mod `SptAuth.Server`: console commands, clean stop, mod sync | both packages |

The host package goes to the PC with the SPT server, the launcher package to every player. Packages for SPT 4.1 end in `-SPT4.1.zip`. All parts share one version.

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
