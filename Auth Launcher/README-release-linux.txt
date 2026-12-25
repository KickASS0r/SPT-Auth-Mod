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

DEINSTALLATION

Haken "Passwort merken" entfernen, Launcher und Spiel beenden, dann in SPT_Runtime SPT.Auth.Launcher.Linux, logo.png,
den Ordner avatars, alle Dateien mit "SptAuth." oder "SptAuth-" am Anfang und user/mods/SptAuth.Server löschen.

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

UNINSTALL

Untick "Remember password", close the launcher and the game, then delete in SPT_Runtime SPT.Auth.Launcher.Linux,
logo.png, the folder avatars, all files whose names start with "SptAuth." or "SptAuth-", and user/mods/SptAuth.Server.

==================================== LINKS / LICENSE ====================================

Original SPT Echo: https://github.com/ahav4ik/spt-echo-launcher
SPT Live-style Launcher (ZHSsh): https://github.com/ZhsSHBear/spt-live-launcher.
MIT License: LICENSE-SPT-AUTH.txt, bundled libraries: LICENSE-SPT-AUTH-ThirdParty.txt
