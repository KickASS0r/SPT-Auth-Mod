# SPT AUTH

English version: [README.md](README.md)

Passwort-Anmeldung, Server-Host und Launcher für SPT 5.0 (Bleeding Edge) und SPT 4.1 (ab 4.1.6) unter Windows x64.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

| Ordner | Inhalt | Enthalten in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.md) | **SPT AUTH Host**: startet den SPT-Server mit Live-Konsole, Spieler-Ansicht, Mod-Abgleich, Sicherungen, Mod-Diagnose und Fika-Headless-Clients | `SPT.Auth.Host-<Version>.zip` |
| [`Authenticator`](Authenticator/README.md) | Server-Mod: Passwort-Anmeldung mit Sitzungstoken, Profilverlauf mit Zurücksetzen, Admin-Seite in der Webkonsole des Servers | `SPT.Auth.Host-<Version>.zip` |
| [`Auth Launcher`](Auth%20Launcher/README.md) | Launcher **SPT AUTH** für die Spieler: Anmeldung, Mod-Abgleich, Profilsicherungen | `SPT.Auth.Launcher-<Version>.zip` |
| `Auth Server` | Server-Mod `SptAuth.Server`: Konsolenbefehle, sauberes Beenden, Mod-Abgleich | beide Pakete |

Das Host-Paket gehört auf den PC mit dem SPT-Server, das Launcher-Paket zu jedem Spieler. Pakete für SPT 4.1 enden auf `-SPT4.1.zip`. Alle Teile haben dieselbe Version.

## Bilder

<details>
<summary><b>SPT AUTH Host</b> (13)</summary>

| | |
|---|---|
| Live-Konsole mit Befehlen<br>![Live-Konsole mit Befehlen](Auth%20Host/showcase/host-01-console.png) | Spieler: Nachricht, Konto, Profilverlauf<br>![Spieler: Nachricht, Konto, Profilverlauf](Auth%20Host/showcase/host-02-players.png) |
| Fika-Headless-Clients<br>![Fika-Headless-Clients](Auth%20Host/showcase/host-03-headless.png) | Client-Mods<br>![Client-Mods](Auth%20Host/showcase/host-04-mods-client.png) |
| Server-Mods<br>![Server-Mods](Auth%20Host/showcase/host-05-mods-server.png) | Mod-Diagnose<br>![Mod-Diagnose](Auth%20Host/showcase/host-06-diagnosis.png) |
| Mod-Abgleich: was Clients bekommen<br>![Mod-Abgleich: was Clients bekommen](Auth%20Host/showcase/host-07-modsync.png) | Komplettsicherungen<br>![Komplettsicherungen](Auth%20Host/showcase/host-08-backups.png) |
| Sicherung wiederherstellen<br>![Sicherung wiederherstellen](Auth%20Host/showcase/host-09-restore.png) | Einstellungen<br>![Einstellungen](Auth%20Host/showcase/host-10-settings.png) |
| Einstellungen: Schutz, Zertifikat, Updates<br>![Einstellungen: Schutz, Zertifikat, Updates](Auth%20Host/showcase/host-11-settings-more.png) | Erster Start: Passwortschutz<br>![Erster Start: Passwortschutz](Auth%20Host/showcase/host-12-password-protection.png) |
| Leistungsmonitor<br>![Leistungsmonitor](Auth%20Host/showcase/host-13-monitor.png) |  |

</details>

<details>
<summary><b>Launcher</b> (15)</summary>

| | |
|---|---|
| Hauptfenster<br>![Hauptfenster](Auth%20Launcher/showcase/launcher-01-main.png) | Anmeldung<br>![Anmeldung](Auth%20Launcher/showcase/launcher-02-signin.png) |
| Neues Profil<br>![Neues Profil](Auth%20Launcher/showcase/launcher-03-create-profile.png) | Kontomenü<br>![Kontomenü](Auth%20Launcher/showcase/launcher-04-account.png) |
| Mod-Abgleich vor dem Spielstart<br>![Mod-Abgleich vor dem Spielstart](Auth%20Launcher/showcase/launcher-05-modsync.png) | Fortschritt des Mod-Abgleichs<br>![Fortschritt des Mod-Abgleichs](Auth%20Launcher/showcase/launcher-06-modsync-progress.png) |
| Client-Mods<br>![Client-Mods](Auth%20Launcher/showcase/launcher-07-mods-client.png) | Server-Mods<br>![Server-Mods](Auth%20Launcher/showcase/launcher-08-mods-server.png) |
| Profilsicherungen<br>![Profilsicherungen](Auth%20Launcher/showcase/launcher-09-backups.png) | Server hinzufügen<br>![Server hinzufügen](Auth%20Launcher/showcase/launcher-10-add-server.png) |
| Für Freunde hosten<br>![Für Freunde hosten](Auth%20Launcher/showcase/launcher-11-host-for-friends.png) | Serverprotokoll<br>![Serverprotokoll](Auth%20Launcher/showcase/launcher-12-server-log.png) |
| Einstellungen<br>![Einstellungen](Auth%20Launcher/showcase/launcher-13-settings.png) | Einstellungen: Aussehen<br>![Einstellungen: Aussehen](Auth%20Launcher/showcase/launcher-14-settings-appearance.png) |
| Einstellungen: Animationen<br>![Einstellungen: Animationen](Auth%20Launcher/showcase/launcher-15-settings-animations.png) |  |

</details>

<details>
<summary><b>Admin-Seite in der Web-Konsole</b> (5)</summary>

| | |
|---|---|
| Konten<br>![Konten](Authenticator/showcase/authenticator-01-accounts.jpg) | Profilverlauf mit Zurücksetzen<br>![Profilverlauf mit Zurücksetzen](Authenticator/showcase/authenticator-02-profile-history.jpg) |
| Protokoll<br>![Protokoll](Authenticator/showcase/authenticator-03-audit-log.jpg) | Dienst-Tokens für Headless-Clients<br>![Dienst-Tokens für Headless-Clients](Authenticator/showcase/authenticator-04-service-tokens.jpg) |
| Aktive Sitzungen<br>![Aktive Sitzungen](Authenticator/showcase/authenticator-05-sessions.jpg) |  |

</details>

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
