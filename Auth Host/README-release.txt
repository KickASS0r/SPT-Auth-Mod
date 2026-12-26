SPT AUTH Host {VERSION}

Startet den SPT-Server im Fenster von SPT AUTH, mit Live-Konsole und Befehlen.
Runs the SPT server in the SPT AUTH window, with a live console and commands.

======================================== DEUTSCH ========================================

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

======================================== ENGLISH ========================================

INSTALLATION

1. Stop the server.
2. Extract the SPT_Runtime folder from the archive into the SPT folder (the one that contains SPT_Runtime)
   and merge it with the existing SPT_Runtime.
3. Open SPT_Runtime and run SPT.Auth.Host.exe.

Do not extract the archive directly into SPT_Runtime.

REQUIREMENTS

- Windows x64 and the .NET 10 x64 runtime, 10.0.16 or later (older ones have known security holes).
- SPT 5.0: SPT.Auth.Host-<Version>.zip. SPT 4.1 from 4.1.7: SPT.Auth.Host-<Version>-SPT4.1.zip.
- The included server mod user/mods/SptAuth.Server reads the commands and stops the server cleanly.
  Without it there are no commands, and the server can only be ended by force.
  It replaces an older SptAuth.Server from SPT AUTH 1.1.0; the launcher works with both.
- The included server mod user/mods/Authenticator provides password protection, accounts and profile history
  (see PASSWORD PROTECTION). An existing Authenticator is updated; accounts, passwords, settings and
  profile history are kept.

PASSWORD PROTECTION (Authenticator)

Without it SPT knows no passwords: everyone who reaches the server can play any profile.
- When you first open the host, it asks "Switch on password protection?". Recommended as soon as others play too.
  If the Authenticator is already set up, the host does not ask and leaves the setting as it is.
- Change it later in the settings on the "Security" tab; it applies from the next server start.
- With protection all players need the SPT AUTH launcher. The official SPT launcher cannot sign in.
  Existing profiles get one-time setup codes in user/mods/Authenticator/data/setup-codes.txt; each player
  uses one to set the first password.
- Without protection the server behaves as without the mod; only the profile history and the block on
  secret server files keep working.
- After switching, click "Set up" once for every headless client.
- If you start the server without the host and without an answer, the protection is on.
All settings: user/mods/Authenticator/README.en.md.

COMMANDS

  help                    list all commands
  status                  version, uptime, profiles, active, in raid (raid on 5.0 only)
  players                 profiles with level, side and state
  save                    save all profiles
  stop                    save, then stop the server (if the save fails, it keeps running)
  msg <profile|all> <text> system message to the mailbox
  spt <profile> <command> SPT commando command for a player, e.g. spt Alice give <tpl> 10
                          ("spt help" lists them; the reply is in the player's chat with "Commando")

Profile history (Authenticator, also without password protection):
  history <profile> [all] stored copies of a profile (newest 15, "all" lists every copy)
  snapshot <profile|all>  store a copy now
  rollback <profile> <n>  put a copy back (player offline; the current state is stored first)

Taking profiles along (Authenticator, uploads only with password protection):
  uploads                 show waiting profile uploads and the switches
  uploads on|off          switch the whole function on or off (download and upload)
  uploads approval on|off uploads need your approval (default on)
  approveupload <profile> <#number>  approve an upload, rejectupload <profile> <#number> refuses it;
                          uploads shows the number
  importprofile <file>    take a profile file from the server PC, also of new players

Accounts (Authenticator, only with password protection):
  accounts                accounts with password, block and sessions
  setupcode <profile>     new one-time setup code (only in the window, not in the log)
  logout <profile>        end all sessions of an account
  forceoffline <profile>  last resort: end the sessions and treat the player as offline at once (a running raid is lost)
  block / unblock <profile> block an account (ends its sessions) / unblock it

Invitations and security (Authenticator, invitations only with password protection):
  invite <address> [note] new one-time invitation (only in the window, not in the log);
                          --profile <profile> for an existing profile, --hours N validity,
                          --nopin without the certificate fingerprint
  invites                 list invitations, revokeinvite <#number> revokes one
  requireinvite on|off    new players need an invitation
  security                security notices
  authstatus              protection, registration and state of the SIC account

Service tokens, e.g. for a Fika headless client (Authenticator, only with password protection):
  servicetoken <profile> <ip[,ip]> [name]  new service token (only in the window, not in the log);
                          replaces an older token of the same profile with the same name
  servicetokens           service tokens without the token value
  revoketokens <profile>  revoke all service tokens of a profile

A profile is found by profile id, PMC nickname or account name.
The commands also work in the server's normal console window.

NOTES

- Settings in SptAuthHost.json, server log in SptAuthHost-server.log (next to the exe).
- One host per folder. A server started by another program is only shown, not controlled.
- Closing while the server runs: with "Closing the window keeps the server running in the notification area"
  (default) only the window goes away and the server keeps running; the notification icon opens it again,
  its menu has Start, Stop, SIC and "Exit (save and stop server)".
  Without that setting the host asks first and stops the server with a save.

PLAYERS

"Players" (while the server runs) lists all profiles with level and state (online, in raid, offline). A player is online
with the launcher open or while playing. After closing the launcher the view says "offline" within seconds, after a
crash of the launcher after 90 seconds, after a crash of the game after 5 minutes.
For the selected player: send a system message; with password protection also the account
(new setup code, end sessions, block/unblock) and the profile history (store a copy now, roll back to a
copy, only while the player is offline). Every action asks first.
When a player has uploaded a profile, the host tells you, and "Approve" and "Refuse" appear here.
"Import profile…" takes a profile file from this PC. Switching it on or off: SIC, Authenticator, "Profile uploads".
If your server lacks mods the player has at home (from 1.13.0), the SIC lists them under "Profile uploads" with a link to the Forge.
If you choose "Install and restart the server" there, the server loads the mods, the host warns players one minute before and
restarts the server with them (under SPT 5.0 after a running raid). If it does not start properly, the host takes the mods out again and starts without them.
A setup code appears once in its own window and is not written to any log.

INVITATIONS AND SECURITY NOTICES (from 1.11.0)

"Players" has "Access and notices" at the top:
- "Invite…" creates one line of text for a new player. The player pastes it into "Add server" in the SPT AUTH
  launcher (1.11.0 or later) and has to check neither address nor certificate. Pick the address the player uses to
  reach your server. Send the text only to that player: whoever has it can redeem it, once and until it expires.
  Open invitations can be revoked.
- "Invitation only": on for new installations. After an update registration stays open until you decide. The server PC
  itself never needs an invitation. Be careful with tunnels such as playit or ngrok on the server PC: every visitor may
  look like the server PC then, see the guide of the Authenticator.
- Notices: lockouts after failed attempts, new accounts, "Forgot password", newly set passwords and sign-ins from a new
  address. The host shows them at the bottom right, a counter on the "Players" button tells how many are new. What
  happened while the host was closed is made up for at the next server start.
- While the web console (SIC) still has its starting password, that works on the server PC only. Click "Open SIC",
  sign in there and change it; the account then works from other machines too, without a restart.

PERFORMANCE MONITOR

A click on the state at the top left ("Running ›") slides out the performance monitor at the left of the
console, a second click hides it again. The host remembers it.
- Server: PID, uptime, CPU and RAM with the last 5 minutes as a graph and the peaks since the start.
  The mouse on a graph shows the value at that moment.
- Running headless clients: RAM and CPU per client.
- This PC: CPU, RAM and free space on the server's drive.
- Scheduled: next daily restart and next daily backup.
CPU values are the share of the whole CPU of the PC (all cores = 100 %).

SETTINGS (gear)

- Desktop message on crash or restart: a small window at the bottom right, also while the host is in the
  notification area. The status line also shows the server's RAM and CPU.
- Start with Windows: a value under HKCU\Software\Microsoft\Windows\CurrentVersion\Run; the host then
  starts in the notification area and starts the server. Switching it off removes the value.
- Restart daily at HH:MM: X minutes and 1 minute before, all players get a message (English), then the host
  saves and restarts the server. While a raid runs (detectable on 5.0 only) it waits 5 minutes, at most 6 times.
- Certificate for the SIC: the browser warns on first use because the server issues its own certificate.
  Up to 1.10.1 the host could add it to the certificates Windows trusts. 1.10.2 dropped that, because Windows
  then trusts everything signed with user\certs\server.key. If you used it before, the host shows
  "Remove trust". Please click it once.
- Updates: "Check now" compares host, launcher and Gift Code Lock with the releases on GitHub;
  the host also looks by itself when it opens and then once a day, switch that off on the "Updates" tab.
  What it finds also stays on the icon in the notification area and in its menu until it is installed.
  "Update now" installs host and launcher by itself once the server, the game and the launcher are closed. The host checks the
  signature of SPT AUTH first. Profiles, accounts, settings and other mods stay. The previous files are then in
  SptAuth-update/backup in the game folder (the last 3 states). Each state holds only the files the
  update replaced. To go back: close the programs and the server, then copy the contents of the subfolders over the
  game folder, one after the other from the newest to the wanted one.
- "Mods" lists the installed mods as in the launcher: server (SPT_Runtime\user\mods) and client
  (BepInEx\plugins in the game folder), with version and search. For mod updates and the diagnosis see below.
- "SIC" opens the running server's web console in the browser (address from http.json, with Fika from fika.jsonc).

MOD UPDATES (FORGE)

"Mods", "Check for updates" compares the installed server and client mods with the Forge (sp-mod.com).
- Updates and blocked updates are at the top afterwards. "Blocked" means that another mod does not fit yet
  or that a mod it needs is not there in the right version.
- Server part and plugin of a mod are compared one by one. If the author raised the number in one part only,
  the other one keeps showing "Update" although the mod is current.
- "Not for this SPT": the Forge does not list your version for your SPT. If there is one that fits, the hint shows it
  when you point at the status with the mouse.
- "Not checkable" or "Not on the Forge": the Forge does not know the mod or its version. This does not mean
  that it is current.
- A click on the status opens the page of the mod. The host does not download or install mods.
- From the first click on, the host checks by itself when it opens and then once a day. If there are updates, their
  number is shown on the "Mods" button. To switch it off, untick "Check once a day". Without that click it never asks.
- Before an update read the notes of the mod and make a backup. Players may need the same version.

BACKUPS

"Backups" (in the title bar) packs profiles, server mods with their data (accounts, profile history) and
settings (SPT_Data\configs, host, launcher) into one ZIP and then checks it file by file.
- "Back up now" also works while the server is running, it saves first. "Every day at HH:MM" does it on its own
  while the host is running; a missed backup is made up for the next time it opens. "keep" only applies to
  these daily backups, the host never deletes the ones you made by hand.
- Folder: the default is SptAuth-Backups in the SPT folder. Another drive is better.
- "Include client mods" adds BepInEx\plugins, patchers and config (the size is shown next to it).
- "Restore..." asks which parts to bring back and replaces them completely. The server is stopped for this and
  the current state is backed up first. If something goes wrong the old state stays. Accounts and passwords
  belong to the server mods, they are then the ones of the day of the backup. SPT AUTH itself
  (Authenticator, SptAuth.Server) keeps its installed version. If you switched off the daily check for mod
  updates, it stays off.
- Not included: game files, sign-ins of the web console (user\credentials), certificates (user\certs), logs,
  caches and empty folders.
- The ZIP contains account data and keys of the mods: do not pass it on.

MOD DIAGNOSIS

"Mods", tab "Diagnosis" shows which mods did not load at the last start, why, and which folder they are in:
server mods, client mods of this PC and every headless folder. If a server mod has problems, the "Mods" button
shows a warning sign with the number after the start.
- If a single server mod does not fit (wrong SPT version, another mod missing), SPT switches ALL server mods
  off, including the password protection. If the protection was on, the host then stops the server at once,
  otherwise everyone could open any profile. If it was off, the server keeps running and the host warns you:
  do not play now, items of missing mods can damage profiles.
- If a mod aborts the server start, the host ends the hanging server and names the mod.
- "Support package..." creates SptAuth-support_<date>.zip in SPT_Runtime: logs, versions and mod lists for
  someone who helps you. Tokens, setup codes, keys, profile ids, player names and network addresses are
  removed. The host sends nothing. Look through the ZIP before you pass it on.

MOD SYNC (replaces NarcoNet, players need SPT AUTH 1.2.0 or later)

The server hands out the client mods of its own game folder (BepInEx\plugins and BepInEx\patchers next to
SPT_Runtime). SPT AUTH syncs before every game start and shows files, size, speed and progress.
- "Mod sync" (button at the top): hand out mods on/off, "Required for players" (no start without sync),
  "Remove files the server does not have" (players are asked first, files go to a backup). The list has a
  tick per mod for players and for headless. "Never handed out" takes patterns (one per line, * and **);
  the sync never touches these files on clients either. Saving applies from the next sync on.
- When a client syncs, the host shows it at the bottom right on its own (player, file, progress, speed).
- With password protection only signed-in players get files, without it only clients with an existing
  profile. Nothing from SPT_Runtime, user, BepInEx\core or the SPT core (BepInEx\plugins\spt or sptushonka) is ever handed out, and nothing is uploaded.
- The rules are in user\mods\SptAuth.Server\sync.json. On first start the server takes over the
  exclusions of an existing NarcoNet config.yaml.
- "Paths" in sync.json can only name folders in BepInEx\plugins, BepInEx\patchers and BepInEx\config. Other folders
  are not synced; the host and the server console then show a warning.
- Switching from NarcoNet: install SPT AUTH and start the server once while NarcoNet is still there (it then
  takes over NarcoNet's exclusions). Then stop the server and remove user\mods\NarcoNet-Server and the
  NarcoNet folder under BepInEx\plugins from the game folder. The next sync then removes NarcoNet from players (with backup) and
  from the headless folders.

HEADLESS CLIENTS (SPT 4.1 and 5.0 with Fika)

The "Headless" button appears when user\mods\fika-server exists. Every Fika headless profile gets a card
with its state (off, preparing, game loading, ready, in raid with player count, running elsewhere), RAM and
CPU, and Start, Stop, Restart, Log.
- A headless needs its own game folder, without graphics mods such as Amands's Graphics. "New folder" creates
  it: the template is this client's folder, otherwise another client's, otherwise your normal game folder,
  which stays unchanged. Program files, BepInEx and settings are copied, the large game data are hard links
  (no extra space; on another drive everything is copied). Files that SPT patches are always separate copies.
  Profiles, credentials, logs and server settings are not taken over. The host then sets the client up, so
  only "Start" is left.
- If FikaHeadlessManager.exe or Fika.Headless.dll is missing, the host downloads it from the official Fika
  releases on GitHub, matching the installed Fika version and verified by checksum. The dialog names the
  files first.
- If Fika.Headless.dll is in your normal game folder, your own game can start as a headless. The host points
  this out and moves the file if you want.
- "Choose folder..." takes an existing headless folder; for an empty folder the host offers to put a copy
  there. Before every start it syncs the folder's mods (profile headless, see Mod sync). After a game update
  delete the copy and create it again.
- The very first start of a new folder on SPT 5.0 takes a few minutes.
- "Set up": with password protection creates a service token valid only from 127.0.0.1 and writes it
  with the server address into HeadlessConfig.json of the folder. The token is only in that file. Without
  password protection the host writes the profile id instead.
- "Add headless profile" lets Fika create another profile and raises headless.profiles.amount in
  fika.jsonc to at least the number of profiles.
- Start: the host lets FikaHeadlessManager.exe --prepare patch the game folder and download the bundles,
  then starts the game itself (no graphics). "Start with the server" (per profile) starts the headless
  clients once the server is ready; stopping the server stops them too. "Restart when a client ends"
  restarts an ended headless after 5 seconds (if it ends more than 3 times shortly after starting, the host
  gives up). Fika itself ends a headless after "Fika restarts a client after N raids"
  (restartAfterAmountOfRaids, applies after a server restart).
- Stopping a headless with players in its raid asks first.
- "Rename" gives a headless profile a name such as "SPT-Server #1" (alias in fika.jsonc,
  headless.profiles.aliases). Fika shows it to players when they pick a headless host; it applies after a
  server restart. Leave it empty to go back to "headless_...".
- "Delete" removes a headless profile after asking: the host stops the client, restarts the server, moves the
  profile to the backup folder (subfolder headless) and lowers headless.profiles.amount so that Fika does not
  create it again. The game folder stays.

HOW MANY HEADLESS CLIENTS ON ONE PC?
Fika sets no limit, RAM and CPU do. Measured idle (SPT and Fika only): about 2.7 GB RAM per headless.
In a raid with many mods and bots roughly 6 to 10 GB per headless (estimate). Rule of thumb: 1 on the PC
you also play on; 2 to 3 on a dedicated server with 32 GB. The status line shows count and RAM of all.
Note: the game writes the notifier address including the token into its own Logs\...notifications.log in
the game folder. The service token only works from the same PC.

NETWORK ACCESS

SPT AUTH Host and both server mods collect no data and have no telemetry. Only the host connects
to the outside, and only to GitHub and the Forge:
- Update check: when the host opens and then once a day (on by default, can be switched off) and after a click on "Check now" (api.github.com, plus
  the signature of the new version from github.com). The update itself is downloaded only after "Update now"
  (github.com and its download servers).
- Headless: if a Fika file is missing for "New folder" or "Set up", the host looks up the Fika releases and
  downloads it only after you confirm (api.github.com, github.com and its download servers).
- Mod updates: only after the first click on "Check for updates", from then on when the host opens and once a day
  (can be switched off, sp-mod.com). The Forge then sees the ids and versions of your mods and the SPT version.
GitHub and the Forge then see your IP address and the name and version of the program.
Mod sync hands out files only to clients that sign in to your server.

UNINSTALL

1. In the settings switch off "Start with Windows" ("General" tab) and choose "Remove trust" for the
   certificate ("Security" tab), if the host offers it. Both are stored outside the SPT folder.
2. Close the server, the headless clients and the host (also in the notification area).
3. In SPT_Runtime delete SPT.Auth.Host.exe and all files whose names start with "SptAuthHost" or
   "SptAuth-support".
4. Delete the folder user/mods/Authenticator. This also removes accounts, passwords and the profile history;
   the official SPT launcher can sign in again afterwards.
5. Delete the folder user/mods/SptAuth.Server (including the mod sync rules), but not if you keep using the
   SPT AUTH launcher.
6. In the SPT folder delete README-Host.txt, the files LICENSE-SPT-AUTH*.txt and, if present, the folder
   SptAuth-update (files from before the last updates). Delete the folder
   SptAuth-Backups (or your own backup folder) only if you no longer need the backups.
Profiles are kept. Headless folders you created have to be deleted by hand.

SPT AUTH is a fork. Please do not report its bugs to the original projects.

==================================== LINKS / LICENSE ====================================

SPT AUTH Host ist ein eigenes Programm, nutzt aber Design, Logo und Mod-Erkennung des Launchers SPT AUTH,
eines Forks von SPT Echo (ahav4ik), basierend auf dem SPT Live-style Launcher (ZHSsh).
SPT AUTH Host is a separate program, but uses the design, logo and mod detection of the SPT AUTH launcher,
a fork of SPT Echo (ahav4ik), based on the SPT Live-style Launcher (ZHSsh).

Original SPT Echo:
https://github.com/ahav4ik/spt-echo-launcher

SPT Live-style Launcher (ZHSsh):
https://github.com/ZhsSHBear/spt-live-launcher.

MIT License, original copyright notice preserved: LICENSE-SPT-AUTH.txt
Bundled libraries: LICENSE-SPT-AUTH-ThirdParty.txt
