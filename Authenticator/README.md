# Authenticator für SPT 5.0 und 4.1

English version: [README.en.md](README.en.md)

Server-Mod, der SPT eine echte Passwort-Anmeldung gibt. Ohne Passwort kein Zugriff auf ein Profil, auch nicht für Händler, Flohmarkt, Inventar oder Raids.

![Konten in der Webkonsole](showcase/authenticator-01-accounts.jpg)

## Was der Mod tut
- **Anmeldung mit Passwort.** Passwörter werden nur als Argon2id-Hash gespeichert, in einer SQLite-Datenbank im Mod-Ordner.
- **Sitzungstoken statt Profil-ID.**
  - Nach der Anmeldung bekommt der Launcher ein zufälliges Token (96 Bit). Das Spiel schickt es als `PHPSESSID`.
  - Eine bloße Profil-ID wird immer abgewiesen. Ein Token gilt nur von der IP, mit der man sich angemeldet hat.
  - Ein Token läuft nach 4 Stunden ohne Aktivität ab, spätestens nach 24 Stunden.
- **Profilliste verborgen.** Ohne Anmeldung liefert der Server keine Profile, angemeldet nur das eigene.
- **Drosselung.**
  - Fehlversuche werden je IP gezählt (10) und je Benutzer (5) innerhalb von 15 Minuten. Danach ist für 15 Minuten gesperrt.
  - Anfragen ohne gültiges Token werden je IP gezählt (30).
- **Bestehende Profile** bekommen beim Serverstart einen einmaligen Einrichtungscode. Damit setzt der Besitzer sein erstes Passwort. So kann niemand ein fremdes Profil übernehmen, nur weil er zuerst da war.
- **Passwort vergessen.** Im Launcher „Passwort vergessen?“ erzeugt einen einmaligen Einrichtungscode, den nur der Server-Betreiber sieht (`setup-codes.txt` und Serverlog). Der Spieler holt sich den Code beim Betreiber und setzt damit ein neues Passwort; dabei enden alle alten Sitzungen. Das alte Passwort gilt bis dahin weiter, eine fremde Anfrage sperrt also niemanden aus. Die Antwort ist für jeden Namen gleich, Anfragen sind je IP gedrosselt (3 je 15 Minuten).
- **Einladungen** (ab 1.11.0). Neue Spieler legen ihr Profil mit einer einmaligen Einladung des Betreibers an, siehe „Einladungen“.
- **Sicherheitsmeldungen** (ab 1.11.0). SPT AUTH Host meldet Sperren, neue Konten, zurückgesetzte Passwörter und Anmeldungen von neuen Adressen.
- **Standardzugang der SIC** (ab 1.11.0). Ein Startpasswort der Web-Konsole gilt nur auf dem Server-PC, egal bei welchem Benutzer.
- **Gefährliche Aktionen** (Profil löschen, Wipe, Passwort ändern) verlangen zusätzlich das aktuelle Passwort.

## Voraussetzungen
- SPT-Server 5.0 (Mod-Bereich `~5.0.0-0`, geprüft mit `5.0.0`) oder 4.1 ab 4.1.7 (Mod-Bereich `~4.1.7`, geprüft mit `4.1.7-RELEASE` und Fika 2.4.2).
- Seit 1.7.0 gehört der Mod zum Paket von **SPT AUTH Host** (`SPT.Auth.Host-<Version>.zip` bzw. `-SPT4.1.zip`) und trägt dessen Version. Ein eigenes Paket gibt es nicht mehr.

  Eine eigene .NET-Installation ist nicht nötig, der Mod läuft im Serverprozess.
- Windows x64 (geprüft) oder Linux x64 (natives SQLite liegt bei, nicht getestet). Andere Plattformen werden nicht unterstützt.
- Für die Spieler ein Launcher mit Passwort-Anmeldung, zum Beispiel **SPT AUTH** ab 1.0.0. Der offizielle SPT-Launcher kann sich nicht anmelden.
- Für die Admin-Seite `/authenticator` die Web-Konsole (SIC) des Servers, sie ist standardmäßig an.
- Zum Bauen: .NET SDK 10 (geprüft mit 10.0.405) und eine SPT-Installation der gewünschten Linie (5.0 oder 4.1) für die Server-Bibliotheken.

## Installation
1. Server stoppen.
2. Die ZIP von SPT AUTH Host in den SPT-Ordner entpacken, also in den Ordner, der `SPT_Runtime` enthält. Danach liegt der Mod in `SPT_Runtime\user\mods\Authenticator\`. Bei einem Update bleiben `config.json` und `data\` erhalten.
3. `SPT.Auth.Host.exe` starten. Bei einer neuen Installation fragt der Host, ob der Passwortschutz an sein soll; später lässt er sich in den Einstellungen des Hosts umschalten. Danach den Server starten. Im Serverfenster steht dann `[Authenticator] Active: …` oder `Disabled` (Meldungen des Mods sind englisch). Ohne Host und ohne Antwort ist der Schutz an.
4. Für vorhandene Profile stehen die Einrichtungscodes in `user\mods\Authenticator\data\setup-codes.txt`. Codes an die Spieler verteilen, danach die Datei löschen. Ein Code gilt 72 Stunden. Abgelaufene Codes werden beim nächsten Serverstart neu erzeugt.

**Wichtig:** Mit aktivem Mod kann sich der offizielle SPT-Launcher nicht mehr anmelden. Er kennt kein Passwort. Nötig ist ein Launcher mit Passwortfeld, zum Beispiel SPT AUTH (Fork von SPT Echo).

## Einstellungen (`config.json`)
Die Datei wird beim ersten Start angelegt. `Enabled` schaltet auch SPT AUTH Host um (Einstellungen, „Passwortschutz“). Änderungen gelten nach einem Serverneustart.

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `true` | `false` schaltet den Mod komplett ab. Der Server verhält sich dann wie ohne Mod. |
| `AllowRegistration` | `true` | Neue Profile über den Launcher anlegen erlauben |
| `RequireInvitation` | `true` | Ab 1.11.0: Neue Profile nur mit Einladung. Der Server-PC selbst braucht keine. Fehlt der Eintrag in einer älteren `config.json`, bleibt die Registrierung offen, bis du umschaltest (Host, SIC oder `requireinvite on`). |
| `InvitationHours` | `72` | Ab 1.11.0: Gültigkeit neuer Einladungen (1 bis 720), beim Erstellen änderbar |
| `ProtectSicDefaultUser` | `true` | Ab 1.11.0: Mit einem Startpasswort (dem ab Werk und dem aus `http.json`) kann sich kein SIC-Benutzer von einem anderen Rechner anmelden, bis das Passwort geändert ist. Trag dein eigenes Passwort deshalb nicht auch in `http.json` ein. `http.json` bleibt unverändert. Gilt auch bei `Enabled: false`. |
| `SecurityNotices.Enabled` | `true` | Ab 1.11.0: Sicherheitsmeldungen an SPT AUTH Host bzw. ins Dienstlog unter Linux. Das Protokoll in der SIC läuft unabhängig davon weiter. |
| `SecurityNotices.NewAddress` | `true` | Ab 1.11.0: auch melden, wenn sich ein Spieler von einer neuen Adresse anmeldet. Bei wechselnden IP-Adressen kommt das öfter vor. |
| `AllowPasswordReset` | `true` | „Passwort vergessen“ erlauben (Code geht an den Betreiber) |
| `BindSessionToIp` | `true` | Token gilt nur von der Anmelde-IP |
| `SessionIdleMinutes` | `240` | Ablauf ohne Aktivität. Ein offener Launcher hält die Sitzung bis `SessionMaxHours` wach |
| `SessionMaxHours` | `24` | Höchstdauer einer Sitzung |
| `SetupCodeHours` | `72` | Gültigkeit der Einrichtungscodes |
| `MinPasswordLength` | `8` | Mindestlänge für Passwörter |
| `MaxFailedLoginsPerIp` / `MaxFailedLoginsPerUser` | `10` / `5` | Fehlversuche bis zur Sperre |
| `MaxInvalidTokensPerIp` | `30` | Anfragen ohne gültiges Token bis zur Sperre |
| `MaxRegistrationsPerIp` | `3` | Neue Profile je IP im Zeitfenster |
| `MaxPasswordResetsPerIp` | `3` | Anfragen „Passwort vergessen“ je IP im Zeitfenster |
| `FailureWindowMinutes` / `LockoutMinutes` | `15` / `15` | Zeitfenster und Sperrdauer |
| `AnonymousWebSockets` | `["/sain/websocket/"]` | Server-WebSockets anderer Mods, die ohne jede Anmeldung verbinden und offen bleiben dürfen (genauer Pfad). Standard: SAIN-Preset-Abgleich, der nur „Preset geändert“ meldet. Leere Liste = jeder Server-WebSocket braucht ein gültiges Token. Fehlt der Eintrag in einer älteren `config.json`, gilt der Standard. |
| `AnonymousRoutes` | `["/fika/presence/get", "/fika/location/raids", "/fika/client/check/version"]` | Ab 1.10.1: HTTP-Routen, die ein Tool von einer Adresse aus `AnonymousRouteAddresses` ohne Anmeldung aufrufen darf (genauer Pfad). Sie werden immer ohne Profil weitergegeben. Leere Liste = aus. Fehlt der Eintrag in einer älteren `config.json`, gilt der Standard. |
| `AnonymousRouteAddresses` | `["127.0.0.1", "::1"]` | Ab 1.10.1: feste Adressen, für die `AnonymousRoutes` gilt. Standard: nur dieser Rechner. |
| `BlockSecretFileDownloads` | `true` | Ab 0.8.0: Anfragen, deren Pfad oder Parameter auf geheime Serverdateien zeigt (`user/mods/Authenticator/data`, `user/credentials`, `user/certs`, `fika.jsonc`, `fika-server/assets/scripts`, `HeadlessConfig.json`), bekommen 403 und eine Warnung im Log. Gilt auch bei `Enabled: false`. |
| `ProfileHistory.Enabled` | `true` | Profilverlauf (ab 0.5.0): Kopien jedes Profils in `data/profile-history.db`. Läuft auch bei `Enabled: false`. |
| `ProfileHistory.KeepLast` | `50` | So viele neueste Kopien je Profil bleiben (5 bis 1000) |
| `ProfileHistory.KeepDailyDays` | `30` | Dazu die letzte Kopie jedes Tages für so viele Tage (0 = keine) |
| `ProfileHistory.ScanSeconds` | `10` | Wie oft der Mod nach geänderten Profildateien sieht |
| `ProfileHistory.ActiveBlockMinutes` | `3` | Zurücksetzen gesperrt, solange der Spieler in so vielen Minuten aktiv war. Nach normalem Beenden des Spiels schon nach 5 Sekunden frei |
| `ProfileUpload.Enabled` | `true` | Profil mitnehmen (ab 1.10.0). `false` schaltet die Funktion ganz aus: kein Herunterladen, kein Hochladen, nichts wird übernommen |
| `ProfileUpload.RequireApproval` | `true` | Jeder Upload wartet auf die Freigabe des Serverbesitzers. `false`: Er wird von selbst übernommen, sobald der Spieler offline ist |
| `ProfileUpload.MaxMegabytes` | `25` | Größte angenommene Profildatei (1 bis 28) |
| `AllowModInstall` | `true` | Ab 1.13.0: Fehlende Mods lassen sich in der SIC von der Forge installieren, siehe „Fehlende Mods installieren“. `false`: nur Links |

Eine kaputte `config.json` schaltet den Schutz **nicht** ab. Der Mod meldet dann einen Fehler und arbeitet mit den Standardwerten weiter.

## Verwaltung in der SIC (`/authenticator`)
Der Mod hängt eine eigene Seite in die SIC-Webkonsole des Servers ein (Link auf der SIC-Startseite unter „Mods“). Sie ist nur für SIC-Benutzer mit Admin-Recht offen.
- **Übersicht:** Mod an/aus, Anzahl Konten (mit Passwort, wartend, gesperrt), aktive Sitzungen, ob Registrierung und „Passwort vergessen“ an sind.
- **Konten:** Status, Passwort gesetzt seit, offener Einrichtungscode, letzte Anmeldung, Zahl der Sitzungen. Aktionen:
  - *Einrichtungscode*: erzeugt einen neuen Einmal-Code (z. B. für ein vergessenes Passwort). Er wird nur dieses eine Mal auf der Seite angezeigt und nirgends im Klartext gespeichert oder geloggt. Das bisherige Passwort gilt, bis der Code benutzt wird.
  - *Sitzungen beenden*: meldet das Profil überall ab, ein laufendes Spiel verliert die Verbindung.
  - *Offline erzwingen* (nur sichtbar, wenn der Spieler als online oder im Raid gilt): letzter Ausweg, wenn ein Spieler sicher weg ist und trotzdem online bleibt. Nach einer Warnung enden alle Sitzungen, und Zurücksetzen sowie freigegebene Uploads sind sofort möglich. Ein laufender Raid und alles noch nicht Gespeicherte gehen verloren. Dienst-Tokens bleiben gültig: Ein noch laufender Headless-Client gilt mit seiner nächsten Anfrage wieder als online. In der Konsole: `forceoffline <profil>`.
  - *Sperren / Entsperren*: Ein gesperrtes Konto kann sich nicht anmelden, keinen Code einlösen und kein „Passwort vergessen“ auslösen; laufende Sitzungen enden sofort.
- **Sitzungen:** Profil, Adresse, Anmeldezeit, letzte Anfrage. Tokens werden nie angezeigt.
- **Einladungen** (ab 1.11.0): erstellen, auflisten, widerrufen und festlegen, ob neue Spieler eine brauchen.
- **Dienst-Tokens** (ab 0.3.0): feste Tokens für Clients ohne Spieler, zum Beispiel einen Fika-Headless-Client. Konto, Name und erlaubte IP-Adressen wählen (1 bis 8, Pflicht). Das Token wird nur einmal angezeigt und nur als Hash gespeichert. Es hat kein Zeitlimit, gilt aber nur von den angegebenen Adressen und nur für Spielanfragen und WebSockets, nie für die Konto-Schnittstelle (Anmeldung, Passwort, Wipe, Löschen). Eingesetzt wird es dort, wo der Client seine Session-ID erwartet (`-token=`, Cookie `PHPSESSID`). *Widerrufen* beendet es sofort, Sperren des Kontos widerruft alle seine Dienst-Tokens.
- **Profilverlauf** (ab 0.5.0): Der Mod speichert eine Kopie, sobald sich eine Profildatei ändert (nur wenn der Inhalt neu ist, komprimiert mit Brotli, etwa 8 KB statt 60 KB). Reiter wählen, Profil auswählen: Liste mit Zeit, Anlass (vom Server gespeichert, von Hand gesichert, vor einem Zurücksetzen), Level, Gegenständen und Rubeln. *Jetzt sichern* legt sofort eine Kopie an. *Zurücksetzen* spielt eine Kopie zurück, nach Bestätigung: Der Mod sichert vorher den aktuellen Stand (Anlass „vor einem Zurücksetzen“, damit lässt sich jedes Zurücksetzen rückgängig machen), schreibt die Datei und lädt das Profil im Server neu. Gesperrt, solange der Spieler online oder im Raid ist. Aufbewahrung: die neuesten `KeepLast` Kopien und die letzte Kopie jedes Tages für `KeepDailyDays` Tage.
- **Profil-Uploads** (ab 1.10.0): siehe „Profil mitnehmen“.
- **Protokoll:** die neuesten 150 Ereignisse (Anmeldungen, Fehlversuche, Sperren, Admin-Aktionen mit dem SIC-Benutzer). Passwörter, Codes und Tokens stehen nie darin.

Die Seite ist so gut geschützt wie die SIC selbst. Ab Werk lässt die SIC Besucher vom eigenen Rechner ohne Passwort herein (`http.json`: `webAuthenticationConfig.requireCredentialsOnLocalhost: false`). Von anderen Rechnern braucht es eine SIC-Anmeldung mit Admin-Recht. Vor jedem Zugriff von außen den Standardzugang der SIC ändern. Ab 1.11.0 lässt der Mod diesen Zugang mit Startpasswort nur auf dem Server-PC zu; öffne die SIC dort und ändere das Passwort, danach gilt er ohne Neustart wieder wie in `http.json` eingestellt.

Mit SPT AUTH Host bzw. dem Server-Mod `SptAuth.Server` ab 1.3.0 gibt es den Profilverlauf auch als Konsolenbefehle: `history <profil> [all]`, `snapshot <profil|all>`, `rollback <profil> <kopie>`.

Ab 0.6.0 auch die Kontoaktionen der SIC-Seite als Konsolenbefehle: `accounts` (Konten mit Passwort, Sperre, Sitzungen), `setupcode <profil>` (neuer Einrichtungscode; die Antwortzeile beginnt mit `@secret`, SPT AUTH Host zeigt ihn nur im Fenster und schreibt ihn nicht ins Log, das Serverlog vermerkt nur, dass ein Code erzeugt wurde), `logout <profil>`, `block <profil>`, `unblock <profil>`. Protokoll mit „Console: server console“. `accounts --json` und `history <profil> --json` liefern eine maschinenlesbare Zeile für die Spieler-Ansicht von SPT AUTH Host.

Ab 0.7.0 Dienst-Tokens über die Konsole: `servicetoken <profil> <ip[,ip]> [name] [--json]` (neues Token, Antwortzeile mit `@secret`, nie im Serverlog; ein älteres Token desselben Profils mit gleichem Namen wird widerrufen), `servicetokens [--json]` (Liste ohne Tokenwert), `revoketokens <profil>`. SPT AUTH Host 1.3.0 richtet damit Fika-Headless-Clients per Klick ein (Token nur für 127.0.0.1, Name „SPT AUTH Host“, direkt in `HeadlessConfig.json`).

Ab 1.11.0 Einladungen und Meldungen: `invite <adresse> [--profile <profil>] [--hours N] [--nopin] [notiz]` (Antwortzeile mit `@secret`, nie im Log), `invites`, `revokeinvite <#nummer>`, `requireinvite <on|off>`, `security [--since <nummer>]` (Sicherheitsmeldungen aus dem Protokoll), `authstatus` (Schutz, Registrierung, Zustand des SIC-Zugangs). `invite`, `invites`, `security` und `authstatus` kennen `--json`.

Texte: Englisch, Deutsch, wenn der Server auf Deutsch läuft.

## Einladungen (ab 1.11.0)
Eine Einladung ist eine Zeile Text, die mit `SPTAUTH1:` beginnt. Sie enthält Servername, Adresse, Fingerabdruck des Serverzertifikats, einen einmaligen Code und das Ablaufdatum. Der Spieler fügt sie im Launcher SPT AUTH (ab 1.11.0) bei „Server hinzufügen“ ein. Danach muss er weder die Adresse tippen noch das Zertifikat vergleichen.

- **Erstellen:** in SPT AUTH Host unter „Spieler“, „Einladen…“, in der SIC im Reiter „Einladungen“ oder mit `invite`. Als Adresse die angeben, unter der der Spieler deinen Server erreicht, zum Beispiel die im VPN.
- **Vorhandenes Profil:** `invite <adresse> --profile <profil>` verpackt einen neuen Einrichtungscode als Einladung. Der Spieler setzt damit sein Passwort, ein älterer Einrichtungscode gilt nicht mehr. So eine Einladung steht nicht in der Liste und lässt sich nicht mit `revokeinvite` widerrufen; ein neuer Einrichtungscode ersetzt sie.
- **Wer eine braucht:** Neue Installationen verlangen für jedes neue Profil eine Einladung. Nach einem Update von einer älteren Version bleibt die Registrierung offen, bis du umschaltest. Vorhandene Spieler melden sich an wie bisher.
- **Direkt verschicken:** Wer den Text hat, kann die Einladung einlösen. Schick ihn nur dem Spieler selbst, nicht in einen öffentlichen Kanal. Er wird nur einmal angezeigt und ist nicht gespeichert.
- **Eigener Reverse-Proxy mit eigenem Zertifikat:** Einladung ohne Fingerabdruck erstellen (Haken im Host entfernen oder `--nopin`), sonst bricht der Launcher ab.
- **Proxy oder TCP-Tunnel** (zum Beispiel playit oder ngrok): Leitet so ein Programm auf dem Server-PC die Verbindungen ohne Header wie `X-Forwarded-For` weiter, sehen alle Besucher aus wie der Server-PC selbst. Dann greift die Einladungspflicht nicht, ebenso wenig jede andere Regel für den Server-PC. Auch die SIC steht dann ohne Passwort offen: Setze dort zuerst ein eigenes Passwort und danach in `http.json` `requireCredentialsOnLocalhost` auf `true`. Beides ist nötig, denn das Startpasswort gilt für solche Besucher weiter. Nimm stattdessen ein VPN wie WireGuard, oder setze `AllowRegistration` auf `false` und übernimm neue Spieler mit `importprofile`.
- **Ältere Launcher** können sich an einem Server mit Einladungspflicht anmelden, aber kein neues Profil anlegen.
- **Rückschritt auf 1.10.3 oder älter:** Diese Versionen kennen die Einladungspflicht nicht, die Registrierung ist dann wieder offen.

## Profil mitnehmen (ab 1.10.0)
Spieler laden im Launcher SPT AUTH ihr Profil herunter, spielen auf dem eigenen Server weiter und laden es wieder hoch. Das geht nur für das eigene, angemeldete Profil.

- **Freigabe:** Ein Upload wartet in der SIC unter „Profil-Uploads“ (und in SPT AUTH Host unter „Spieler“), mit Level, Gegenständen und Rubeln vorher und nachher. Freigegeben wird das Profil ersetzt, sobald der Spieler das Spiel geschlossen hat (nach einem Absturz erst nach `ActiveBlockMinutes`).
- **Schalter:** In der SIC oder per Konsole lässt sich die Freigabe abschalten (`uploads approval off`) oder die ganze Funktion (`uploads off`). Ausgeschaltet kann niemand herunterladen oder hochladen, und der Launcher bietet es nicht an. Wartende Uploads bleiben liegen.
- **Kein Zusammenführen:** Der Upload ersetzt den Stand auf dem Server. Spielt der Spieler zwischen Freigabe (oder Upload bei abgeschalteter Freigabe) und Übernahme auf dem Server weiter, wartet der Upload auf eine neue Entscheidung.
- **Rückgängig:** Der Stand davor liegt im Profilverlauf. Ist der Profilverlauf aus, werden keine Uploads angenommen.
- **Geprüft wird:** Profil-ID, Konto und Benutzername, gleiche SPT-Linie, doppelte Namen, ob der Server die Datei laden kann. Gegenstände, die der Server nicht kennt, werden in der SIC und im Serverlog gemeldet, halten einen Upload bei abgeschalteter Freigabe aber nicht auf.
- **Nicht erkennbar:** ob ein Spieler sein Profil auf dem eigenen PC bearbeitet hat.
- **Konsole:** `uploads [on|off] [approval on|off]`, `approveupload <profil> <#nummer>`, `rejectupload <profil> <#nummer>` (die Nummer steht in `uploads`; so trifft die Entscheidung genau den Upload, den du angesehen hast), `importprofile <datei>`. `importprofile` übernimmt eine Profildatei vom Server-PC, auch die eines neuen Spielers; danach mit `setupcode <profil>` einen Einrichtungscode ausgeben.
- **Mehrere Server:** Jeder Server braucht das Profil mit derselben ID. Beim ersten Mal holt es der Besitzer des zweiten Servers mit `importprofile` herein, danach kann der Spieler dort selbst hochladen. Abgeglichen wird nichts von allein, es gilt der zuletzt hochgeladene Stand.

## Fehlende Mods installieren (ab 1.13.0)
Lädt ein Spieler sein Profil hoch, schickt der Launcher (ab 1.13.0) eine Liste der Mods mit, die er zu Hause hat. Fehlen davon welche auf dem Server, steht in der SIC unter „Profil-Uploads“ der Knopf „Fehlende Mods (3)…“, mit Links zu den Mod-Seiten auf der Forge (sp-mod.com).

- **Reihenfolge:** Zuerst kommen Mods, in deren Dateien Gegenstände aus dem Profil vorkommen, die der Server nicht kennt. Vorausgewählt ist nichts. Das ist ein Hinweis, kein Beweis, und nicht jeder unbekannte Gegenstand lässt sich einem Mod zuordnen.
- **Installieren:** Mods wählen, „Auswahl prüfen…“, dann „Installieren und Server neu starten“. Geladen wird erst nach dieser Zustimmung, und zwar die neueste geprüfte Version für dein SPT, samt den Mods, die dafür nötig sind. Verlangt ein Mod einen anderen in einer bestimmten Version, wird diese genommen. Ist ein nötiger Mod schon in einer anderen Version da, bleibt er, und die Seite nennt ihn.
- **SIC-Passwort:** Vor dem Installieren fragt die Seite nach Benutzer und Passwort eines SIC-Administrators, auch auf dem Server-PC. Das Startpasswort zählt nicht. Hast du Zugänge seit dem Serverstart geändert, starte den Server zuerst neu. Wer am Server-PC ohne Anmeldung in die SIC kommt, kann dort aber selbst ein Passwort setzen; ganz zu ist das erst mit `requireCredentialsOnLocalhost: true` in `http.json`.
- **Neustart:** Der Server speichert und startet von selbst neu. Spieler im Spiel werden eine Minute vorher gewarnt. Unter SPT 5.0 wartet er außerdem auf einen laufenden Raid, höchstens 30 Minuten; SPT 4.1 verrät nicht, ob ein Raid läuft. Bis dahin lässt sich die Installation zurücknehmen.
- **Geht es schief,** nimmt SPT AUTH alle Mods dieser Installation wieder heraus und startet den Server ohne sie: wenn er nicht startet, SPT alle Mods abschaltet, der Passwortschutz nicht antwortet oder der Server innerhalb von 30 Sekunden danach wieder ausfällt. Der Grund steht in der SIC.
- **Vorhandenes bleibt:** Nichts wird ersetzt oder aktualisiert. Gibt es schon einen Ordner mit dem Namen, bringt das Paket Dateien außerhalb der Mod-Ordner mit oder weicht es von der Dateiliste der Forge ab, wird es abgelehnt. Dann bitte von Hand installieren.
- **Mods mit Teil für das Spiel:** Liegt das Spiel neben dem Server, kommt dieser Teil in den Ordner `BepInEx`, und der Mod-Abgleich verteilt ihn. Sonst brauchen ihn die Spieler von der Mod-Seite.
- **Voraussetzung:** Den Server hat SPT AUTH Host oder SPT AUTH für Linux ab 1.13.0 gestartet, und die SIC steht nicht für alle offen. Sonst gibt es nur die Links. Für Pakete als .7z braucht Linux `libarchive-tools`.
- **Vertrauen:** Ein Mod ist ein Programm und läuft mit allen Rechten des Servers. Die Liste kommt vom Spieler und ist nur ein Vorschlag. Installiere nur, was du selbst für vertrauenswürdig hältst. Die Forge nennt keine Prüfsumme; SPT AUTH vergleicht nur Größe und Dateiliste.
- **Was die Forge erfährt:** Öffnest du die Liste, fragt der Server dort nach den Kennungen der fehlenden Mods und nach deiner SPT-Version, ohne Spieler- oder Profildaten.
- **Ausschalten:** `"AllowModInstall": false` in der `config.json`, danach Server neu starten. Die Liste mit den Links bleibt.

## Fika (SPT 4.1)
Geprüft mit Fika-Server 2.4.1 und 2.4.2, Fika.Headless 1.5.3 und Fika Headless Manager auf SPT 4.1.6. Für normale Spieler ist nichts einzustellen:
- Alle `/fika/*`-Routen laufen wie jede Spielroute durch die Token-Prüfung. Der Fika-Client schickt in Raid-Anfragen die echte Profil-ID aus dem Spielprofil, nie das Token. Das passt ohne Übersetzung.
- Fika-WebSockets (Benachrichtigungen, Headless) melden sich mit `Authorization: Basic base64(<Token>:)` an. Der Mod prüft das Token und schreibt den Header auf die Profil-ID um. Eine bloße Profil-ID oder ein fehlender Header wird abgewiesen.
- Die Fika-Web-API (`/fika/api/*`) hat ihren eigenen API-Schlüssel (`apiKey` in `fika.jsonc`). Der Mod mischt sich dort nicht ein.
- Alle Spieler starten über SPT AUTH (Sitzungstoken). Der Raid-Verkehr zwischen den Clients (UDP) ist nicht betroffen.

**Status-Tools wie Fika Hub (ab 1.10.1):** Sie fragen Spieler, Raids und Fika-Version ohne Anmeldung ab. Vom selben Rechner geht das ohne Einstellung, denn die drei lesenden Routen stehen in `AnonymousRoutes`. Läuft das Tool auf einem anderen Rechner, dessen feste IP in `AnonymousRouteAddresses` ergänzen und den Server neu starten.
- Nur lesende Routen ohne Profilbezug eintragen. Die Antworten enthalten Spielernamen, Raids und Profil-IDs.
- Anfragen über einen Reverse-Proxy (Header `X-Forwarded-For`, `X-Real-IP` oder `Forwarded`) zählen nie als lokal. Setzt dein Proxy keinen dieser Header, sehen alle Besucher lokal aus: dann `AnonymousRoutes` leeren.
- Die Sperre nach `MaxInvalidTokensPerIp` trifft nur noch Anfragen ohne gültige Anmeldung. Wer auf demselben Rechner angemeldet ist, spielt weiter, und eine neue Anmeldung geht auch.

**Headless-Client einrichten:**
1. Fika legt Headless-Profile selbst an (`headless.profiles.amount` in `fika.jsonc`). Der Mod erkennt sie und gibt für sie **keine** Einrichtungscodes aus. Ein Headless-Profil meldet sich nie mit Passwort an.
2. In der SIC unter `/authenticator`, Reiter „Dienst-Tokens“, ein Token für das Headless-Profil anlegen. Als Adresse die IP des Rechners eintragen, auf dem der Headless-Client läuft (gleicher Rechner: `127.0.0.1`).
3. In `user\mods\fika-server\assets\scripts\<Profil-ID>\HeadlessConfig.json` (bzw. in der Kopie beim Headless-Client) bei `ProfileId` das Dienst-Token statt der Profil-ID eintragen. Der Headless-Manager startet das Spiel damit als `-token=<Dienst-Token>`.
4. Der Headless-Manager prüft den Server vorab ohne Cookie (`/fika/presence/get`, `/singleplayer/bundles`, `/files/bundle/*`). Diese drei Pfade lässt der Mod anonym durch, aber **nur** von Adressen, die auf einem Dienst-Token stehen. Sie nennen kein Profil.

Geprüft mit echtem Headless-Client: Er startet mit Dienst-Token, meldet sich bei Fika als bereit, und auf Anforderung eines Spielers legt er einen Raid an und hostet ihn. Ein Spieler ist über SPT AUTH einem solchen Raid beigetreten und hat ihn zu Ende gespielt. Im Raid-Dialog erscheint der Headless unter „HOST RAID“; dort „Use Headless Host“ anhaken, sonst hostet der eigene Client. Nicht getestet: mehrere Spieler gleichzeitig.

SPT 4.1: Der BepInEx-Vorlader `spt-prepatch` holt beim Start jedes Clients `/singleplayer/customEnumEntries` ab, noch bevor es eine Sitzung gibt. Die Route enthält keine Profildaten und ist deshalb anonym freigegeben, wie `ping` und `version`.

## Mod-Abgleich (NarcoNet und ähnliche)

Mods, die Dateien vom Server an Clients verteilen (z. B. NarcoNet), dürfen nie `SPT_Runtime/user/mods` ausliefern: Darin liegen die Datenbank des Authenticators, Einrichtungscodes und der Fika-`apiKey`. Ab 0.8.0 sperrt der Authenticator solche Downloads (`BlockSecretFileDownloads`) und warnt beim Start, wenn in `NarcoNet-Server/config.yaml` `SPT_Runtime/user/mods` verteilt wird und diese Ausschlüsse fehlen:

```yaml
exclusions:
  - SPT_Runtime/user/mods/Authenticator/data
  - SPT_Runtime/user/mods/fika-server/assets/configs/fika.jsonc
  - SPT_Runtime/user/mods/fika-server/assets/scripts
```

Wurden die Dateien schon verteilt, Einrichtungscodes neu ausgeben und einen neuen Fika-`apiKey` setzen.

## Entfernen
Server stoppen, den Ordner `user\mods\Authenticator` löschen und den Server wieder starten. Der Mod ändert keine Profile, keine Server-Einstellungen und keine Spieldateien. Danach funktionieren Server und offizieller SPT-Launcher wie vorher. Die Passwörter verschwinden mit dem Ordner, ebenso die SIC-Seite und ihr Link.

## Netzwerkzugriffe
Der Mod baut keine Verbindungen nach außen auf, sammelt keine Daten und hat keine Telemetrie. Er beantwortet nur Anfragen an deinen SPT-Server.

## Lizenz
MIT, siehe `LICENSE-SPT-AUTH.txt` im SPT-Ordner. Mitgelieferte Bibliotheken (Microsoft.Data.Sqlite, SQLitePCLRaw, SQLite): `LICENSE-SPT-AUTH-ThirdParty.txt`.

## Grenzen
- Die Verbindung zum Server ist zwar HTTPS, aber das Spiel prüft das Zertifikat nicht. Wer im selben Netz mitlesen kann, könnte ein Token abgreifen. Für Zugriff über das Internet deshalb ein VPN wie WireGuard vorschalten und den Port nicht direkt freigeben.
- Mehrere Spieler hinter derselben IP teilen sich die IP-Drosselung.
- Die SIC-Webkonsole des Servers hat ihre eigene Anmeldung. Der Mod beschränkt nur Startpasswörter auf den Server-PC (`ProtectSicDefaultUser`). Ist die Anmeldung in `http.json` ganz abgeschaltet, warnt er nur. Ein selbst gewähltes, schwaches Passwort erkennt er nicht.

## Schnittstelle für Launcher (`/authenticator/v1`, JSON)
| Methode und Pfad | Body | Antwort |
|---|---|---|
| `POST /login` | `{username, password}` | `{ok, token, username, profileId, idleMinutes, maxHours}` |
| `POST /setup` | `{username, setupCode, newPassword}` | wie Login; bei vorhandenem Passwort (Zurücksetzen) enden alle anderen Sitzungen |
| `POST /forgot` | `{username}` | immer `{ok}`; Code nur für den Betreiber |
| `POST /register` | `{username, password, edition, invitation}` | wie Login; `invitation` ist der Code aus der Einladung. Fehler `invitation_required` (Code fehlt) und `invitation_invalid` (falsch, abgelaufen, benutzt oder widerrufen) |
| `GET /session` | – | Sitzungsdaten oder 401 |
| `POST /presence` | `{open}` | Launcher ist offen (alle 30 s, Anzeige „online“) oder schließt (dann gilt auch das Spiel dieser Sitzung als beendet) |
| `GET /profile` | – | die eigene Profildatei; 403 `transfer_disabled`, wenn die Funktion aus ist |
| `GET /upload` | – | `{ok, transferEnabled, uploadEnabled, approval, maxBytes, uploadState, uploadTimeUtc, uploadNote}` |
| `POST /upload` | Profildatei | wie `GET /upload`; Zustände `pending`, `approved`, `applied`, `rejected`, `failed` |
| `POST /uploadmods` | `{mods:[{guid, name, version, items}]}` | `{ok}`; Mods des Spielers zu seinem letzten Upload, einmal und höchstens 10 Minuten danach |
| `POST /logout` | `{}` | `{ok}` |
| `POST /password` | `{currentPassword, newPassword}` | `{ok}`, beendet alle anderen Sitzungen |
| `POST /remove` | `{password}` | `{ok}` |
| `POST /wipe` | `{password, edition}` | `{ok}` |

Das Token geht als Cookie `PHPSESSID` mit. Das Spiel wird mit `-token=<Token>` gestartet. Fehler kommen als `{ok:false, error}`, bei einer Sperre mit `retryAfterSeconds` und dem Header `Retry-After`. Die Launcher-Routen `/launcher/v2/login`, `register`, `remove` und `wipe` sind bei aktivem Mod gesperrt (403). `/launcher/v2/profiles` und `profile` liefern nur das eigene Profil.

## Bauen
`build.ps1 -SptRuntime <SPT-Ordner>\SPT_Runtime` (mit `-Spt 4.1` für SPT 4.1) baut den Mod aus derselben Quelle gegen eine SPT-Installation und legt ihn unter `dist\stage` bzw. `dist\stage-SPT4.1` ab. Das Paket baut `Auth Host\build.ps1`, das dieses Skript aufruft. Die Version steht in `Auth Server\Version.props`. Unterschiede zwischen den Linien stehen im Code unter `#if SPT41`.
