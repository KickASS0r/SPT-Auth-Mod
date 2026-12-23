SPT AUTH {VERSION}

Fork von / fork of SPT Echo (ahav4ik), basierend auf / based on SPT Live-style Launcher 1.5.1 (ZHSsh).

======================================== DEUTSCH ========================================

INSTALLATION

1. Den Ordner SPT_Runtime aus dem Archiv in den SPT-Spielordner entpacken.
2. Mit dem vorhandenen SPT_Runtime zusammenführen, Ordnerstruktur beibehalten.
3. In SPT_Runtime die Datei SPT.Auth.Launcher.exe starten.

Das Archiv nicht direkt in SPT_Runtime entpacken.

VORAUSSETZUNGEN

- Windows x64.
- SPT 5.0 oder SPT 4.1 (ab 4.1.6) mit vorbereitetem Spielclient. Der Launcher erkennt die
  Version selbst; der mitgelieferte Server-Mod (user/mods/SptAuth.Server) gehört zu diesem Paket:
  SPT.Auth.Launcher-<Version>.zip für 5.0, SPT.Auth.Launcher-<Version>-SPT4.1.zip für 4.1.
- .NET 10 x64 Runtime, mindestens 10.0.16.

HINWEISE

logo.png und user/mods gehören zum Launcher und bleiben neben der exe.
Einstellungen liegen in SptAuth.json neben der exe.

Umstieg von SPT Echo: Beim ersten Start werden Einstellungen (SptLiveLauncher.Plus.json),
lokale Profilsperre und Sicherungen (user/LivePlusBackups) übernommen. Danach können
SPT.Echo.Launcher.exe und user/mods/SptEcho.SaveConfirmation gelöscht werden (Server vorher beenden).

Server mit dem Mod "Authenticator" verlangen ein Passwort; das Spiel startet dann mit einem Sitzungstoken.
Mit "Passwort merken" im Anmeldefenster meldet sich der Launcher künftig selbst an. Das Passwort liegt für dein
Windows-Konto verschlüsselt in SptAuth.passwords.json; Haken entfernen löscht es sofort.

Profil mitnehmen (Server mit Authenticator ab 1.10.0): Bei "Lokal" Rechtsklick auf dein Profil, "Zu Server
übertragen…" oder "Von Server holen…", Server wählen und anmelden. Oder: Server unten rechts wählen, anmelden, dann oben rechts auf deinen
Namen klicken: "Profil herunterladen…" und später "Profil hochladen…". Der Launcher legt die Datei selbst in dein SPT und
findet sie beim Hochladen wieder. Der Serverbesitzer gibt Uploads frei und kann die Funktion ausschalten, dann fehlen
beide Punkte. Der Upload ersetzt den Stand auf dem Server.

Mod-Abgleich (Server mit SptAuth.Server ab 1.5.0): Vor dem Spielstart lädt SPT AUTH die Client-Mods
des Servers (BepInEx/plugins, BepInEx/patchers) mit Fortschrittsanzeige, prüft jede Datei per SHA-256 und
legt entfernte Dateien in SptAuth-sync/backup im Spielordner ab. Ersetzt NarcoNet.
Mods sind Programme und laufen mit deinen Rechten: Gleiche nur mit Servern ab, deren Besitzer du vertraust.

INTERNETZUGRIFFE

SPT AUTH sammelt keine Daten und hat keine Telemetrie. Verbindungen gibt es nur hierhin:
- Der SPT-Server, den du auswählst: Benutzername, Profilabfragen und Spielstart, mit Authenticator auch das
  Passwort (über HTTPS). Beim Mod-Abgleich lädt der Launcher Mods von dort und meldet den Fortschritt zurück.
  Welche Dateien kommen, siehst du vorher und kannst abbrechen.
- api.ipify.org: nur nach Klick auf "Öffentliche IP abrufen" im Fenster für Freunde. Der Dienst sieht dabei deine
  öffentliche IP-Adresse, sonst wird nichts gesendet.
Links zur Forge, zu GitHub und zum Fika-Wiki öffnen nur nach Klick deinen Browser.

DEINSTALLATION

1. Launcher, Spiel und Server beenden.
2. In SPT_Runtime löschen: SPT.Auth.Launcher.exe, logo.png, den Ordner avatars und alle Dateien, die mit
   "SptAuth." oder "SptAuth-" beginnen.
3. Den Ordner user/SptAuthChannel löschen. user/SptAuthBackups enthält deine Profilsicherungen: nur löschen,
   wenn du sie nicht mehr brauchst.
4. Den Ordner user/mods/SptAuth.Server löschen, aber nicht, wenn du SPT AUTH Host weiter nutzt.
5. Im Spielordner löschen, falls vorhanden: SptAuth-sync, README.txt und die Dateien LICENSE-SPT-AUTH*.txt.
Profile bleiben erhalten. Mods aus dem Mod-Abgleich bleiben in BepInEx liegen.

Das Paket enthält keine Spielerprofile, Passwörter oder persönlichen Pfade.

SPT AUTH ist ein Fork. Fehler bitte nicht beim Original melden.

======================================== ENGLISH ========================================

INSTALLATION

1. Extract the SPT_Runtime folder from the archive into your SPT game folder.
2. Merge it with the existing SPT_Runtime folder, keeping the folder structure.
3. Open SPT_Runtime and run SPT.Auth.Launcher.exe.

Do not extract the archive directly into SPT_Runtime.

REQUIREMENTS

- Windows x64.
- SPT 5.0 or SPT 4.1 (4.1.6 or later) with a prepared game client. The launcher detects the
  version itself; the bundled server mod (user/mods/SptAuth.Server) belongs to this package:
  SPT.Auth.Launcher-<version>.zip for 5.0, SPT.Auth.Launcher-<version>-SPT4.1.zip for 4.1.
- .NET 10 x64 runtime, 10.0.16 or later.

NOTES

Keep logo.png and user/mods together with the launcher.
Settings are stored in SptAuth.json next to the exe.

Switching from SPT Echo: on the first start the settings (SptLiveLauncher.Plus.json), the local
profile lock and the backups (user/LivePlusBackups) are taken over. Afterwards
SPT.Echo.Launcher.exe and user/mods/SptEcho.SaveConfirmation can be deleted (stop the server first).

Servers running the "Authenticator" mod require a password; the game then starts with a session token.
With "Remember password" in the sign-in window the launcher signs in by itself from then on. The password is kept in
SptAuth.passwords.json, encrypted for your Windows account; unticking the box deletes it at once.

Taking your profile along (server with Authenticator 1.10.0 or later): on "Local" right-click your profile, "Send to
server…" or "Fetch from server…", choose the server and sign in. Or: choose the server at the bottom right, sign in, then
click your name at the top right: "Download profile…" and later "Upload profile…". The launcher puts the file into your SPT
and finds it again for the upload. The server owner approves uploads and can switch the function off; both entries are then
missing. An upload replaces the state on the server.

Mod sync (server with SptAuth.Server 1.5.0 or later): before the game starts, SPT AUTH downloads the
server's client mods (BepInEx/plugins, BepInEx/patchers) with a progress window, checks every file by
SHA-256 and keeps removed files in SptAuth-sync/backup in the game folder. Replaces NarcoNet.
Mods are programs and run with your rights: only sync with servers whose owner you trust.

NETWORK ACCESS

SPT AUTH collects no data and has no telemetry. It only connects to:
- The SPT server you choose: user name, profile requests and game start, with Authenticator also the
  password (over HTTPS). During mod sync the launcher downloads mods from it and reports the progress back.
  You see the files beforehand and can cancel.
- api.ipify.org: only after a click on "Get public IP" in the window for friends. The service sees your
  public IP address, nothing else is sent.
Links to The Forge, GitHub and the Fika wiki open your browser, only when you click them.

UNINSTALL

1. Close the launcher, the game and the server.
2. In SPT_Runtime delete SPT.Auth.Launcher.exe, logo.png, the folder avatars and all files whose names start
   with "SptAuth." or "SptAuth-".
3. Delete the folder user/SptAuthChannel. user/SptAuthBackups holds your profile backups: delete it only if
   you no longer need them.
4. Delete the folder user/mods/SptAuth.Server, but not if you keep using SPT AUTH Host.
5. In the game folder delete, if present: SptAuth-sync, README.txt and the files LICENSE-SPT-AUTH*.txt.
Profiles are kept. Mods that came with mod sync stay in BepInEx.

The package contains no player profiles, passwords or personal paths.

SPT AUTH is a fork. Please do not report its bugs to the original projects.

==================================== LINKS / LICENSE ====================================

Original SPT Echo:
https://github.com/ahav4ik/spt-echo-launcher

SPT Live-style Launcher (ZHSsh):
https://github.com/ZhsSHBear/spt-live-launcher.

MIT License, original copyright notice preserved: LICENSE-SPT-AUTH.txt
Bundled libraries: LICENSE-SPT-AUTH-ThirdParty.txt
