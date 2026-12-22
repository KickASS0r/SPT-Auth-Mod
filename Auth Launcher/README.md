# SPT AUTH

English version: [README.en.md](README.en.md)

Alternativer Launcher für Windows x64 und SPT 5.0 oder SPT 4.1 (ab 4.1.6) mit Unterstützung für den Server-Mod **Authenticator** (echte Passwort-Anmeldung, Spielstart mit Sitzungstoken statt Profil-ID).

![SPT AUTH Launcher](showcase/launcher-01-main.png)

## Herkunft (Fork)

SPT AUTH ist ein Fork von **SPT Echo** von ahav4ik. SPT Echo basiert auf dem **SPT Live-style Launcher 1.5.1** von ZHSsh.

- [Original: SPT Echo (ahav4ik)](https://github.com/ahav4ik/spt-echo-launcher)
- [Versionen von SPT Echo](https://github.com/ahav4ik/spt-echo-launcher/releases)
- [Grundlage: SPT Live-style Launcher (ZHSsh)](https://github.com/ZhsSHBear/spt-live-launcher.)

Fehler in SPT AUTH bitte nicht beim Original melden: Die Änderungen dieses Forks stammen nicht von ahav4ik oder ZHSsh.

Die Oberfläche zeigt diesen Hinweis auch auf der Startseite in der GitHub-Kachel („Fork von SPT Echo“).

## Was SPT AUTH gegenüber SPT Echo ändert

- Portierung auf SPT 5.0 (SPTushonka-Client, Patchen aus `*.spt-bak` vor dem Spielstart).
- Anmeldung an Servern mit dem Mod **Authenticator**: Passwortfenster, Einrichtungscode, Server-Passwort ändern, vom Server abmelden. Das Spiel startet mit einem Sitzungstoken. Ohne Authenticator verhält sich der Launcher wie SPT Echo.
- Server sauber beenden über den eigenen Server-Mod `SptAuth.Server` (der 5.0-Server ignoriert Strg+C).

## Voraussetzungen
- Windows x64.
- SPT 5.0 oder SPT 4.1 (ab 4.1.6) mit vorbereitetem Spielclient. Der Launcher erkennt die Linie am Client-Plugin (`SPTushonka.Core.dll` bzw. `spt/spt-core.dll`).
- .NET 10 x64 Runtime (der Launcher ist nicht eigenständig gebündelt).
- Für Server mit Passwort-Anmeldung muss dort der Mod **Authenticator** laufen. Ohne ihn meldet sich SPT AUTH wie der offizielle Launcher an.
- Der mitgelieferte Server-Mod `SptAuth.Server` gibt es je Linie: `SPT.Auth.Launcher-<Version>.zip` für Server 5.0 (`~5.0.0-0`), `SPT.Auth.Launcher-<Version>-SPT4.1.zip` für Server 4.1 (`~4.1.6`). Die exe ist in beiden gleich.
- Zum Bauen: .NET SDK 10 (geprüft mit 10.0.405) und eine SPT-Installation der gewünschten Linie.

## Installation

Voraussetzungen: SPT 5.0 oder SPT 4.1 (ab 4.1.6) mit vorbereitetem Spielclient und .NET 10 x64 Runtime. Die ZIP muss zur Server-Linie passen (`-SPT4.1` für 4.1).

1. Den Ordner `SPT_Runtime` aus der ZIP in den SPT-Spielordner entpacken und mit dem vorhandenen `SPT_Runtime` zusammenführen (Ordnerstruktur samt `user/mods` beibehalten).
2. `SPT_Runtime\SPT.Auth.Launcher.exe` starten.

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

### Umstieg von SPT Echo

Beim ersten Start übernimmt SPT AUTH die Daten von SPT Echo:

- Einstellungen: `SptLiveLauncher.Plus.json` wird nach `SptAuth.json` kopiert (die alte Datei bleibt).
- Lokale Profilsperre: `SptLiveLauncher.Plus.access.json` wird nach `SptAuth.access.json` kopiert.
- Sicherungen: `user\LivePlusBackups` wird nach `user\SptAuthBackups` verschoben, sobald der Launcher zum ersten Mal darauf zugreift.

Danach können `SPT.Echo.Launcher.exe` und der alte Server-Mod `user\mods\SptEcho.SaveConfirmation` gelöscht werden (vorher den Server beenden). Der alte Mod ist mit SPT AUTH ohne Funktion.

### Mod-Dateien (Bundles)

Manche Server-Mods bringen eigene Dateien für Waffen, Kleidung oder Karten mit. Fehlen sie auf deinem PC, zeigt SPT AUTH vor dem Spielstart Liste und Größe und lädt sie nach deinem Klick vom Server nach `SPT_Runtime\user\cache\bundles`. Jede Datei wird geprüft. Den offiziellen SPT-Launcher brauchst du dafür nicht.

### BepInEx-Konsole

Das Konsolenfenster von BepInEx bleibt beim Spielen ausgeblendet. Unter Einstellungen → „BepInEx-Konsole im Spiel ausblenden“ lässt sich das abschalten, dann gilt wieder `BepInEx.cfg`. Das Protokoll `BepInEx\LogOutput.log` entsteht in beiden Fällen.

### Mod-Abgleich

Hat der Server `SptAuth.Server` ab 1.5.0 mit eingeschaltetem Mod-Abgleich, prüft SPT AUTH vor jedem Spielstart die Client-Mods (`BepInEx\plugins`, `BepInEx\patchers`). Ein Fenster zeigt, welche Dateien neu kommen oder entfernt werden, wie groß sie sind, und beim Laden Datei, Gesamtfortschritt, Tempo und Restzeit. Jede Datei wird per SHA-256 geprüft, bevor sie ersetzt wird. Entfernte Dateien liegen danach in `SptAuth-sync\backup` im Spielordner (die 5 letzten Abgleiche). „Ohne Abgleich spielen“ gibt es nur, wenn der Server den Abgleich nicht verlangt. Was verteilt wird, stellt der Server-Betreiber im SPT AUTH Host ein. Ersetzt NarcoNet.

### Internetzugriffe

SPT AUTH sammelt keine Daten und hat keine Telemetrie. Verbindungen gibt es nur hierhin:

- Der SPT-Server, den du auswählst: Benutzername, Profilabfragen und Spielstart, mit Authenticator auch das
  Passwort (über HTTPS). Beim Mod-Abgleich lädt der Launcher Mods von dort und meldet den Fortschritt zurück.
  Welche Dateien kommen, siehst du vorher und kannst abbrechen.
- api.ipify.org: nur nach Klick auf "Öffentliche IP abrufen" im Fenster für Freunde. Der Dienst sieht dabei deine
  öffentliche IP-Adresse, sonst wird nichts gesendet.

Links zur Forge, zu GitHub und zum Fika-Wiki öffnen nur nach Klick deinen Browser.

### Deinstallation

1. Launcher, Spiel und Server beenden.
2. In SPT_Runtime löschen: SPT.Auth.Launcher.exe, logo.png, den Ordner avatars und alle Dateien, die mit
   "SptAuth." oder "SptAuth-" beginnen.
3. Den Ordner user/SptAuthChannel löschen. user/SptAuthBackups enthält deine Profilsicherungen: nur löschen,
   wenn du sie nicht mehr brauchst.
4. Den Ordner user/mods/SptAuth.Server löschen, aber nicht, wenn du SPT AUTH Host weiter nutzt.
5. Im Spielordner löschen, falls vorhanden: SptAuth-sync, README.txt und die Dateien `LICENSE-SPT-AUTH*.txt`.

Profile bleiben erhalten. Mods aus dem Mod-Abgleich bleiben in BepInEx liegen.

### Server auf einem anderen Rechner

SPT AUTH kann sich mit einem Server verbinden, der auf einem anderen Rechner läuft (Serverliste im Launcher). Mit diesem Server spricht der Launcher nur über HTTPS: Anmeldung, Profile, Spielstart. Speicherbestätigung und sauberes Beenden gehen über eine Datei im Serverordner und funktionieren deshalb nur, wenn der Launcher den Server auf demselben Rechner selbst gestartet hat. Einen fremden Server beendet SPT AUTH nie.

| Rechner | Was dort hingehört |
|---|---|
| Spieler-PC | Diese ZIP und das vorbereitete Spiel. `user/mods/SptAuth.Server` bleibt dort ohne Funktion, solange auf diesem PC kein Server läuft. |
| Host | SPT-Server mit dem Paket **SPT AUTH Host** (enthält den Mod **Authenticator** für die Passwort-Anmeldung), optional **Gift Code Lock**. |
| Host, Server über SPT AUTH gestartet | Zusätzlich diese ZIP. Nur dann bestätigt der Launcher das Speichern und kann den Server sauber beenden. |
| Host, Server direkt oder als Dienst gestartet | `SptAuth.Server` ist nicht nötig. Ohne Start durch den Launcher tut er nichts. |

Von außen erreichbar machen: Passwörter gehen dann über das Netz, und das Zertifikat des Servers ist selbst signiert. Den Server nur über ein VPN (zum Beispiel WireGuard) erreichbar machen, nicht direkt im Internet. Vorher in `SPT_Data/configs/http.json` den Standard-Admin `webAuthenticationConfig.defaultUser` (`spt`/`spt`, von jeder IP erlaubt) ändern.

Getestet ist bisher nur der Betrieb auf einem Rechner.

## Bauen

Nötig ist das .NET SDK 10 x64 und eine SPT-Installation der Ziel-Linie (für die Server-Bibliotheken des Mods).

```powershell
.\build.ps1 -SptRuntime 'D:\Games\SPT-5.0\SPT_Runtime'
.\build.ps1 -Spt 4.1 -SptRuntime 'D:\Games\SPT-4.1\SPT_Runtime'   # Paket für SPT 4.1
```

Ergebnis in `dist`: `SPT_Runtime\SPT.Auth.Launcher.exe`, `logo.png`, der Server-Mod unter `user\mods\SptAuth.Server` und die ZIP `SPT.Auth.Launcher-<Version>.zip`. Mit `-Spt 4.1` liegt der Ordner unter `dist\SPT4.1`, die ZIP heißt `SPT.Auth.Launcher-<Version>-SPT4.1.zip`.

## Aufbau

- `SptAuthLauncher.csproj` mit den C#- und AXAML-Dateien (Namespace `SptAuth`, Assembly `SPT.Auth.Launcher`).
- `assets` enthält Symbol, eingebautes Logo und Bild des Spielen-Knopfs.
- Der Server-Mod liegt im Nachbarordner `../Auth Server` (`AuthServer.csproj`, Assembly `SptAuth.Server`); `build.ps1` baut ihn mit.

## Dateien neben der exe

| Datei/Ordner | Inhalt |
|---|---|
| `SptAuth.json` | Einstellungen |
| `SptAuth.access.json` | lokale Profilsperre |
| `SptAuth-server.log`, `SptAuth-error.log` | Serverausgabe und Fehler des Launchers |
| `avatars` | eigene Profilbilder |
| `user\SptAuthBackups` | Profilsicherungen |
| `user\SptAuthChannel` | Kanal zum Server-Mod (Speichern bestätigen, Server beenden) |

## Sprachen

Die Oberfläche gibt es auf Englisch, Deutsch, Russisch und vereinfachtem Chinesisch.

## Lizenz

MIT, der Urheberhinweis von ZHSsh in `LICENSE` bleibt erhalten. Logo „Escape From Tushonka“ und Marken von Battlestate Games fallen nicht unter die MIT-Lizenz (siehe `LICENSE`).

SPT AUTH ist ein unabhängiges Fanprojekt und steht weder mit dem SPT-Team noch mit Battlestate Games in Verbindung.
