# SPT AUTH

English version: [README.en.md](README.en.md)

Alternativer Launcher für Windows x64, Linux x86_64 und SPT 5.0 oder SPT 4.1 (ab 4.1.7) mit Unterstützung für den Server-Mod **Authenticator** (echte Passwort-Anmeldung, Spielstart mit Sitzungstoken statt Profil-ID).

![SPT AUTH Launcher](showcase/launcher-01-main.png)

## Herkunft (Fork)

SPT AUTH ist ein Fork von **SPT Echo** von ahav4ik. SPT Echo basiert auf dem **SPT Live-style Launcher 1.5.1** von ZHSsh.

- [Original: SPT Echo (ahav4ik)](https://github.com/ahav4ik/spt-echo-launcher)
- [Versionen von SPT Echo](https://github.com/ahav4ik/spt-echo-launcher/releases)
- [Grundlage: SPT Live-style Launcher (ZHSsh)](https://github.com/ZhsSHBear/spt-live-launcher.)

Fehler in SPT AUTH bitte nicht beim Original melden: Die Änderungen dieses Forks stammen nicht von ahav4ik oder ZHSsh.

Die GitHub-Kachel auf der Startseite (Einstellungen → Karten) führt zu SPT AUTH selbst: Quellcode, Versionen, Fehler melden.

## Was SPT AUTH gegenüber SPT Echo ändert

- Portierung auf SPT 5.0 (SPTushonka-Client, Patchen aus `*.spt-bak` vor dem Spielstart).
- Anmeldung an Servern mit dem Mod **Authenticator**: Passwortfenster, Einrichtungscode, Server-Passwort ändern, vom Server abmelden. Das Spiel startet mit einem Sitzungstoken. Ohne Authenticator verhält sich der Launcher wie SPT Echo.
- **Passwort merken** (Haken im Anmeldefenster, ab Werk aus): Der Launcher meldet sich beim nächsten Start selbst an. Windows verschlüsselt das Passwort für dein Benutzerkonto, unter Linux liegt es im Schlüsselbund. Haken entfernen löscht es sofort; nach einem neuen Serverzertifikat musst du es neu eingeben.
- **Linux-Version** des Launchers: startet das Spiel über `umu-run` (Proton) und übernimmt Prefix, Proton und Startoptionen aus dem SPT-Launcher. Anleitung: [`README-release-linux.txt`](README-release-linux.txt), Bau: `build.ps1 -Linux`.
- Server sauber beenden über den eigenen Server-Mod `SptAuth.Server` (der 5.0-Server ignoriert Strg+C).

## Voraussetzungen
- Windows x64.
- SPT 5.0 oder SPT 4.1 (ab 4.1.7) mit vorbereitetem Spielclient. Der Launcher erkennt die Linie am Client-Plugin (`SPTushonka.Core.dll` bzw. `spt/spt-core.dll`).
- .NET 10 x64 Runtime, mindestens 10.0.16 (der Launcher ist nicht eigenständig gebündelt).
- Für Server mit Passwort-Anmeldung muss dort der Mod **Authenticator** laufen. Ohne ihn meldet sich SPT AUTH wie der offizielle Launcher an.
- Der mitgelieferte Server-Mod `SptAuth.Server` gibt es je Linie: `SPT.Auth.Launcher-<Version>.zip` für Server 5.0 (`~5.0.0-0`), `SPT.Auth.Launcher-<Version>-SPT4.1.zip` für Server 4.1 (`~4.1.7`). Die exe ist in beiden gleich.
- Zum Bauen: .NET SDK 10 (geprüft mit 10.0.405) und eine SPT-Installation der gewünschten Linie.

## Installation

Voraussetzungen: SPT 5.0 oder SPT 4.1 (ab 4.1.7) mit vorbereitetem Spielclient und .NET 10 x64 Runtime. Die ZIP muss zur Server-Linie passen (`-SPT4.1` für 4.1).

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

### Mit einer Einladung verbinden

Hat dir der Serverbesitzer eine Einladung geschickt (eine Zeile, die mit `SPTAUTH1:` beginnt), füge sie unter „Server hinzufügen“ ganz oben ein. SPT AUTH zeigt Servername, Adresse und Ablaufdatum und fragt vor dem Verbinden nach. Adresse, Zertifikat und Code sind danach eingetragen, du wählst nur noch Benutzername und Passwort.

- Nimm eine Einladung nur an, wenn sie direkt vom Serverbesitzer kommt. Sie gilt einmal und läuft ab.
- Passt das Zertifikat des Servers nicht zur Einladung, bricht der Launcher ab, bevor er etwas sendet. Bitte dann den Besitzer um eine neue.
- Der Code wird nicht gespeichert. Schließt du den Launcher vor dem Anlegen des Profils, füge die Einladung erneut ein.
- Verlangt ein Server eine Einladung und du hast keine, frag den Besitzer. Braucht einen Server mit Authenticator ab 1.11.0.

### Umstieg von SPT Echo

Beim ersten Start übernimmt SPT AUTH die Daten von SPT Echo:

- Einstellungen: `SptLiveLauncher.Plus.json` wird nach `SptAuth.json` kopiert (die alte Datei bleibt).
- Lokale Profilsperre: `SptLiveLauncher.Plus.access.json` wird nach `SptAuth.access.json` kopiert.
- Sicherungen: `user\LivePlusBackups` wird nach `user\SptAuthBackups` verschoben, sobald der Launcher zum ersten Mal darauf zugreift.

Danach können `SPT.Echo.Launcher.exe` und der alte Server-Mod `user\mods\SptEcho.SaveConfirmation` gelöscht werden (vorher den Server beenden). Der alte Mod ist mit SPT AUTH ohne Funktion.

### Mod-Dateien (Bundles)

Manche Server-Mods bringen eigene Dateien für Waffen, Kleidung oder Karten mit. Fehlen sie auf deinem PC, zeigt SPT AUTH vor dem Spielstart Liste und Größe und lädt sie nach deinem Klick vom Server nach `SPT_Runtime\user\cache\bundles`. Jede Datei wird geprüft. Den offiziellen SPT-Launcher brauchst du dafür nicht.

### Spiel beim Öffnen sofort starten

Mit Einstellungen → „Spiel nach dem Öffnen des Launchers sofort starten“ (ab Werk aus) musst du „Spielen“ nicht mehr drücken: Sobald der Server bereit ist, zählt der große Knopf 5 Sekunden herunter, dann startet das Spiel mit dem angezeigten Profil. Ein Klick oder eine Taste bricht ab, ein Klick auf den Knopf startet sofort. Das passiert nur einmal nach dem Öffnen, nicht nach dem Spielende oder einem Serverwechsel. Bist du nicht angemeldet oder ist das Profil gesperrt, wartet der Launcher wie sonst; mit „Passwort merken“ meldet er sich selbst an. Rückfragen zu Mods und Mod-Dateien erscheinen weiterhin.

### Nach dem Spiel alles beenden

Unter Einstellungen → „Launcher und seinen Server nach dem Spiel beenden“ (ab Werk aus) öffnet sich der Launcher nach dem Spielende nicht wieder: Er lässt den Server speichern, beendet ihn und schließt sich ganz, auch aus dem Infobereich. Bestätigt der Server das Speichern nicht, bleibt er an und der Launcher meldet sich. Ein Server, den nicht der Launcher gestartet hat (z. B. über SPT AUTH Host), läuft weiter. Spielen andere auf deinem Server mit, lass die Option aus, sonst fliegen sie raus.

### BepInEx-Konsole

Das Konsolenfenster von BepInEx bleibt beim Spielen ausgeblendet. Unter Einstellungen → „BepInEx-Konsole im Spiel ausblenden“ lässt sich das abschalten, dann gilt wieder `BepInEx.cfg`. Das Protokoll `BepInEx\LogOutput.log` entsteht in beiden Fällen.

### Mod-Abgleich

Hat der Server `SptAuth.Server` ab 1.5.0 mit eingeschaltetem Mod-Abgleich, prüft SPT AUTH vor jedem Spielstart die Client-Mods (`BepInEx\plugins`, `BepInEx\patchers`). Ein Fenster zeigt, welche Dateien neu kommen oder entfernt werden, wie groß sie sind, und beim Laden Datei, Gesamtfortschritt, Tempo und Restzeit. Jede Datei wird per SHA-256 geprüft, bevor sie ersetzt wird. Entfernte Dateien liegen danach in `SptAuth-sync\backup` im Spielordner (die 5 letzten Abgleiche). „Ohne Abgleich spielen“ gibt es nur, wenn der Server den Abgleich nicht verlangt. Was verteilt wird, stellt der Server-Betreiber im SPT AUTH Host ein. Ersetzt NarcoNet.

**Wichtig:** Mods sind Programme. Dateien wie `.dll` laufen auf deinem PC mit deinen Rechten, und welche das sind, bestimmt der Server-Betreiber. Die Prüfsumme zeigt nur, dass die Datei so ankommt, wie der Server sie anbietet, nicht dass sie harmlos ist. Das Fenster listet Programmdateien deshalb zuerst und mit ⚠. Gleiche nur mit Servern ab, deren Besitzer du vertraust.

### Profil mitnehmen

Der Zielserver braucht Authenticator ab 1.10.0. Geht es gerade nicht, sagt der Launcher beim Klick, warum.

**Von deinem PC aus, ohne Serverwechsel:** Unten rechts ist „Lokal“ gewählt, dann Rechtsklick auf dein Profil (oder Klick oben rechts auf deinen Namen):

- **„Zu Server übertragen…“** schickt den Stand von deinem PC an einen deiner hinterlegten Server.
- **„Von Server holen…“** holt dein Profil von dort auf deinen PC, ein vorhandener Stand wird vorher gesichert.
- Du wählst den Server, meldest dich im selben Fenster an und siehst beide Stände nebeneinander, bevor etwas passiert. Beim Übertragen läuft dein lokaler Server weiter, wenn er mit Passwort geschützt ist. Sonst und immer beim Holen startet er kurz neu: Das übernimmt der Launcher, auch wenn der SPT AUTH Host den Server gestartet hat (beide in gleicher Version). Läuft dort gerade ein Raid, passiert nichts. Nur einen Server im eigenen Konsolenfenster musst du selbst schließen, der Launcher wartet so lange.
- Einen neuen Server wählst du vorher einmal unten rechts aus und bestätigst sein Zertifikat.

**Mit dem anderen Server verbunden** heißen die Punkte „Profil herunterladen…“ und „Profil hochladen…“:

- **Herunterladen:** „In mein SPT übernehmen“ legt das Profil direkt in dein lokales SPT, ein vorhandener Stand wird vorher gesichert. Läuft dein lokaler Server noch, beendet SPT AUTH ihn dafür selbst. Er startet wieder, sobald du „Lokal“ auswählst. Danach zu Hause mit derselben SPT-Version und denselben Server-Mods weiterspielen.
- **Hochladen:** Der Launcher findet dein Profil selbst und zeigt Name, Level und Datum. Der Serverbesitzer gibt den Upload frei (außer er hat die Freigabe abgeschaltet), dann ersetzt er den Stand auf dem Server; zusammengeführt wird nichts.
- **Mods mitschicken:** Beim Hochladen schickt der Launcher (ab 1.13.0) auch Namen, Kennungen und Versionen deiner Server-Mods mit und welche Gegenstände deines Profils in ihren Dateien vorkommen. So sieht der Serverbesitzer, welche Mods ihm fehlen. Dateien werden nicht übertragen.
- **Nach dem Hochladen** zeigt der Launcher unten, ob der Upload noch wartet. Ist er übernommen, erscheint das neue Level nach einigen Sekunden von selbst.
- Es geht nur mit dem Profil, das von diesem Server stammt. Ein zu Hause extra angelegtes Profil hat eine andere Nummer, auch bei gleichem Namen.
- Hat der Besitzer die Funktion ausgeschaltet, fehlen beide Menüpunkte.

### Updates

Einstellungen, "Jetzt prüfen": SPT AUTH sucht auf GitHub nach einer neuen Version für dein SPT und zeigt Version,
Größe und Änderungen. Erst nach "Jetzt aktualisieren" lädt es sie. Beim Start sucht es von selbst, das lässt sich in den
Einstellungen ausschalten.

- Installiert wird nur, was mit dem Schlüssel von SPT AUTH signiert ist. Versionen ohne gültige Signatur nennt SPT AUTH nur
  als Warnung. Spiel und SPT AUTH Host müssen beendet sein, den Server des Launchers beendet SPT AUTH selbst.
- Ein Update ersetzt nur Dateien von SPT AUTH. Profile, Passwörter, Einstellungen und andere Mods bleiben.
- Launcher und Host werden zusammen aktualisiert, wenn beide im selben SPT-Ordner liegen.
- Die bisherigen Dateien liegen danach in SptAuth-update/backup im Spielordner (die letzten 3 Stände). Jeder Stand
  enthält nur die Dateien, die das Update ersetzt hat. Zurück: Programme und Server beenden und den Inhalt der
  Unterordner über den Spielordner kopieren, vom neuesten bis zum gewünschten der Reihe nach.
- Bricht ein Update ab, stellt SPT AUTH die alte Version selbst wieder her, spätestens beim nächsten Start.

### Mod-Updates (Forge)

"Mods", "Auf Updates prüfen" vergleicht deine installierten Mods mit der Forge (sp-mod.com). SPT AUTH installiert dabei
nichts, ein Klick auf den Status öffnet die Seite des Mods.

- Ab dem ersten Klick prüft SPT AUTH beim Öffnen und danach einmal am Tag selbst. Gibt es Updates, steht ihre Anzahl oben
  neben "Mods". Ausschalten: Haken bei "Einmal am Tag prüfen" entfernen. Ohne diesen Klick fragt es nie.
- Von selbst prüft es nur bei "Lokal". Auf einem fremden Server bestimmt dessen Besitzer die Versionen, deshalb fehlt
  dort auch die Anzahl.
- Server-Teil und Plugin eines Mods werden einzeln verglichen. Hat der Autor die Nummer nur in einem Teil erhöht,
  zeigt der andere weiter "Update", obwohl der Mod aktuell ist.
- "Nicht prüfbar" und "Nicht auf der Forge" heißen nicht, dass der Mod aktuell ist.

### Internetzugriffe

SPT AUTH sammelt keine Daten und hat keine Telemetrie. Verbindungen gibt es nur hierhin:

- Der SPT-Server, den du auswählst: Benutzername, Profilabfragen und Spielstart, mit Authenticator auch das
  Passwort (über HTTPS). Beim Mod-Abgleich lädt der Launcher Mods von dort und meldet den Fortschritt zurück.
  Welche Dateien kommen, siehst du vorher und kannst abbrechen.
- api.ipify.org: nur nach Klick auf "Öffentliche IP abrufen" im Fenster für Freunde. Der Dienst sieht dabei deine
  öffentliche IP-Adresse, sonst wird nichts gesendet.
- GitHub (api.github.com, github.com und dessen Download-Server): Update-Suche beim Start (ab Werk an, in den
  Einstellungen abschaltbar) und nach Klick auf "Jetzt prüfen". Geladen wird ein Update erst nach
  "Jetzt aktualisieren". GitHub sieht dabei deine IP-Adresse sowie Name und Version des Programms.
- Forge (sp-mod.com): Mod-Updates, erst nach dem ersten Klick auf "Auf Updates prüfen", ab dann beim Öffnen und einmal
  am Tag (abschaltbar). Die Forge sieht dabei Kennungen und Versionen deiner Mods, die SPT-Version, deine IP-Adresse
  sowie Name und Version des Programms.

Links zur Forge, zu GitHub und zum Fika-Wiki öffnen nur nach Klick deinen Browser.

### Deinstallation

1. Launcher, Spiel und Server beenden.
2. In SPT_Runtime löschen: SPT.Auth.Launcher.exe, logo.png, den Ordner avatars und alle Dateien, die mit
   "SptAuth." oder "SptAuth-" beginnen.
3. Den Ordner user/SptAuthChannel löschen. user/SptAuthBackups enthält deine Profilsicherungen: nur löschen,
   wenn du sie nicht mehr brauchst.
4. Den Ordner user/mods/SptAuth.Server löschen, aber nicht, wenn du SPT AUTH Host weiter nutzt.
5. Im Spielordner löschen, falls vorhanden: SptAuth-sync, SptAuth-update, README.txt und die Dateien `LICENSE-SPT-AUTH*.txt`.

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
