SPT AUTH {VERSION} - Launcher für Linux / launcher for Linux

Fork von / fork of SPT Echo (ahav4ik), basierend auf / based on SPT Live-style Launcher 1.5.1 (ZHSsh).

======================================== DEUTSCH ========================================

Dieses Paket ist für Spieler. Für einen SPT-Server unter Linux ohne Bildschirm gibt es "SPT AUTH für Linux".

VORAUSSETZUNGEN

- Linux x86_64 mit grafischer Oberfläche (X11, unter Wayland mit XWayland), fontconfig und ICU.
- SPT 5.0 oder SPT 4.1 (ab 4.1.7), einmal mit dem SPT-Launcher (SPT.Launcher.Linux) vorbereitet und gestartet.
- umu-launcher (Befehl umu-run) aus der Paketverwaltung deiner Distribution.
- Nur wenn du den Server auf demselben PC laufen lässt: ASP.NET Core Runtime 10.
- Nur für "Passwort merken": secret-tool (Paket libsecret, bei Debian und Ubuntu libsecret-tools) und ein
  Schlüsselbund wie GNOME-Schlüsselbund oder KWallet.

INSTALLATION

1. Das Archiv in den SPT-Ordner entpacken, also dorthin, wo EscapeFromTarkov.exe liegt.
2. In SPT_Runtime starten: ./SPT.Auth.Launcher.Linux
   Fehlt das Ausführungsrecht: chmod +x SPT.Auth.Launcher.Linux

SPIELSTART

Wine-Prefix, Proton und Startoptionen übernimmt SPT AUTH aus dem SPT-Launcher. Ändern kannst du sie in den
Einstellungen unter "Spielstart (Proton)". Ohne Angabe nimmt der Launcher ~/.local/share/spt-auth/prefix und das
neueste GE-Proton, das umu-run selbst lädt. Der erste Start eines neuen Prefix dauert einige Minuten.
Startet das Spiel nicht, steht der Grund in SptAuth-game.log neben dem Launcher.

MIT EINLADUNG VERBINDEN

Die Zeile vom Serverbesitzer (beginnt mit SPTAUTH1:) unter "Server
hinzufügen" einfügen. Adresse, Zertifikat und Code sind dann eingetragen. Nimm nur Einladungen an, die direkt vom
Besitzer kommen; sie gelten einmal und laufen ab.

PASSWORT MERKEN

Mit dem Haken im Anmeldefenster liegt dein Server-Passwort im Schlüsselbund deiner Oberfläche und der Launcher
meldet sich selbst an. Haken entfernen löscht es dort sofort.

UPDATES

SPT AUTH sucht beim Start auf GitHub nach einer neuen Version für dein SPT und zeigt Version, Größe und Änderungen. In den
Einstellungen kannst du das ausschalten oder mit "Jetzt prüfen" selbst suchen. Geladen wird erst nach "Jetzt aktualisieren".
- Installiert wird nur, was mit dem Schlüssel von SPT AUTH signiert ist. Das Spiel muss beendet sein, den Server des
  Launchers beendet SPT AUTH selbst, danach startet der Launcher neu.
- Ein Update ersetzt nur Dateien von SPT AUTH. Profile, Passwörter, Einstellungen und andere Mods bleiben.
- Liegt im selben SPT-Ordner auch der Mod Authenticator, bleiben die Server-Mods unverändert. Sie gehören dann zum
  Server-Paket und werden mit diesem aktualisiert (Linux-Server: sudo sptauth update).
- Die bisherigen Dateien liegen danach in SptAuth-update/backup im Spielordner (die letzten 3 Stände).
- Bricht ein Update ab, stellt SPT AUTH die alte Version selbst wieder her, spätestens beim nächsten Start.
GitHub sieht bei der Suche deine IP-Adresse sowie Name und Version des Programms.

MOD-UPDATES (FORGE)

"Mods", "Auf Updates prüfen" vergleicht deine installierten Mods mit der Forge (sp-mod.com). SPT AUTH installiert dabei
nichts, ein Klick auf den Status öffnet die Seite des Mods.
- Ab dem ersten Klick prüft SPT AUTH beim Öffnen und danach einmal am Tag selbst. Gibt es Updates, steht ihre Anzahl oben
  neben "Mods". Ausschalten: Haken bei "Einmal am Tag prüfen" entfernen. Ohne diesen Klick fragt es nie.
- Von selbst prüft es nur bei "Lokal". Auf einem fremden Server bestimmt dessen Besitzer die Versionen, deshalb fehlt
  dort auch die Anzahl.
- Server-Teil und Plugin eines Mods werden einzeln verglichen. Hat der Autor die Nummer nur in einem Teil erhöht,
  zeigt der andere weiter "Update", obwohl der Mod aktuell ist.
- "Nicht prüfbar" und "Nicht auf der Forge" heißen nicht, dass der Mod aktuell ist.
Die Forge sieht bei der Prüfung Kennungen und Versionen deiner Mods, die SPT-Version, deine IP-Adresse sowie Name und
Version des Programms.

DEINSTALLATION

Haken "Passwort merken" entfernen, Launcher und Spiel beenden, dann in SPT_Runtime SPT.Auth.Launcher.Linux, logo.png,
den Ordner avatars, alle Dateien mit "SptAuth." oder "SptAuth-" am Anfang und user/mods/SptAuth.Server löschen,
im Spielordner SptAuth-update.

======================================== ENGLISH ========================================

This package is for players. To run an SPT server on Linux without a screen take "SPT AUTH for Linux".

REQUIREMENTS

- Linux x86_64 with a desktop (X11, or Wayland with XWayland), fontconfig and ICU.
- SPT 5.0 or SPT 4.1 (4.1.7 or later), prepared and started once with the SPT launcher (SPT.Launcher.Linux).
- umu-launcher (command umu-run) from the package manager of your distribution.
- Only if the server runs on the same PC: ASP.NET Core Runtime 10.
- Only for "Remember password": secret-tool (package libsecret, on Debian and Ubuntu libsecret-tools) and a keyring
  such as GNOME Keyring or KWallet.

INSTALLATION

1. Extract the archive into the SPT folder, the one that contains EscapeFromTarkov.exe.
2. In SPT_Runtime run ./SPT.Auth.Launcher.Linux
   If the execute permission is missing: chmod +x SPT.Auth.Launcher.Linux

GAME START

SPT AUTH takes the Wine prefix, Proton and launch options from the SPT launcher. You can change them in the settings
under "Game start (Proton)". With nothing set the launcher uses ~/.local/share/spt-auth/prefix and the newest
GE-Proton, which umu-run downloads itself. The first start of a new prefix takes a few minutes.
If the game does not start, SptAuth-game.log next to the launcher holds the reason.

JOINING WITH AN INVITATION

Paste the line from the server owner (it starts with SPTAUTH1:)
into "Add server". Address, certificate and code are then filled in. Accept only invitations that come directly from
the owner; they work once and expire.

REMEMBER PASSWORD

With the box in the sign-in window ticked, your server password is kept in the keyring of your desktop and the
launcher signs in by itself. Unticking the box deletes it there at once.

UPDATES

At startup SPT AUTH looks on GitHub for a new version for your SPT and shows version, size and changes. In the settings you
can switch that off or look yourself with "Check now". It downloads only after "Update now".
- Only files signed with the key of SPT AUTH are installed. The game must be closed; SPT AUTH stops the server of the
  launcher by itself and then the launcher restarts.
- An update replaces only files of SPT AUTH. Profiles, passwords, settings and other mods stay.
- If the mod Authenticator is in the same SPT folder, the server mods stay as they are. They then belong to the package for
  servers and are updated with it (Linux server: sudo sptauth update).
- The previous files are then in SptAuth-update/backup in the game folder (the last 3 states).
- If an update is cut off, SPT AUTH restores the old version by itself, at the next start at the latest.
For the check GitHub sees your IP address and the name and version of the program.

MOD UPDATES (FORGE)

"Mods", "Check for updates" compares your installed mods with the Forge (sp-mod.com). SPT AUTH installs nothing, a click
on the status opens the page of the mod.
- From the first click on, SPT AUTH checks by itself when it opens and then once a day. If there are updates, their number
  is shown at the top next to "Mods". To switch it off, untick "Check once a day". Without that click it never asks.
- It checks by itself only with "Local". On the server of somebody else its owner decides about the versions, so the
  number is not shown there.
- Server part and plugin of a mod are compared one by one. If the author raised the number in one part only,
  the other one keeps showing "Update" although the mod is current.
- "Not checkable" and "Not on the Forge" do not mean that the mod is current.
For the check the Forge sees ids and versions of your mods, the SPT version, your IP address and the name and version of
the program.

UNINSTALL

Untick "Remember password", close the launcher and the game, then delete in SPT_Runtime SPT.Auth.Launcher.Linux,
logo.png, the folder avatars, all files whose names start with "SptAuth." or "SptAuth-", and user/mods/SptAuth.Server; in the game folder
SptAuth-update.

==================================== LINKS / LICENSE ====================================

Original SPT Echo: https://github.com/ahav4ik/spt-echo-launcher
SPT Live-style Launcher (ZHSsh): https://github.com/ZhsSHBear/spt-live-launcher.
MIT License: LICENSE-SPT-AUTH.txt, bundled libraries: LICENSE-SPT-AUTH-ThirdParty.txt
