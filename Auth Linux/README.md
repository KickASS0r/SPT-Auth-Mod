# SPT AUTH für Linux

Betreibt den SPT-Server auf einem Linux-Rechner ohne Bildschirm: als Dienst, der mit dem System startet, mit dem Befehl `sptauth` für alles Weitere. Passwortschutz, Konten, Profilverlauf und Mod-Abgleich sind dieselben wie beim SPT AUTH Host für Windows. Deine Mitspieler spielen weiter unter Windows mit dem Launcher SPT AUTH.

## Voraussetzungen

- Linux x86_64 mit systemd, z. B. Ubuntu, Debian, Fedora, openSUSE oder Arch.
- Der Ordner `SPT_Runtime` einer SPT-Installation. Er enthält den Linux-Server von SPT schon (`SPT.Server.Linux`).
- ASP.NET Core Runtime 10 (mindestens 10.0.16) und ICU. Fehlen sie, bietet das Installationsskript an, sie zu holen.
- Das passende Paket: `SPT.Auth.Linux-<Version>.zip` für SPT 5.0, mit der Endung `-SPT4.1` für SPT 4.1 ab 4.1.7.

## Installation

Leg den SPT-Ordner nach `/opt/spt`, wie in den Beispielen. Dort läuft der Server als eigener Benutzer `sptauth`, und eine Lücke in einem Mod betrifft im Normalfall nur ihn. Unter `/home/<Name>` geht es auch, der Server läuft dann aber als `<Name>` und teilt sich die Rechte mit allem, was diesem Benutzer gehört, auch mit dem Installationsskript, das du später als root startest.

1. Den Server unter Windows beenden und `SPT_Runtime` nach `/opt/spt/SPT_Runtime` kopieren. Für eine neue Installation stattdessen das Archiv von der [Release-Seite von SPT](https://github.com/SP-Tushonka/build/releases) nach `/opt/spt` entpacken. Sollen Mitspieler deine Client-Mods über den Mod-Abgleich bekommen, kopiere auch `BepInEx` nach `/opt/spt/BepInEx`. Das Spiel selbst wird nicht gebraucht.
2. Das Paket nach `/opt/spt` entpacken: `sudo unzip -o SPT.Auth.Linux-<Version>.zip -d /opt/spt`
3. Installieren: `sudo bash /opt/spt/install-linux.sh`

Kennt dein System `sudo` nicht oder darf dein Benutzer es nicht verwenden, melde dich mit `su -` als root an und lass `sudo` in allen Befehlen weg.

Unter `/home/<Name>` läuft der Server als Benutzer `<Name>`, an jedem anderen Ort legt das Skript dafür den Benutzer `sptauth` an. `SPT_Runtime` und `BepInEx` gehören danach diesem Benutzer. Vom übrigen Inhalt von `/home` sieht der Server im Normalfall nichts. Es fragt, ob andere Rechner zugreifen dürfen.

Mit `--yes --open` läuft es ohne Fragen, `--port 6970` setzt den Port, `--uninstall` entfernt Dienst und Befehl. SPT, Profile und Sicherungen bleiben dabei erhalten.

## Befehle

| Befehl | Wirkung |
|---|---|
| `sudo sptauth start`, `stop`, `restart` | Starten, speichern und beenden, neu starten |
| `sudo sptauth status` | Zustand, Speicher, Schutz, nächster Neustart |
| `sudo sptauth console` | Live-Ausgabe mit Eingabe; Strg+C verlässt sie, der Server läuft weiter |
| `sudo sptauth logs` | Protokoll mitlesen |
| `sudo sptauth backup`, `backups` | Jetzt sichern, Sicherungen auflisten |
| `sudo sptauth restore <Datei> [Teile]` | Sicherung zurückspielen; Teile: `profiles,mods,settings`. SPT AUTH selbst behält seine Version |
| `sudo sptauth import <Datei>` | Profile und Konten aus einer Sicherung des Windows-Hosts übernehmen |
| `sudo sptauth schedule restart 05:00` | Täglicher Neustart, `off` schaltet ihn aus |
| `sudo sptauth schedule backup 04:30` | Tägliche Sicherung, die neuesten 7 bleiben |
| `sudo sptauth network open 6969` | Für andere Rechner öffnen, `local` schließt wieder |
| `sudo sptauth protect on` | Passwortschutz an oder aus |
| `sudo sptauth diagnose` | Welche Mods geladen wurden und welche warum nicht |
| `sudo sptauth update` | Neue Version von SPT AUTH installieren, `update check` sucht nur |

Alles andere geht an die Server-Konsole, z. B. `sudo sptauth players`, `sudo sptauth msg all Hallo`, `sudo sptauth setupcode Alice` oder `sudo sptauth accounts`. `sudo sptauth help` listet alles.

Spieler können ihr Profil mitnehmen und wieder hochladen: `sudo sptauth uploads` zeigt wartende Uploads, `approveupload <profil> <nummer>` und `rejectupload <profil> <nummer>` entscheiden, `uploads off` schaltet die Funktion ganz aus.

Fehlen dem Server Mods, die ein Spieler zu Hause hat (ab 1.13.0), zeigt die SIC sie unter „Profil-Uploads“ mit Link zur Forge. Dort kannst du sie auch installieren: Der Dienst warnt die Spieler eine Minute vorher, startet den Server neu (unter SPT 5.0 erst nach einem laufenden Raid) und nimmt die Mods wieder heraus, wenn er damit nicht richtig startet. Für Mods als .7z-Datei vorher `sudo apt install libarchive-tools`. Einzelheiten stehen in der Anleitung des Authenticators.

Eine Profildatei übernimmst du selbst mit `sudo sptauth importprofile /opt/spt/<Datei>.json`, auch die eines neuen Spielers (danach `sudo sptauth setupcode <Name>`). Leg sie dafür in den SPT-Ordner: `/tmp` und den übrigen Inhalt von `/home` sieht der Server nicht. Der Benutzer, unter dem der Server läuft, muss sie lesen dürfen. Lösche sie danach wieder.

## Vom Windows-PC umziehen

1. Im SPT AUTH Host „Sicherungen“ öffnen und „Jetzt sichern“ klicken (Host ab 1.8.0).
2. Die ZIP auf den Linux-Rechner kopieren, z. B. nach `/home/server`.
3. `sudo sptauth import /home/server/<Sicherung>.zip`

Übernommen werden Profile, Konten, Passwörter und Profilverlauf. Sie ersetzen die auf dem Linux-Server; der bisherige Stand wird vorher gesichert. Mods und Einstellungen bleiben, wie sie sind. Fehlen Server-Mods, die in der Sicherung enthalten sind, nennt der Befehl sie. Spiel danach nur noch auf einem der beiden Server, die Stände gleichen sich nicht ab.

## Mitspieler verbinden

1. `sudo sptauth network open`, dann `sudo sptauth restart`.
2. Den Port (Standard TCP 6969) in der Firewall des Rechners öffnen, z. B. `sudo ufw allow 6969/tcp`, bei einem Heimanschluss auch im Router, bei einem gemieteten Server in dessen Verwaltung.
3. Jeden neuen Spieler einladen: `sudo sptauth invite <Adresse>:6969 <Notiz>` gibt eine Zeile Text aus, die der Spieler im Launcher SPT AUTH (ab 1.11.0) unter „Server hinzufügen“ einfügt. Schick sie nur ihm direkt, sie gilt einmal und 72 Stunden. Für ein vorhandenes Profil: `sudo sptauth invite <Adresse>:6969 --profile <Name>`.

`sudo sptauth invites` zeigt die Einladungen, `revokeinvite <#nummer>` widerruft eine (die Nummer in Anführungszeichen setzen, z. B. `'#3'`). Neue Installationen verlangen für jedes neue Profil eine Einladung. Nach einem Update bleibt die Registrierung offen, bis du `sudo sptauth requireinvite on` eingibst.

Lass den Passwortschutz an, wenn der Server aus dem Internet erreichbar ist.

`network open` erlaubt das bekannte Standardkonto der Web-Konsole (SIC) nur noch vom Server selbst. Von deinem PC aus erreichst du sie über einen Tunnel: `ssh -L 7969:127.0.0.1:6969 <Benutzer>@<Server>`, dann `https://127.0.0.1:7969` öffnen. Port 6969 bleibt so für einen eigenen SPT-Server auf deinem PC frei.

## Gut zu wissen

- **Sicherheitsmeldungen:** Sperren nach Fehlversuchen, neue Konten, zurückgesetzte Passwörter und Anmeldungen von neuen Adressen stehen als „Security notice“ in `sudo sptauth logs`. `sudo sptauth security` listet die letzten auf, `sudo sptauth authstatus` zeigt Schutz und Registrierung.
- **Schutz nicht wirksam:** Ein einziger unpassender Server-Mod kann dazu führen, dass SPT alle Mods abschaltet, auch den Passwortschutz. Der Dienst prüft das bei jedem Start. Ist der Schutz eingeschaltet, aber nicht aktiv, beendet er den Server wieder. `sudo sptauth diagnose` nennt den Grund.
- **Abstürze:** Der Server startet nach 5 Sekunden neu, höchstens dreimal in 10 Minuten.
- **Täglicher Neustart:** Spieler bekommen 10 Minuten und 1 Minute vorher eine Nachricht. Unter SPT 5.0 wartet er bis zu 30 Minuten auf laufende Raids.
- **Sicherungen** liegen in `/var/backups/sptauth` und enthalten Kontodaten. Nicht dabei sind Anmeldungen der Web-Konsole und Zertifikate.
- **Mods hinzufügen:** in `/opt/spt/SPT_Runtime/user/mods` kopieren, dann `sudo sptauth restart`. Außerhalb von `/home` oder nach dem Kopieren als root vorher den Besitzer setzen, z. B. `sudo chown -R sptauth: /opt/spt/SPT_Runtime`.
- **Aktualisieren:** `sudo sptauth update` (ab 1.12.1) zeigt die neue Version und lädt sie nach deiner Bestätigung von GitHub. Angenommen werden nur Pakete mit gültiger Signatur von SPT AUTH. Der Server speichert und stoppt, bekommt die neuen Dateien und startet wieder. Klappt etwas nicht, kommt der bisherige Stand zurück. Das Update läuft auch zu Ende, wenn deine Verbindung abreißt; die Ausgabe steht in `/usr/local/lib/sptauth/update.log`. Konten und Einstellungen bleiben. SPT selbst wird nicht aktualisiert.
- **Hinweis auf neue Versionen:** Der Dienst fragt einmal am Tag bei GitHub nach und schreibt neue Versionen ins Protokoll und in `sudo sptauth status`. Er lädt und installiert nichts von selbst. Abschalten: `"CheckUpdates": false` in `/etc/sptauth/config.json`.
- **Von Hand aktualisieren** (nötig bei 1.12.0 und älter): zuerst `sudo sptauth stop`, dann das neue Paket über den SPT-Ordner entpacken und `install-linux.sh` erneut ausführen. Das Skript startet den Server wieder.
- **.NET aktuell halten:** Hat das Skript .NET selbst geholt, liegt es in `/usr/local/lib/sptauth/dotnet` und wird nicht vom System aktualisiert. Für eine neuere Fassung diesen Ordner löschen und das Skript erneut ausführen.
- **Weitere Einstellungen:** `/etc/sptauth/config.json` (`RestartWarnMinutes`, `BackupKeep`, `BackupFolder`, `CheckUpdates`).
- **Fika:** Der Server-Mod läuft auf dem Linux-Server mit. Headless-Clients sind das Windows-Spiel und laufen nicht über dieses Paket.
