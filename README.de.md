# SPT AUTH

English version: [README.md](README.md)

**Passwort-Anmeldung für deinen SPT-Server, eine Steuerzentrale für den Betreiber und ein Launcher für alle Mitspieler.** Für SPT 5.0 und SPT 4.1 (ab 4.1.7) unter Windows x64, läuft mit Fika. Server und Launcher gibt es auch für Linux.

SPT kennt von Haus aus keine Passwörter: Wer deinen Server erreicht, kann jedes Profil öffnen. SPT AUTH schließt diese Lücke und nimmt dir die tägliche Arbeit rund um einen gemeinsamen Server ab.

![SPT AUTH Host](Auth%20Host/showcase/host-01-console.png)

## Download

| Du ... | Paket | The Forge | Download |
|---|---|---|---|
| betreibst den Server | **SPT AUTH Host** | [Mod-Seite](https://sp-mod.com/mod/3659/spt-auth) | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-host-v1.13.0/SPT.Auth.Host-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-host-v1.13.0/SPT.Auth.Host-1.13.0-SPT4.1.zip) |
| betreibst ihn unter Linux | **SPT AUTH für Linux** | - | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-linux-v1.13.0/SPT.Auth.Linux-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/auth-linux-v1.13.0/SPT.Auth.Linux-1.13.0-SPT4.1.zip) |
| spielst darauf | **SPT AUTH Launcher** | [Mod-Seite](https://sp-mod.com/mod/3661/spt-auth-launcher) | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-1.13.0-SPT4.1.zip) |
| spielst darauf unter Linux | **SPT AUTH Launcher für Linux** (experimentell) | - | [SPT 5.0](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-Linux-1.13.0.zip) · [SPT 4.1](https://github.com/KickASS0r/SPT-Auth-Mod/releases/download/spt-auth-launcher-v1.13.0/SPT.Auth.Launcher-Linux-1.13.0-SPT4.1.zip) |

Beides auf einem PC? Dann nimm beide Pakete. Achte auf deine SPT-Version: Ein Server-Mod für die falsche Version führt dazu, dass SPT alle Server-Mods abschaltet. Host und Launcher sollten dieselbe Version haben. Weitere Versionen: [Releases](https://github.com/KickASS0r/SPT-Auth-Mod/releases).

## Funktionen

- **Passwortschutz:** Konten mit gehashten Passwörtern, einmalige Einrichtungscodes, Sitzungstoken statt Profil-ID, Sperre nach Fehlversuchen. Freiwillig, der Host fragt beim ersten Start.
- **Einladungen:** Eine Zeile Text bringt einen neuen Spieler auf deinen Server, mit Adresse, Zertifikat und einmaligem Code. Ohne Einladung kann bei neuen Installationen niemand ein Profil anlegen.
- **Sicherheitsmeldungen:** Der Host meldet Sperren, neue Konten, zurückgesetzte Passwörter und Anmeldungen von neuen Adressen. Das Startpasswort der Web-Konsole gilt nur auf dem Server-PC.
- **Server steuern:** Live-Konsole mit Befehlen, Start, Beenden und Neustart mit Speichern, Spieler-Ansicht, täglicher Neustart, Leistungsmonitor.
- **Mod-Abgleich:** Mitspieler bekommen die Client-Mods des Servers vor dem Spielstart, mit Dateiliste, Fortschritt und SHA-256-Prüfung.
- **Profil mitnehmen:** Spieler laden ihr Profil herunter, spielen auf dem eigenen Server weiter und laden es wieder hoch. Der Serverbesitzer gibt Uploads frei und kann die Funktion ausschalten. Fehlen dem Server Mods des Spielers, zeigt die Web-Konsole sie an und kann sie von der Forge installieren.
- **Komfort im Launcher:** merkt sich auf Wunsch dein Passwort, startet das Spiel direkt nach dem Öffnen und kann nach dem Spiel speichern, den eigenen Server beenden und sich ganz schließen. Alles davon ist ab Werk aus.
- **Sicherheitsnetz:** Profilverlauf mit Zurücksetzen, Komplettsicherungen mit Wiederherstellen, Mod-Diagnose.
- **Fika-Headless-Clients:** anlegen, einrichten, starten und überwachen.
- **Status-Tools:** Tools wie Fika Hub dürfen auf dem Server-PC Spieler, Raids und Fika-Version ohne Anmeldung lesen, sonst nichts.
- **Updates:** Host, Launcher (Windows und Linux) und der Linux-Server (`sudo sptauth update`) installieren neue Versionen auf Wunsch selbst. Heruntergeladen wird erst nach deiner Bestätigung, angenommen werden nur Pakete mit der Signatur von SPT AUTH, und die bisherigen Dateien bleiben als Sicherung liegen.
- **Mod-Updates:** Host und Launcher vergleichen deine Mods auf Wunsch mit der Forge und zeigen, wofür es eine neuere Version gibt. Installiert wird dabei nichts.
- **Linux-Server:** läuft als Systemdienst ohne Bildschirm, mit dem Befehl `sptauth` für Konsole, Sicherungen, täglichen Neustart und den Umzug von Windows.
- **Linux-Launcher (experimentell):** startet das Spiel über `umu-run` (Proton) und übernimmt Prefix, Proton und Startoptionen aus dem SPT-Launcher. Probleme bitte als Issue melden.
- **Sprachen:** Englisch, Deutsch, Russisch und Chinesisch.

## Schnellstart

1. **Betreiber:** Server beenden, Host-ZIP in den SPT-Ordner entpacken (der Ordner mit `SPT_Runtime`) und `SPT_Runtime\SPT.Auth.Host.exe` starten.
   Unter Linux nimm stattdessen das Linux-Paket und folge seiner [Anleitung](Auth%20Linux/README.md).
2. **Mitspieler:** Launcher-ZIP in den SPT-Ordner entpacken, `SPT_Runtime\SPT.Auth.Launcher.exe` starten und unter „Server hinzufügen“ die Einladung des Betreibers einfügen (oder die Serveradresse eintragen).
   Unter Linux nimm den Linux-Launcher, starte `SPT_Runtime/SPT.Auth.Launcher.Linux` und folge seiner [Anleitung](Auth%20Launcher/README-release-linux.txt).
3. Mit Passwortschutz lädst du neue Spieler im Host unter „Spieler“ ein. Besitzer vorhandener Profile melden sich beim ersten Mal mit einem Einrichtungscode an. Der offizielle SPT-Launcher kann sich an so einem Server nicht anmelden.

Einstellungen, Netzwerkzugriffe und Deinstallation stehen in der Anleitung des jeweiligen Teils:

| Ordner | Inhalt | Enthalten in |
|---|---|---|
| [`Auth Host`](Auth%20Host/README.md) | Programm für den Betreiber | Host |
| [`Authenticator`](Authenticator/README.md) | Server-Mod für Anmeldung, Profilverlauf und Admin-Seite | Host, Linux |
| [`Auth Linux`](Auth%20Linux/README.md) | Dienst und Befehl `sptauth` für einen Linux-Server | Linux |
| [`Auth Launcher`](Auth%20Launcher/README.md) | Launcher für die Mitspieler | Launcher |
| `Auth Server` | Server-Mod `SptAuth.Server`: Konsolenbefehle, sauberes Beenden, Mod-Abgleich | allen |

## Bilder

| | |
|---|---|
| Hauptfenster<br>![Hauptfenster](Auth%20Launcher/showcase/launcher-01-main.png) | Anmeldung<br>![Anmeldung](Auth%20Launcher/showcase/launcher-02-signin.png) |
| Spieler: Nachricht, Konto, Profilverlauf<br>![Spieler: Nachricht, Konto, Profilverlauf](Auth%20Host/showcase/host-02-players.png) | Fortschritt des Mod-Abgleichs<br>![Fortschritt des Mod-Abgleichs](Auth%20Launcher/showcase/launcher-06-modsync-progress.png) |
| Leistungsmonitor<br>![Leistungsmonitor](Auth%20Host/showcase/host-13-monitor.png) | Komplettsicherungen<br>![Komplettsicherungen](Auth%20Host/showcase/host-08-backups.png) |

Alle Ansichten:

<details>
<summary><b>SPT AUTH Host</b> (13)</summary>

| | |
|---|---|
| Live-Konsole mit Befehlen<br>![Live-Konsole mit Befehlen](Auth%20Host/showcase/host-01-console.png) | Spieler: Nachricht, Konto, Profilverlauf<br>![Spieler: Nachricht, Konto, Profilverlauf](Auth%20Host/showcase/host-02-players.png) |
| Fika-Headless-Clients<br>![Fika-Headless-Clients](Auth%20Host/showcase/host-03-headless.png) | Client-Mods<br>![Client-Mods](Auth%20Host/showcase/host-04-mods-client.png) |
| Server-Mods<br>![Server-Mods](Auth%20Host/showcase/host-05-mods-server.png) | Mod-Diagnose<br>![Mod-Diagnose](Auth%20Host/showcase/host-06-diagnosis.png) |
| Mod-Abgleich: was Clients bekommen<br>![Mod-Abgleich: was Clients bekommen](Auth%20Host/showcase/host-07-modsync.png) | Komplettsicherungen<br>![Komplettsicherungen](Auth%20Host/showcase/host-08-backups.png) |
| Sicherung wiederherstellen<br>![Sicherung wiederherstellen](Auth%20Host/showcase/host-09-restore.png) | Einstellungen<br>![Einstellungen](Auth%20Host/showcase/host-10-settings.png) |
| Einstellungen: Sicherheit<br>![Einstellungen: Sicherheit](Auth%20Host/showcase/host-11-settings-more.png) | Erster Start: Passwortschutz<br>![Erster Start: Passwortschutz](Auth%20Host/showcase/host-12-password-protection.png) |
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
- Für das Linux-Paket des Servers: Linux x86_64 mit systemd. Headless-Clients brauchen weiter Windows.
- Für den Linux-Launcher: Linux x86_64 mit grafischer Oberfläche und umu-launcher. .NET ist enthalten.
- SPT 5.0 oder SPT 4.1 ab 4.1.7, das Spiel einmal mit dem offiziellen SPT-Launcher vorbereitet.

## Bauen

Nötig sind das .NET SDK 10 x64 und eine SPT-Installation der Zielversion. Der Build liest dort nur die Server-DLLs.

```powershell
& '.\Auth Host\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Launcher\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
& '.\Auth Linux\build.ps1' -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
```

Für den Linux-Launcher kommt beim Launcher-Build `-Linux` dazu. Für SPT 4.1 kommt `-Spt 4.1` dazu, und `-SptRuntime` zeigt auf eine 4.1-Installation. Die ZIP-Dateien landen im Ordner `dist` des jeweiligen Teils. Die Builds nacheinander ausführen, sie teilen sich Build-Ordner.

## Herkunft und Lizenz

Der Launcher ist ein Fork von [SPT Echo](https://github.com/ahav4ik/spt-echo-launcher) von ahav4ik, das auf dem [SPT Live-style Launcher](https://github.com/ZhsSHBear/spt-live-launcher.) von ZHSsh beruht. Fehler von SPT AUTH bitte nicht bei den Originalprojekten melden.

MIT, siehe [LICENSE](LICENSE). Bibliotheken: [THIRD-PARTY-NOTICES.txt](Auth%20Launcher/THIRD-PARTY-NOTICES.txt).

SPT AUTH ist ein unabhängiges Fanprojekt und steht in keiner Verbindung zum SPT-Team oder zu Battlestate Games.

Dieses Repository bekommt einen Commit je Version. Fehler und Ideen bitte als Issue melden.
