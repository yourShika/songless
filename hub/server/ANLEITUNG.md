# Songless Server einrichten

Der Server hält Playlists, Ordner, Hörverlauf, Übergänge und Song-Einstellungen auf allen Geräten gleich, ohne dass der PC läuft. Songdateien speichert er nicht.

Verwaltest du deine Container mit Dockge, fang bei [Mit Dockge](#mit-dockge) an.

## 1. Vorbereiten
Du brauchst einen Linux-Rechner, der durchläuft, mit Docker und Git. Gib ihm im Router eine feste Adresse. Falls dein Benutzer nicht in der Gruppe `docker` ist, schreib vor jeden Befehl `sudo`.

```
git clone https://github.com/yourShika/songless.git
cd songless/hub/server
cp .env.example .env
nano .env                      # SONGLESS_LAN_IP eintragen
sudo install -d -o 1654 -g 1654 -m 700 backups
```
1654 ist der Benutzer im Container. Gehört ihm der Ordner nicht, gibt es keine Sicherungen.

## 2. Starten (nur zu Hause)
```
docker compose up -d --build
docker compose ps              # nach einer Minute steht dort „healthy“
```
Starte den Rechner danach einmal neu und sieh mit `docker compose ps` nach, ob der Server von selbst wieder läuft.

Diese Einrichtung ist für einen Rechner hinter deinem Router. Auf einem gemieteten Server mit öffentlicher Adresse wären die Ports für alle offen.

## 3. Konto anlegen
```
docker compose exec hub songless user add NAME --generate
```
Name: kleine Buchstaben, Ziffern, Punkt, Strich. Der Server denkt sich ein Passwort aus und zeigt es einmal. Speicher es in deinem Passwortmanager.

Willst du ein eigenes, lass `--generate` weg: mindestens 12 Zeichen, ohne Umlaute, und nichts, was man erraten kann. Wer deine Adresse kennt, darf es immer wieder versuchen.

## 4. Geräte anmelden
Öffne Songless vorher auf jedem Gerät einmal zu Hause, damit alles auf dem alten Stand ist. Nichts wird gelöscht.

1. Einstellungen › Geräte & Hub › Songless Server.
2. Als Adresse die Adresse aus `.env`, dazu Name und Passwort.
3. Songless zeigt einen Fingerabdruck. Vergleich ihn mit `docker compose exec hub songless info`. Stimmt er, melde dich an.

Lief der Hub bisher auf deinem PC, fang mit dem PC an. Er hört danach auf, selbst Hub zu sein. Lass Songless auf jedem Gerät offen, bis „Zuletzt synchronisiert“ eine Uhrzeit zeigt.

Ein Handy gleicht ab, solange Songless offen ist oder Musik spielt.

Bis hierher ist von außen nichts erreichbar. Nutz es ruhig ein paar Tage so.

## 5. Von außen erreichbar machen (Playit Premium)
1. Auf dem Server muss der Agent von Playit laufen, ein kleines Programm, das den Tunnel hält. Fehlt er noch, installier ihn nach <https://playit.gg/download/linux> und verbinde ihn mit deinem Konto.
2. Auf playit.gg einen **HTTPS-Tunnel** anlegen und eine Adresse wählen, zum Beispiel `name.playit.plus`. Als Agent den von eben nehmen.
3. Ziel des Tunnels: Adresse `SONGLESS_LAN_IP`, Port `8443`. „Proxy Protocol“ bleibt aus.
4. In `.env`: `SONGLESS_INTERNET_HOST=name.playit.plus` (ohne `https://`) und `COMPOSE_PROFILES=internet`.
5. `docker compose up -d`, dann `docker compose logs -f caddy`, bis dort „certificate obtained successfully“ steht.
6. Prüfen: `https://name.playit.plus` zeigt im Browser eine leere Seite mit Fehler 404 und ein gültiges Schloss. So soll es sein.

Klappt das Zertifikat nicht, starte nicht immer wieder neu: Nach einigen Fehlversuchen sperrt Let's Encrypt für eine Weile. Sieh erst im Protokoll nach.

Angemeldete Geräte lernen die neue Adresse beim nächsten Verbinden zu Hause von selbst. Neue Geräte kannst du auch unterwegs anmelden, dann mit dieser Adresse.

**Unterwegs wird nur synchronisiert.** Andere Geräte steuern geht zu Hause und über Tailscale. Playit verbietet das Steuern von Geräten durch den Tunnel. Erlaubt es dir der Support, setz `SONGLESS_INTERNET_CONTROL=1` und starte mit `docker compose up -d` neu.

Hast du Tailscale auf dem Server, trag seine Adresse (`tailscale ip -4`) bei `SONGLESS_TAILSCALE_IP` ein. Dann geht mit Tailscale auch unterwegs alles.

**Bevor du Premium kündigst oder den Tunnel löschst:** Die Adresse gehört Playit und kann danach an jemand anderen gehen. Deine Geräte würden sich dann bei ihm melden. Deshalb in dieser Reihenfolge:
1. In `.env` die Zeilen `SONGLESS_INTERNET_HOST` und `COMPOSE_PROFILES` leeren, dann `docker compose --profile internet down` und `docker compose up -d`.
2. Songless auf jedem Gerät einmal zu Hause öffnen. Damit vergisst es die Adresse.
3. Erst jetzt den Tunnel löschen.

Ist die Adresse schon weg, melde alle Geräte ab: `docker compose exec hub songless user logout-all NAME`.

## 6. Sicherung
Jeden Tag landet eine Datei in `backups`, die letzten 14 bleiben. Kopier ab und zu eine auf ein anderes Gerät (der Ordner gehört dem Container, deshalb mit `sudo cp`). Behandle sie wie ein Passwort: Wer sie hat, kann sich als dein Server ausgeben.

```
docker compose exec hub songless backup                                    # jetzt sichern
sudo ls backups                                                            # welche es gibt
docker compose stop hub
docker compose run --rm hub restore /backups/songless-hub-….zip            # zurückholen
docker compose start hub
```
Der Name einer Datei sagt, wann sie entstand, in UTC: im Winter eine, im Sommer zwei Stunden vor der deutschen Zeit.

Zurück kommt die Bibliothek: Playlists, Ordner, Übergänge und Song-Einstellungen sind auf allen Geräten wieder wie zum Zeitpunkt der Sicherung. Was seitdem dazukam, bleibt. Einzeln gelöschte Songs im Hörverlauf und ein geleerter Hörverlauf kommen so nicht zurück, nur aus einer Sicherung in der App.

Angemeldete und entfernte Geräte bleiben, wie sie sind, und dein Passwort auch.

**Auf einem neuen Rechner** machst du Schritt 1, dann statt Schritt 2 und 3 das hier. Mit `--all` kommt auch das Konto zurück, nicht nur die Bibliothek:
```
sudo install -o 1654 -g 1654 -m 600 songless-hub-….zip backups/             # so darf der Container sie lesen
docker compose build
docker compose stop hub                                                    # falls er dort schon lief
docker compose run --rm hub restore /backups/songless-hub-….zip --all
docker compose up -d
```
Danach meldest du jedes Gerät neu an, mit dem Passwort aus der Zeit der Sicherung.

## 7. Aktualisieren
```
git pull
docker compose pull caddy
docker compose up -d --build
docker compose restart caddy   # nur mit Zugang von außen (Schritt 5)
```
Die letzte Zeile braucht es, weil Caddy ein geändertes `Caddyfile` sonst nicht bemerkt. Hat sich am Server etwas geändert, sichert er vor dem ersten Start von selbst.

## 8. Nützlich
| | |
|---|---|
| Geräte ansehen | `docker compose exec hub songless devices` |
| Ein Gerät entfernen | `docker compose exec hub songless remove ID` |
| Fehlversuche, letzte Anmeldung, letzte Sicherung | `docker compose exec hub songless info` |
| Alle abmelden (Handy verloren) | `docker compose exec hub songless user logout-all NAME` |
| Passwort ändern | `docker compose exec hub songless user passwd NAME` |
| Nach zu vielen Fehlversuchen | `docker compose exec hub songless user unlock NAME` |
| Protokoll | `docker compose logs hub` |
| Von außen wieder zu | Schritt 5, „Bevor du Premium kündigst“, Punkt 1 und 2 |

Uhrzeiten stehen mit ihrer Zeitzone da. Der Container rechnet in UTC (`+00:00`).

Ein neues Passwort meldet niemanden ab. Ist ein Gerät weg, entferne es oder nimm „Alle abmelden“. Hat jemand damit etwas gelöscht, hol **danach** die Bibliothek aus der Sicherung zurück.

`docker compose down -v` löscht alle Daten des Servers. Ohne `-v` bleiben sie.

## Mit Dockge
Das ersetzt die Schritte 1, 2 und 7. Auf dem Server muss Git installiert sein (`git --version`), denn Docker holt den Hub selbst von GitHub. Der Server braucht im Router eine feste Adresse. Auch hier gilt: nur für einen Rechner hinter deinem Router, nicht für einen gemieteten Server mit öffentlicher Adresse.

1. In Dockge **Compose** öffnen, als Stack-Name `songless` eintragen.
2. Den Beispieltext rechts durch den ganzen Inhalt von [compose.dockge.yaml](compose.dockge.yaml) ersetzen.
3. Unter `.env` das hier einfügen und bei `SONGLESS_LAN_IP` die feste Adresse des Servers eintragen:
   ```
   SONGLESS_LAN_IP=192.168.1.10
   SONGLESS_INTERNET_HOST=
   COMPOSE_PROFILES=
   SONGLESS_TAILSCALE_IP=
   SONGLESS_INTERNET_CONTROL=0
   ```
4. Unter „Netzwerke“ nichts einschalten, dann **Deployen**. Beim ersten Mal baut Docker den Hub, das dauert ein paar Minuten.
5. Starte den Rechner danach einmal neu und sieh in Dockge nach, ob der Stack von selbst wieder läuft.

Danach geht es bei Schritt 3 weiter. In den Befehlen lässt du `docker compose exec hub` weg und gibst den Rest beim Container `hub` unter **Bash** ein, zum Beispiel `songless user add NAME --generate`.

**Von außen erreichbar** (Schritt 5): Die Werte kommen in Dockge unter `.env`, statt `docker compose up -d` klickst du **Deployen**. Das Protokoll von Caddy steht auf der Seite des Stacks unter „Terminal“. Zum Abschalten erst **Stoppen & Deaktivieren** (im Menü mit dem Pfeil), dann `SONGLESS_INTERNET_HOST` und `COMPOSE_PROFILES` leeren und **Deployen**. Mach danach mit Punkt 2 und 3 unter „Bevor du Premium kündigst“ weiter.

**Aktualisieren:** auf **Aktualisieren** klicken. Gibt es einen neueren Hub, baut Docker ihn neu. War der Stack angehalten, klick danach auf **Starten**. Zum Deployen, Starten und Aktualisieren braucht der Server Internet. Ohne Internet geht **Neustarten**, und nach einem Neustart des Rechners läuft er von selbst. Ändert sich `compose.dockge.yaml`, fügst du den neuen Inhalt selbst ein.

**Sicherungen** (Schritt 6) liegen hier in einem Volume von Docker statt im Ordner `backups`. Kopier ab und zu eine heraus, am besten auf ein anderes Gerät. Im Terminal des Servers:
```
cd /opt/stacks/songless                                                    # der Ordner des Stacks; liegt deiner woanders, nimm den
docker compose exec hub ls /backups                                        # welche es gibt
docker compose cp hub:/backups/songless-hub-….zip ~/                       # eine herausholen
```
Zurückholen geht dort wie in Schritt 6. Zeigt `docker buildx version` auf dem Server nichts an, installier vorher das Paket `docker-buildx-plugin`.

Auf einem neuen Rechner deployst du zuerst. Dann wechselst du im Terminal in den Ordner, in dem die Sicherung liegt, und bringst sie so hinein:
```
docker run --rm -v songless_hub-backups:/backups -v "$PWD":/von alpine sh -c 'cp /von/songless-hub-*.zip /backups/ && chown 1654:1654 /backups/*.zip && chmod 600 /backups/*.zip'
cd /opt/stacks/songless
docker compose stop hub
docker compose run --rm hub restore /backups/songless-hub-….zip --all
docker compose start hub
```
Ein Konto legst du hier nicht an, es kommt mit `--all` zurück. Danach meldest du jedes Gerät neu an, mit dem Passwort aus der Zeit der Sicherung.

**Löschen** in Dockge entfernt den Stack, die Daten bleiben in den Volumes, bis du auch die löschst. Dann sind auch die Sicherungen weg, die nur dort liegen.
