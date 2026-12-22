# SPT AUTH

English version: [README.md](README.md)

Passwort-Anmeldung, Server-Host und Launcher für SPT 5.0 (Bleeding Edge) und SPT 4.1 (ab 4.1.6) unter Windows x64.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

| Ordner | Inhalt | Enthalten in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.md) | **SPT AUTH Host**: startet den SPT-Server mit Live-Konsole, Spieler-Ansicht, Mod-Abgleich, Sicherungen, Mod-Diagnose und Fika-Headless-Clients (SPT 4.1) | `SPT.Auth.Host-<Version>.zip` |
| [`Authenticator`](Authenticator/README.md) | Server-Mod: Passwort-Anmeldung mit Sitzungstoken, Profilverlauf mit Zurücksetzen, Admin-Seite in der Webkonsole des Servers | `SPT.Auth.Host-<Version>.zip` |
| [`Auth Launcher`](Auth%20Launcher/README.md) | Launcher **SPT AUTH** für die Spieler: Anmeldung, Mod-Abgleich, Profilsicherungen | `SPT.Auth.Launcher-<Version>.zip` |
| `Auth Server` | Server-Mod `SptAuth.Server`: Konsolenbefehle, sauberes Beenden, Mod-Abgleich | beide Pakete |

Das Host-Paket gehört auf den PC mit dem SPT-Server, das Launcher-Paket zu jedem Spieler. Pakete für SPT 4.1 enden auf `-SPT4.1.zip`. Alle Teile haben dieselbe Version.

## Voraussetzungen

- Windows x64 und die .NET 10 x64 Runtime.
- SPT 5.0 oder SPT 4.1 ab 4.1.6, das Spiel einmal mit dem offiziellen SPT-Launcher vorbereitet.

Installation, Einstellungen, Netzwerkzugriffe und Deinstallation stehen in der Anleitung des jeweiligen Ordners.

## Bauen

Nötig sind das .NET SDK 10 x64 und eine SPT-Installation der Zielversion. Der Build liest dort nur die Server-DLLs.

```powershell
& '.\Auth Host\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Launcher\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
```

Für SPT 4.1 kommt `-Spt 4.1` dazu, und `-SptRuntime` zeigt auf eine 4.1-Installation. Die ZIP-Dateien landen in `Auth Host\dist` und `Auth Launcher\dist`. Die Builds nacheinander ausführen, sie teilen sich Build-Ordner.

## Herkunft und Lizenz

Der Launcher ist ein Fork von [SPT Echo](https://github.com/ahav4ik/spt-echo-launcher) von ahav4ik, das auf dem [SPT Live-style Launcher](https://github.com/ZhsSHBear/spt-live-launcher.) von ZHSsh beruht. Fehler von SPT AUTH bitte nicht bei den Originalprojekten melden.

MIT, siehe [LICENSE](LICENSE). Bibliotheken: [THIRD-PARTY-NOTICES.txt](Auth%20Launcher/THIRD-PARTY-NOTICES.txt).

SPT AUTH ist ein unabhängiges Fanprojekt und steht in keiner Verbindung zum SPT-Team oder zu Battlestate Games.

Dieses Repository bekommt einen Commit je Version. Fehler und Ideen bitte als Issue melden.
