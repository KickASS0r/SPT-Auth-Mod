# SPT AUTH Host

Startet `SPT.Server.exe` im Fensterdesign von SPT AUTH: Live-Konsole mit Farben, Filter und Suche, Start, Beenden mit Speichern, Neustart, Befehlszeile, Liste der installierten Mods wie im Launcher (Server und Client, mit Version und Suche), Button „SIC“ öffnet die Webkonsole des Servers im Browser, Spieler-Ansicht mit Nachricht, Profilverlauf und Kontoaktionen, Infobereich und Start mit Windows, geplanter täglicher Neustart, Desktop-Meldung bei Absturz, RAM/CPU, Update-Hinweis, Headless-Clients für Fika, Komplettsicherung mit Wiederherstellen, Mod-Diagnose, Suche nach Mod-Updates auf der Forge und Diagnosepaket. English: [README.en.md](README.en.md).

![SPT AUTH Host](showcase/host-01-console.png)

Bauen: `./build.ps1 -SptRuntime D:\Games\SPT-5.0\SPT_Runtime` (oder `-Spt 4.1` mit einem 4.1-`SPT_Runtime`).

```text
INSTALLATION

1. Den Server beenden.
2. Den Ordner SPT_Runtime aus dem Archiv in den SPT-Ordner entpacken (den Ordner, der SPT_Runtime enthält)
   und mit dem vorhandenen SPT_Runtime zusammenführen.
3. In SPT_Runtime die Datei SPT.Auth.Host.exe starten.

Das Archiv nicht direkt in SPT_Runtime entpacken.

VORAUSSETZUNGEN

- Windows x64 und .NET 10 x64 Runtime, mindestens 10.0.16 (ältere haben bekannte Sicherheitslücken).
- SPT 5.0: SPT.Auth.Host-<Version>.zip. SPT 4.1 ab 4.1.7: SPT.Auth.Host-<Version>-SPT4.1.zip.
- Der mitgelieferte Server-Mod user/mods/SptAuth.Server liest die Befehle und beendet den Server
  sauber. Ohne ihn gibt es keine Befehle, und der Server lässt sich nur erzwungen beenden.
  Er ersetzt einen älteren SptAuth.Server aus SPT AUTH 1.1.0; der Launcher arbeitet mit beiden.
- Der mitgelieferte Server-Mod user/mods/Authenticator bringt Passwortschutz, Konten und Profilverlauf
  (siehe PASSWORTSCHUTZ). Ein vorhandener Authenticator wird aktualisiert, Konten, Passwörter,
  Einstellungen und Profilverlauf bleiben erhalten.

PASSWORTSCHUTZ (Authenticator)

Ohne Schutz kennt SPT keine Passwörter: Jeder, der den Server erreicht, kann jedes Profil spielen.
- Beim ersten Öffnen fragt der Host "Passwortschutz einschalten?". Empfohlen, sobald andere mitspielen.
  Ist der Authenticator schon eingerichtet, fragt er nicht und lässt die Einstellung, wie sie ist.
- Später in den Einstellungen im Reiter "Sicherheit" umschalten; gilt ab dem nächsten Serverstart.
- Mit Schutz brauchen alle Spieler den Launcher SPT AUTH. Der offizielle SPT-Launcher kann sich nicht anmelden.
  Vorhandene Profile bekommen einmalige Einrichtungscodes in user/mods/Authenticator/data/setup-codes.txt;
  damit setzt jeder Spieler sein erstes Passwort.
- Ohne Schutz verhält sich der Server wie ohne den Mod, nur Profilverlauf und die Sperre geheimer
  Serverdateien laufen weiter.
- Nach dem Umschalten bei jedem Headless-Client einmal "Einrichten" klicken.
- Startest du den Server ohne den Host und ohne Antwort, ist der Schutz an.
Alle Einstellungen: user/mods/Authenticator/README.md.

BEFEHLE

  help                    alle Befehle
  status                  Version, Laufzeit, Profile, aktiv, im Raid (Raid nur 5.0)
  players                 Profile mit Level, Seite und Zustand
  save                    alle Profile speichern
  stop                    speichern, dann Server beenden (schlägt das Speichern fehl, läuft er weiter)
  msg <profil|all> <text> Systemnachricht ins Postfach
  spt <profil> <befehl>   SPT-Commando-Befehl für einen Spieler, z. B. spt Alice give <tpl> 10
                          (spt help listet sie; die Antwort steht im Chat des Spielers bei "Commando")

Profilverlauf (Authenticator, auch ohne Passwortschutz):
  history <profil> [all]  gespeicherte Kopien eines Profils (neueste 15, "all" alle)
  snapshot <profil|all>   sofort eine Kopie speichern
  rollback <profil> <nr>  Kopie zurückspielen (Spieler offline; der aktuelle Stand wird vorher gesichert)

Profile mitnehmen (Authenticator, Hochladen nur mit Passwortschutz):
  uploads                 wartende Profil-Uploads und Schalter zeigen
  uploads on|off          Funktion ganz ein- oder ausschalten (Herunterladen und Hochladen)
  uploads approval on|off Uploads brauchen deine Freigabe (Standard an)
  approveupload <profil> <#nummer>  Upload freigeben, rejectupload <profil> <#nummer> ablehnen;
                          die Nummer steht in uploads
  importprofile <datei>   Profildatei vom Server-PC übernehmen, auch von neuen Spielern

Konten (Authenticator, nur mit Passwortschutz):
  accounts                Konten mit Passwort, Sperre und Sitzungen
  setupcode <profil>      neuer einmaliger Einrichtungscode (nur im Fenster, nicht im Log)
  logout <profil>         alle Sitzungen eines Kontos beenden
  forceoffline <profil>   letzter Ausweg: Sitzungen beenden und sofort als offline werten (laufender Raid geht verloren)
  block / unblock <profil> Konto sperren (beendet Sitzungen) / entsperren

Einladungen und Sicherheit (Authenticator, Einladungen nur mit Passwortschutz):
  invite <adresse> [notiz] neue einmalige Einladung (nur im Fenster, nicht im Log);
                          --profile <profil> für ein vorhandenes Profil, --hours N Gültigkeit,
                          --nopin ohne Fingerabdruck des Zertifikats
  invites                 Einladungen zeigen, revokeinvite <#nummer> widerruft eine
  requireinvite on|off    neue Spieler brauchen eine Einladung
  security                Sicherheitsmeldungen
  authstatus              Schutz, Registrierung und Zustand des SIC-Zugangs

Dienst-Tokens, z. B. für Fika-Headless (Authenticator, nur mit Passwortschutz):
  servicetoken <profil> <ip[,ip]> [name]  neues Dienst-Token (nur im Fenster, nicht im Log);
                          ersetzt ein älteres Token desselben Profils mit gleichem Namen
  servicetokens           Dienst-Tokens ohne Tokenwert
  revoketokens <profil>   alle Dienst-Tokens eines Profils widerrufen

Ein Profil wird über Profil-ID, PMC-Name oder Kontoname gefunden.
Die Befehle gehen auch im normalen Konsolenfenster des Servers.

HINWEISE

- Einstellungen in SptAuthHost.json, Server-Log in SptAuthHost-server.log (neben der exe).
- Pro Ordner läuft ein Host. Einen Server, den ein anderes Programm gestartet hat, zeigt der Host nur an.
- Schließen bei laufendem Server: Mit "Schließen des Fensters lässt den Server im Infobereich weiterlaufen"
  (Standard) verschwindet nur das Fenster, der Server läuft weiter; das Symbol im Infobereich öffnet es
  wieder, sein Menü hat Starten, Beenden, SIC und "Beenden (Server speichern und beenden)".
  Ohne diese Einstellung fragt der Host nach und beendet den Server mit Speichern.

SPIELER

"Spieler" (bei laufendem Server) zeigt alle Profile mit Level und Zustand (online, im Raid, offline). Online ist, wer den
Launcher offen hat oder spielt. Nach dem Schließen des Launchers steht dort nach wenigen Sekunden "offline",
nach einem Absturz des Launchers nach 90 Sekunden, nach einem Absturz des Spiels nach 5 Minuten.
Für den gewählten Spieler: Systemnachricht senden, mit Passwortschutz auch Konto
(neuer Einrichtungscode, Sitzungen beenden, Sperren/Entsperren) und Profilverlauf (jetzt sichern,
auf eine Kopie zurücksetzen, nur solange der Spieler offline ist). Alles mit Rückfrage.
Hat ein Spieler sein Profil hochgeladen, meldet sich der Host, und hier stehen "Freigeben" und "Ablehnen".
"Profil importieren…" übernimmt eine Profildatei von diesem PC. Ein- und ausschalten: SIC, Authenticator, "Profil-Uploads".
Fehlen deinem Server Mods, die der Spieler zu Hause hat (ab 1.13.0), zeigt die SIC sie unter "Profil-Uploads" mit Link zur Forge.
Wählst du dort "Installieren und Server neu starten", lädt der Server die Mods, der Host warnt die Spieler eine Minute vorher und
startet den Server damit neu (unter SPT 5.0 erst nach einem laufenden Raid). Startet er nicht richtig, nimmt der Host die Mods wieder heraus und startet ohne sie.
Ein Einrichtungscode erscheint einmal in einem eigenen Fenster und steht in keinem Log.

EINLADUNGEN UND SICHERHEITSMELDUNGEN (ab 1.11.0)

"Spieler" zeigt oben "Zugang und Meldungen":
- "Einladen…" erstellt eine Zeile Text für einen neuen Spieler. Er fügt sie im Launcher SPT AUTH (ab 1.11.0) bei
  "Server hinzufügen" ein und muss weder Adresse noch Zertifikat prüfen. Wähle die Adresse, unter der er
  deinen Server erreicht. Schick den Text nur ihm direkt: Wer ihn hat, kann ihn einlösen, einmal und bis zum
  Ablaufdatum. Offene Einladungen lassen sich widerrufen.
- "Nur mit Einladung": Bei neuen Installationen ist das an. Nach einem Update bleibt die Registrierung offen, bis
  du dich entscheidest. Der Server-PC selbst braucht nie eine Einladung. Vorsicht mit Tunneln wie playit oder ngrok
  auf dem Server-PC: Damit können alle Besucher wie der Server-PC aussehen, siehe Anleitung des Authenticators.
- Meldungen: Sperren nach Fehlversuchen, neue Konten, "Passwort vergessen", neu gesetzte Passwörter und Anmeldungen
  von einer neuen Adresse. Der Host zeigt sie unten rechts, ein Zähler am Knopf "Spieler" nennt die neuen. Was
  passiert ist, während der Host aus war, holt er beim nächsten Serverstart nach.
- Hat die Web-Konsole (SIC) noch ihr Startpasswort, gilt es nur auf dem Server-PC. "SIC öffnen", dort anmelden und das
  Passwort ändern, dann gilt der Zugang ohne Neustart auch von anderen Rechnern.

LEISTUNGSMONITOR

Ein Klick auf den Zustand oben links („Läuft ›“) fährt links neben der Konsole den Leistungsmonitor aus,
ein zweiter klappt ihn wieder ein. Der Host merkt sich das.
- Server: PID, Laufzeit, CPU und RAM mit Verlauf der letzten 5 Minuten und Spitzenwerten seit dem Start.
  Die Maus auf der Kurve zeigt den Wert zu einem Zeitpunkt.
- Laufende Headless-Clients: RAM und CPU je Client.
- Dieser PC: CPU, RAM und freier Platz auf dem Laufwerk des Servers.
- Geplant: nächster täglicher Neustart und nächste tägliche Sicherung.
CPU-Werte sind der Anteil an der ganzen CPU des PCs (alle Kerne = 100 %).

EINSTELLUNGEN (Zahnrad)

- Desktop-Meldung bei Absturz oder Neustart: kleines Fenster unten rechts, auch wenn der Host im
  Infobereich liegt. Die Statuszeile zeigt dazu RAM und CPU des Servers.
- Mit Windows starten: Eintrag unter HKCU\Software\Microsoft\Windows\CurrentVersion\Run; der Host
  startet dann im Infobereich und startet den Server. Abschalten entfernt den Eintrag wieder.
- Täglich neu starten um HH:MM: X Minuten vorher und 1 Minute vorher bekommen alle Spieler eine
  Nachricht (englisch), dann speichert und startet der Host den Server neu. Läuft ein Raid (nur 5.0
  erkennbar), wartet er 5 Minuten, höchstens 6-mal.
- Zertifikat für die SIC: Der Browser warnt beim ersten Öffnen, weil der Server sein Zertifikat selbst
  ausstellt. Bis 1.10.1 konnte der Host es unter Windows als vertrauenswürdig eintragen. Das gibt es seit
  1.10.2 nicht mehr, weil Windows damit allem vertraut, was mit user\certs\server.key signiert ist. Hast du
  es früher benutzt, zeigt der Host "Vertrauen entfernen". Bitte einmal anklicken.
- Updates: "Jetzt prüfen" vergleicht Host, Launcher und Gift Code Lock mit den Releases
  auf GitHub. Beim Öffnen und danach einmal am Tag sucht der Host von selbst; das schaltest du im Reiter "Updates" aus.
  Findet er etwas, steht es auch am Symbol im Infobereich und in dessen Menü, bis es installiert ist.
  Host und Launcher installiert "Jetzt aktualisieren" selbst, wenn Server, Spiel und Launcher beendet sind. Vorher prüft der
  Host die Signatur von SPT AUTH. Profile, Konten, Einstellungen und andere Mods bleiben. Die bisherigen Dateien
  liegen danach in SptAuth-update/backup im Spielordner (die letzten 3 Stände). Jeder Stand enthält nur
  die Dateien, die das Update ersetzt hat. Zurück: Programme und Server beenden und den Inhalt der Unterordner
  über den Spielordner kopieren, vom neuesten bis zum gewünschten der Reihe nach.
- "Mods" zeigt die installierten Mods wie im Launcher: Server (SPT_Runtime\user\mods) und Client
  (BepInEx\plugins im Spielordner), mit Version und Suche. Mod-Updates und Diagnose stehen weiter unten.
- "SIC" öffnet die Webkonsole des laufenden Servers im Browser (Adresse aus http.json, bei Fika aus fika.jsonc).

MOD-UPDATES (FORGE)

"Mods", "Auf Updates prüfen" vergleicht die installierten Server- und Client-Mods mit der Forge (sp-mod.com).
- Updates und blockierte Updates stehen danach oben. "Blockiert" heißt, dass ein anderer Mod noch nicht dazu passt
  oder ein nötiger Mod nicht in der richtigen Version da ist.
- Server-Teil und Plugin eines Mods werden einzeln verglichen. Hat der Autor die Nummer nur in einem Teil erhöht,
  zeigt der andere weiter "Update", obwohl der Mod aktuell ist.
- "Nicht für dieses SPT": Die Forge führt deine Version nicht für dein SPT. Gibt es dort eine passende, steht sie im
  Hinweis, wenn du mit der Maus auf den Status zeigst.
- "Nicht prüfbar" oder "Nicht auf der Forge": Die Forge kennt den Mod oder seine Version nicht. Das heißt nicht,
  dass er aktuell ist.
- Ein Klick auf den Status öffnet die Seite des Mods. Der Host lädt und installiert keine Mods.
- Ab dem ersten Klick prüft der Host beim Öffnen und danach einmal am Tag selbst. Gibt es Updates, steht ihre Anzahl
  am Knopf "Mods". Ausschalten: Haken bei "Einmal am Tag prüfen" entfernen. Ohne diesen Klick fragt er nie.
- Vor einem Update die Hinweise des Mods lesen und eine Sicherung anlegen. Mitspieler brauchen eventuell dieselbe Version.

SICHERUNGEN

"Sicherungen" (oben in der Titelleiste) packt Profile, Server-Mods samt ihren Daten (Konten, Profilverlauf)
und Einstellungen (SPT_Data\configs, Host, Launcher) in eine ZIP und prüft sie danach Datei für Datei.
- "Jetzt sichern" geht auch bei laufendem Server, er speichert vorher. "Jeden Tag um HH:MM" macht das von
  selbst, solange der Host läuft; eine verpasste Sicherung holt er beim nächsten Öffnen nach. "behalten" gilt
  nur für diese täglichen Sicherungen, von Hand erstellte löscht der Host nie.
- Ordner: Standard ist SptAuth-Backups im SPT-Ordner. Besser ist ein anderes Laufwerk.
- "Client-Mods mitsichern" nimmt BepInEx\plugins, patchers und config dazu (die Größe steht dahinter).
- "Wiederherstellen..." fragt, welche Teile zurück sollen, und ersetzt sie vollständig. Der Server wird dafür
  beendet, der jetzige Stand vorher gesichert. Geht etwas schief, bleibt der alte Stand. Zu den Server-Mods
  gehören Konten und Passwörter, sie gelten dann wieder wie am Tag der Sicherung. SPT AUTH selbst
  (Authenticator, SptAuth.Server) bleibt in der installierten Version. Hast du die tägliche Mod-Suche
  ausgeschaltet, bleibt sie aus.
- Nicht enthalten: Spieldateien, Anmeldungen der Web-Konsole (user\credentials), Zertifikate (user\certs),
  Logs, Caches und leere Ordner.
- Die ZIP enthält Kontodaten und die Schlüssel der Mods: nicht weitergeben.

MOD-DIAGNOSE

"Mods", Reiter "Diagnose" zeigt, welche Mods beim letzten Start nicht geladen wurden, warum und in welchem
Ordner sie liegen: Server-Mods, Client-Mods dieses PCs und jeder Headless-Ordner. Hat ein Server-Mod
Probleme, steht nach dem Start ein Warnzeichen mit der Anzahl am Button "Mods".
- Passt ein einziger Server-Mod nicht (falsche SPT-Version, fehlender anderer Mod), schaltet SPT ALLE
  Server-Mods ab, auch den Passwortschutz. War der Schutz an, beendet der Host den Server dann sofort,
  sonst könnte jeder jedes Profil öffnen. War er aus, läuft der Server weiter und der Host warnt: Jetzt nicht
  spielen, Gegenstände fehlender Mods können Profile beschädigen.
- Bricht ein Mod den Serverstart ab, beendet der Host den hängenden Server und nennt den Mod.
- "Diagnosepaket..." erstellt SptAuth-support_<Datum>.zip in SPT_Runtime: Logs, Versionen und Mod-Listen für
  jemanden, der dir hilft. Tokens, Einrichtungscodes, Schlüssel, Profil-IDs, Spielernamen und Netzwerkadressen
  werden entfernt. Der Host verschickt nichts. Sieh die ZIP durch, bevor du sie weitergibst.

MOD-ABGLEICH (ersetzt NarcoNet, braucht SPT AUTH ab 1.2.0 bei den Spielern)

Der Server verteilt die Client-Mods aus seinem Spielordner (BepInEx\plugins und BepInEx\patchers neben
SPT_Runtime). SPT AUTH gleicht vor jedem Spielstart ab und zeigt Dateien, Größe, Tempo und Fortschritt.
- "Mod-Abgleich" (Button oben): Mods verteilen an/aus, "Pflicht für Spieler" (ohne Abgleich kein Start),
  "Dateien entfernen, die der Server nicht hat" (beim Spieler mit Rückfrage und Sicherung). In der Liste
  je Mod ein Haken für Spieler und für Headless. "Nie verteilt" nimmt Muster (eins je Zeile, * und **),
  diese Dateien fasst der Abgleich auch beim Client nie an. Speichern gilt ab dem nächsten Abgleich.
- Gleicht ein Client ab, zeigt der Host das unten rechts von selbst an (Spieler, Datei, Fortschritt, Tempo).
- Mit Passwortschutz bekommen nur angemeldete Spieler Dateien, ohne ihn nur Clients mit einem
  vorhandenen Profil. Verteilt wird nie etwas aus SPT_Runtime, user, BepInEx\core oder dem SPT-Core (BepInEx\plugins\spt bzw. sptushonka), und es wird nie
  etwas hochgeladen.
- Die Regeln stehen in user\mods\SptAuth.Server\sync.json. Beim ersten Start übernimmt der Server die
  Ausschlüsse aus einer vorhandenen NarcoNet-config.yaml.
- "Paths" in der sync.json kann nur Ordner in BepInEx\plugins, BepInEx\patchers und BepInEx\config nennen. Andere
  Ordner werden nicht abgeglichen; Host und Serverkonsole warnen dann.
- Umstieg von NarcoNet: SPT AUTH einspielen und den Server einmal starten, solange NarcoNet noch da ist
  (dann übernimmt er dessen Ausschlüsse). Danach Server beenden, user\mods\NarcoNet-Server und den
  NarcoNet-Ordner unter BepInEx\plugins aus dem Spielordner entfernen. Der nächste Abgleich entfernt NarcoNet dann auch bei den
  Spielern (mit Sicherung) und in den Headless-Ordnern.

HEADLESS-CLIENTS (SPT 4.1 und 5.0 mit Fika)

Der Button "Headless" erscheint, wenn user\mods\fika-server vorhanden ist. Für jedes Fika-Headless-Profil
gibt es eine Karte mit Zustand (Aus, Vorbereitung, Spiel lädt, Bereit, Im Raid mit Spielerzahl, Läuft
woanders), RAM und CPU sowie Starten, Beenden, Neu starten, Log.
- Ein Headless braucht einen eigenen Spielordner, ohne Grafik-Mods wie Amands's Graphics.
  "Neuer Ordner" legt ihn an: Vorlage ist der Ordner dieses Clients, sonst der eines anderen Clients, sonst
  dein normaler Spielordner. Der bleibt dabei unverändert. Programmdateien, BepInEx und Einstellungen werden
  kopiert, die großen Spieldaten sind Hardlinks (kein zusätzlicher Platz; auf einem anderen Laufwerk wird
  alles kopiert). Dateien, die SPT patcht, sind immer eigene Kopien. Profile, Zugangsdaten, Logs und
  Server-Einstellungen kommen nicht mit. Danach richtet der Host den Client ein, es fehlt nur noch "Starten".
- Fehlen FikaHeadlessManager.exe oder Fika.Headless.dll, lädt der Host sie von den offiziellen Fika-Releases
  auf GitHub, passend zur installierten Fika-Version und mit Prüfsumme. Die Rückfrage nennt die Dateien vorher.
- Liegt Fika.Headless.dll in deinem normalen Spielordner, kann dein eigenes Spiel als Headless starten. Der
  Host weist darauf hin und verschiebt die Datei auf Wunsch.
- "Ordner wählen..." nimmt einen vorhandenen Headless-Ordner; bei einem leeren Ordner bietet der Host an, dort
  eine Kopie anzulegen. Vor jedem Start gleicht er die Mods des Ordners ab (Profil Headless, siehe
  Mod-Abgleich). Nach einem Spiel-Update die Kopie löschen und neu anlegen.
- Der allererste Start eines neuen Ordners unter SPT 5.0 dauert einige Minuten.
- "Einrichten": erzeugt mit Passwortschutz ein Dienst-Token nur für 127.0.0.1 und schreibt es mit der
  Serveradresse in HeadlessConfig.json des Ordners. Das Token steht nur in dieser Datei. Ohne Passwortschutz
  schreibt der Host die Profil-ID hinein.
- "Headless-Profil hinzufügen" lässt Fika ein weiteres Profil anlegen und setzt headless.profiles.amount
  in fika.jsonc mindestens auf die Zahl der Profile.
- Start: Der Host lässt FikaHeadlessManager.exe --prepare den Spielordner patchen und die Bundles laden
  und startet dann das Spiel selbst (ohne Grafik). "Mit dem Server starten" (je Profil abschaltbar) startet
  die Headless, sobald der Server bereit ist; beim Beenden des Servers beendet der Host sie mit.
  "Neu starten, wenn ein Client endet" startet einen beendeten Headless nach 5 Sekunden neu (endet er
  mehr als 3-mal kurz nach dem Start, gibt der Host auf). Fika beendet einen Headless selbst nach
  "Fika startet einen Client neu nach N Raids" (restartAfterAmountOfRaids, gilt nach Server-Neustart).
- Beenden eines Headless mit Spielern im Raid fragt nach.
- "Umbenennen" gibt einem Headless-Profil einen Namen wie "SPT-Server #1" (Alias in fika.jsonc,
  headless.profiles.aliases). Fika zeigt ihn den Spielern bei der Auswahl des Headless-Hosts; er gilt nach
  einem Server-Neustart. Leer lassen = wieder "headless_...".
- "Löschen" entfernt ein Headless-Profil nach Rückfrage: Der Host beendet den Client, startet den Server neu,
  legt das Profil in den Backup-Ordner (Unterordner headless) und verringert headless.profiles.amount, damit
  Fika es nicht neu anlegt. Der Spielordner bleibt liegen.

WIE VIELE HEADLESS AUF EINEM PC?
Fika setzt keine Grenze, RAM und CPU tun es. Gemessen im Leerlauf (nur SPT und Fika): etwa 2,7 GB RAM je
Headless. Im Raid mit vielen Mods und Bots grob 6 bis 10 GB je Headless (Schätzung). Faustregel: auf dem
Rechner, auf dem du auch spielst, 1; auf einem eigenen Server mit 32 GB 2 bis 3. Die Statuszeile zeigt
Zahl und RAM aller Headless.
Hinweis: Das Spiel schreibt die Notifier-Adresse samt Token in sein eigenes Logs\...notifications.log im
Spielordner. Das Dienst-Token gilt nur vom eigenen PC aus.

INTERNETZUGRIFFE

SPT AUTH Host und die beiden Server-Mods sammeln keine Daten und haben keine Telemetrie.
Nach außen verbindet sich nur der Host, und zwar nur mit GitHub und der Forge:
- Update-Suche: beim Öffnen und danach einmal am Tag (ab Werk an, abschaltbar) und nach Klick auf "Jetzt prüfen" (api.github.com, dazu die
  Signatur der neuen Version von github.com). Das Update selbst lädt er erst nach "Jetzt aktualisieren"
  (github.com und dessen Download-Server).
- Headless: Fehlt bei "Neuer Ordner" oder "Einrichten" eine Fika-Datei, fragt der Host die Fika-Releases ab
  und lädt sie erst nach deiner Bestätigung (api.github.com, github.com und dessen Download-Server).
- Mod-Updates: erst nach dem ersten Klick auf "Auf Updates prüfen", ab dann beim Öffnen und einmal am Tag
  (abschaltbar, sp-mod.com). Die Forge sieht dabei die Kennungen und Versionen deiner Mods und die SPT-Version.
GitHub und die Forge sehen dabei deine IP-Adresse sowie Name und Version des Programms.
Der Mod-Abgleich gibt Dateien nur an Clients aus, die sich an deinem Server anmelden.

DEINSTALLATION

1. In den Einstellungen "Mit Windows starten" (Reiter "Allgemein") ausschalten und beim Zertifikat (Reiter
   "Sicherheit") "Vertrauen entfernen" wählen, falls der Host das anbietet. Beides liegt außerhalb des
   SPT-Ordners.
2. Server, Headless-Clients und Host beenden (auch im Infobereich).
3. In SPT_Runtime löschen: SPT.Auth.Host.exe und alle Dateien, die mit "SptAuthHost"
   oder "SptAuth-support" beginnen.
4. Den Ordner user/mods/Authenticator löschen. Damit verschwinden auch Konten, Passwörter und Profilverlauf;
   danach kann sich der offizielle SPT-Launcher wieder anmelden.
5. Den Ordner user/mods/SptAuth.Server löschen (samt den Regeln für den Mod-Abgleich), aber nicht, wenn du
   den Launcher SPT AUTH weiter nutzt.
6. Im SPT-Ordner löschen: README-Host.txt, die Dateien LICENSE-SPT-AUTH*.txt und, falls vorhanden, den Ordner
   SptAuth-update (Dateien vor den letzten Updates). Den Ordner SptAuth-Backups (oder deinen eigenen Sicherungsordner) nur, wenn du die Sicherungen nicht mehr brauchst.
Profile bleiben erhalten. Selbst angelegte Headless-Ordner löschst du von Hand.
```

## Lizenz und Herkunft

MIT. Der Host nutzt Design, Logo und Mod-Erkennung des Launchers SPT AUTH, eines Forks von [SPT Echo (ahav4ik)](https://github.com/ahav4ik/spt-echo-launcher), basierend auf dem [SPT Live-style Launcher (ZHSsh)](https://github.com/ZhsSHBear/spt-live-launcher.). Lizenztext: [LICENSE](../Auth%20Launcher/LICENSE), Bibliotheken: [THIRD-PARTY-NOTICES.txt](../Auth%20Launcher/THIRD-PARTY-NOTICES.txt). Beide liegen im Paket.
