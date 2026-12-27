# 📺 Jellyfin MediathekViewDL Plugin

**Ein leistungsstarkes Jellyfin-Plugin zum Suchen und Herunterladen von Inhalten aus den öffentlich-rechtlichen Mediatheken (ARD, ZDF, etc.).**

Dieses Plugin integriert die [MediathekViewWeb-API](https://mediathekviewweb.de/) direkt in Jellyfin. Es ermöglicht das automatische Abonnieren von Sendungen, das intelligente Verwalten von Downloads und die nahtlose Integration in Ihre Medienbibliothek.

---

## 📑 Inhalt

*   [✨ Features](#-features)
*   [🚀 Installation](#-installation)
*   [🧭 Einrichtungs-Tour](#-einrichtungs-tour)
*   [⚙️ Konfiguration & Nutzung](#-konfiguration--nutzung)
    *   [Manuelle Suche](#-manuelle-suche)
    *   [Allgemeine Einstellungen](#-allgemeine-einstellungen)
    *   [Abonnements (Automatische Downloads)](#-abonnements-automatische-downloads)
    *   [Downloads](#-downloads)
    *   [Logs](#-logs)
    *   [Metadatenprovider](#-metadatenprovider)
    *   [Untertitelprovider](#-untertitelprovider)
*   [🧠 Funktionsweise](#-funktionsweise)
*   [❤️ Danksagung & Disclaimer](#-danksagung--disclaimer)

---

## ✨ Features

| Bereich | Funktionen |
| :--- | :--- |
| **🔎 Suche & Abos** | • **Automatische Downloads:** Neue Episoden Ihrer Lieblingssendungen werden sofort geladen.<br>• **Manuelle Suche:** Durchsuchen Sie die gesamte Mediathek direkt in Jellyfin.<br>• **Smart Filters:** Filtern nach Thema, Sender oder Titel.<br>• **Protokoll:** Jeder Abo-Lauf zeigt, was er gefunden hat und warum etwas nicht geladen wurde. |
| **💾 Download-Manager** | • **Zentrale Übersicht:** Neuer Tab für aktive Downloads, Historie und Warteschlange.<br>• **Kontrolle:** Laufende Downloads mit Fortschritt sehen und abbrechen.<br>• **Duplikat-Schutz:** Eine lokale Datenbank verhindert doppelte Downloads. |
| **📂 Organisation** | • **Metadaten (NFO):** Generiert NFO-Dateien für perfekte Integration in Jellyfin/Kodi.<br>• **Streaming (.strm):** Optional nur verknüpfen statt herunterladen (spart Speicher).<br>• **Extras:** Separate Steuerung für Trailer, Interviews und Bonusmaterial.<br>• **MediathekViewDL-Metadaten:** Betten einen JSON-Block mit ID, Titel, Serienname, Art, Sprache, Download-URL, Video-URLs, Untertitel-URL, Originaltitel, Original-Topic, Staffel-/Episodennummer (sowie absoluter Episodennummer) Beschreibung, Sender, Sendedatum, Dauer und Website-URL in `.mkv`- und `.mka`-Dateien (Matroska via ffmpeg) bzw. als Kommentar in `.strm`-Dateien ein.<br>• **Metadatenprovider:** MediathekViewWeb lässt sich in den Bibliothekseinstellungen als Metadatenquelle für Serien, Episoden und Filme auswählen – ganz ohne NFO-Dateien.<br>• **Untertitelprovider:** MediathekViewWeb steht als Untertitel-Downloader zur Verfügung und liefert die WebVTT-Untertitel der Sender für Filme und Episoden. |

---

## 🚀 Installation

### 📦 Via Plugin Repository (Empfohlen)

Die einfachste Methode. Updates erfolgen automatisch über Jellyfin.

1.  Öffnen Sie in Jellyfin: **Dashboard** -> **Plugins** -> **Repositories**.
2.  Klicken Sie auf **(+) Repository hinzufügen**.
3.  Tragen Sie folgenden Namen und URL ein:
    *   **Name:** `MediathekViewDL` (oder beliebig)
    *   **Repository-URL:**
        ```url
        https://raw.githubusercontent.com/CatNoir2006/jellyfin-plugin-manifest/main/manifest.json
        ```
4.  Installieren Sie das Plugin nun über den **Katalog** und starten Sie Jellyfin neu.

### 🧪 Beta-Repository (Entwicklungsstand)

Wer die neuesten Änderungen vom `master`-Branch testen möchte, kann statt des stabilen Repositorys das Beta-Repository eintragen. Nach jedem Push auf `master` (z. B. einem gemergten Pull Request) wird automatisch eine neue Beta-Version gebaut; als Changelog dient die Commit-Message (bei Squash-Merges also PR-Titel und Beschreibung).

```url
https://raw.githubusercontent.com/CatNoir2006/jellyfin-plugin-manifest/main/manifest-beta.json
```

> [!WARNING]
> Beta-Versionen sind nicht ausgiebig getestet und können Fehler enthalten. Tragen Sie nach Möglichkeit **nur eines** der beiden Repositories ein, da Jellyfin sonst immer die höchste Versionsnummer aus beiden installiert.

### ↩️ Zurück zu einer älteren Version

Ändert ein Update den Aufbau der Datenbank (`mediathek-dl.db`, dort steht der Download-Verlauf), legt das Plugin vorher daneben eine Kopie an: `mediathek-dl.db.<Migration>.bak`. Ältere Versionen des Plugins können die neue Datenbank nicht lesen. So geht es zurück:

1.  Das Repository des Plugins in Jellyfin austragen (**Dashboard** -> **Plugins** -> **Repositories**). Sonst holt Jellyfin die neue Version von selbst zurück.
2.  Jellyfin **stoppen**.
3.  Den Ordner der neueren Version löschen (`plugins/Mediathek Downloader_<Version>`) und die ältere Version einspielen. Liegen beide da, löscht Jellyfin beim Start die ältere.
4.  Im Datenordner des Plugins (`plugins/Jellyfin.Plugin.MediathekViewDL`) diese drei Dateien entfernen: `mediathek-dl.db`, `mediathek-dl.db-wal` und `mediathek-dl.db-shm`. Bleibt die `-wal`-Datei liegen, holt sie ohne Fehlermeldung den neuen Stand zurück.
5.  Die Kopie in `mediathek-dl.db` umbenennen.
6.  Jellyfin starten.

Was seit dem Update geladen wurde, fehlt danach im Verlauf. Konnte das Plugin keine Kopie anlegen, z. B. weil die Platte voll war, steht das als Fehler im Log („There is NO copy of the database“).

### 🛠️ Manuell (Für Entwickler)
<details>
<summary><strong>🔽 Details</strong></summary>
<br>

1.  **Repository klonen:**
    ```bash
    git clone https://github.com/CatNoir2006/jellyfin-plugin-MediathekViewDL.git
    cd jellyfin-plugin-MediathekViewDL
    ```
2.  **Bauen:**
    ```bash
    dotnet build
    ```
3.  **Installieren:**
    *   Erstellen Sie einen Ordner `MediathekViewDL` im `plugins`-Ordner Ihrer Jellyfin-Installation.
    *   Kopieren Sie **alle Dateien** aus `bin/Debug/net10.0` (oder `Release`) in diesen Ordner.
4.  **Neustart:** Starten Sie den Jellyfin-Server neu.
</details>

---

## 🧭 Einrichtungs-Tour

Bei einer **Neuinstallation** startet beim ersten Aufruf der Konfigurationsseite automatisch eine geführte Tour. Sie arbeitet direkt in der normalen Oberfläche statt in einem eigenen Fenster: Sie wechselt in den passenden Tab, klappt den richtigen Einstellungs-Abschnitt auf, hebt das jeweilige Feld hervor und erklärt es in einer Sprechblase. Die hervorgehobenen Felder können Sie dabei gleich ausfüllen.

1. **Einstellungen** – Standard-Pfade für Abos und manuelle Downloads, optionaler Zwischenspeicher, `.strm`-Streamlinks als Standard für neue Abos, Untertitel und Live-TV (Zapp Tuner und Guide-Provider). Mit **Speichern & weiter** werden die Einstellungen gespeichert.
2. **Erstes Abo** – Öffnet den echten Abo-Editor und erklärt Name, Suchanfragen, Speicherort, den Dry Run und das Speichern. Dieser Teil lässt sich überspringen.
3. **Rundgang** – Kurzer Blick auf die Abo-Liste, die Suche, die Downloads und die Logs.

Die Tour lässt sich jederzeit beenden und über die Schaltfläche **🧭 Einrichtungs-Tour** im Kopfbereich der Konfigurationsseite erneut starten. Ob sie schon gelaufen ist, steht in der Plugin-Konfiguration (`WizardCompleted`).

---

## ⚙️ Konfiguration & Nutzung

Das Plugin fügt einen neuen Menüpunkt im Hauptmenü sowie eine Konfigurationsseite im Dashboard hinzu.

### 🔍 Manuelle Suche
Hier können Sie gezielt nach Sendungen suchen, Downloads sofort starten oder Suchfilter direkt in ein Abo umwandeln.

<img src="Images/ManuelleSuche.png" width="800" alt="Manuelle Suche">

*   **Direkt-Download:** Startet den Download sofort. Bei arte-Serien liest das Plugin Serienname, Staffel und Folge aus Titel und Seitenadresse, weil MediathekView sie alle unter demselben Thema führt (`Beforeigners/Staffel 2/S02E01 - ...`).
*   **In Abo übernehmen:** Erstellt aus der aktuellen Suche ein dauerhaftes Abonnement.
*   **Ausschluss-Filter (NICHT):** Durch Voranstellen eines Ausrufezeichens (z. B. `!Wetter`) können Begriffe von der Suche ausgeschlossen werden.

<details>
<summary><strong>🔽 Erweiterter Download (Optionen)</strong></summary>
<br>
Über "Erweiterter Download" können Pfad, Dateiname und Untertitel-Optionen individuell angepasst werden.

<img src="Images/ManuellerDownloadErweitert.png" width="600" alt="Erweiterter Download">
</details>

### 🛠 Allgemeine Einstellungen
(Tab: *Einstellungen*)

Hier konfigurieren Sie das globale Verhalten des Plugins. Die Einstellungen sind in logische Gruppen (Pfade, Download, Suche, Netzwerk, Abo-Standardwerte, Wartung) unterteilt.
<details>
<summary><strong>🔽 Allgemeine Einstellungen (Bild)</strong></summary>
<br>

<img src="Images/Einstellungen.png" width="800" alt="Einstellungen">
</details>

| Einstellung | Beschreibung |
| :--- | :--- |
| **Pfade-Einstellungen** | Definieren Sie getrennte Standardpfade für Serien und Filme (Abonnements vs. Manuell). |
| **Temporärer Download-Pfad** | Ein optionaler Ordner zum Zwischenspeichern von Downloads (schont SSDs). |
| **Abo-Standardwerte** | Legen Sie fest, mit welchen Einstellungen neue Abonnements initial erstellt werden. |
| **Wartung** | Aktiviert die automatische Bereinigung ungültiger `.strm`-Dateien (Link-Check). |
| **Suchtiefe & Seitengröße** | Konfigurieren Sie, wie viele Ergebnisse pro API-Anfrage geladen werden und wie viele Seiten maximal durchsucht werden sollen (optimiert die Geschwindigkeit vs. Vollständigkeit). Standard: 500 Ergebnisse auf höchstens 10 Seiten. |
| **Untertitel herunterladen** | Aktiviert den automatischen Untertitel-Download. |
| **Minimaler freier Speicherplatz** | So viel Platz bleibt immer frei: Ein Download startet nur, wenn das Video noch hineinpasst, und wird abgebrochen, wenn der Platz unterwegs knapp wird. Lässt sich der freie Platz nicht ermitteln (z. B. bei manchen Netzwerkfreigaben), startet kein Download, außer *Wartung → Download bei unbekanntem Speicherplatz erlauben* ist an. |
| **Download-Geschwindigkeit** | Vielfaches der normalen Abspielgeschwindigkeit: `1` lädt so schnell, wie das Video läuft, `10` zehnmal so schnell (0 = unbegrenzt). Gilt für Videos und Tonspuren. |
| **Parallele Downloads** | Anzahl der gleichzeitig laufenden Downloads (1–10, Standard: 1). |
| **Bibliotheks-Scan** | Aktualisiert die Jellyfin-Bibliothek automatisch nach fertigen Downloads. |
| **MediathekViewWeb API Base-URL** | Basis-URL des MediathekViewWeb Servers (ohne `/api`, die wird automatisch ergänzt). Leer lassen für den Standard (`https://mediathekviewweb.de`). Kann z. B. auf einen lokalen Testserver (`http://localhost:8000`) gesetzt werden, um neue Backend-Features von MediathekViewWeb zu testen. Über den 🔌-Button neben dem Feld wird die Verbindung geprüft (`<Base-URL>/stats` muss mit 200 und "Server is up and running" antworten). |
| **Zapp API Base-URL** | Basis-URL der Zapp API (ohne `/v1`, die wird automatisch ergänzt). Leer lassen für den Standard (`https://api.zapp.mediathekview.de`). Kann z. B. auf einen lokalen Testserver (`http://localhost:3000`) gesetzt werden, um neue Backend-Features der Zapp API zu testen. |

### 📺 Abonnements (Automatische Downloads)
(Tab: *Abo Verwaltung*)

Das Herzstück des Plugins. Hier definieren Sie, was regelmäßig gesucht wird.

<img src="Images/Abos.png" width="800" alt="Abo Übersicht">

<details>
<summary><strong>🔽 Abo-Editor Ansicht (Screenshot)</strong></summary>
<br>
<img src="Images/AbosBearbeiten.png" width="800" alt="Abo Editor">
</details>

<details>
<summary><strong>🔽 Klicken für Details zu allen Abo-Optionen (Tabelle)</strong></summary>

| Option | Beschreibung |
| :--- | :--- |
| **Name** | Der Name des Abos. Bestimmt den Unterordner für die Serie im Zielverzeichnis. |
| **Virtuell (nur Kanal)** | Markiert das Abo als *virtuell*. Es werden **keine Dateien heruntergeladen** und **keine STRMs erstellt**. Die Sendungen erscheinen stattdessen im Jellyfin-**Kanal** *Mediathek (Virtual)* und werden bei der Wiedergabe direkt aus der Mediathek gestreamt. Ideal, um Speicherplatz zu sparen und trotzdem bequem durch die Inhalte zu browsen. |
| **Suchanfragen** | Eine oder mehrere Suchkriterien (Titel, Thema, Sender). <br>• **Ausschluss (NOT):** Klicken Sie auf die `NOT`-Schaltfläche im Abo-Editor, um einen Begriff auszuschließen (rot markiert). Ergebnisse mit diesem Begriff werden ignoriert. |
| **Download-Pfad** | Überschreibt den globalen Standard-Download-Pfad nur für dieses Abo. |
| **Min. / Max. Dauer** | Filtert Ergebnisse anhand der Dauer (in Minuten). |
| **Min. / Max. Datum** | Filtert Ergebnisse anhand des Sendedatums. |
| **Nur an diesen Wochentagen gesendet** | Lädt nur Sendungen, die an einem der gewählten Tage gesendet wurden (deutsche Zeit), z.B. Mo–Fr für tägliche Sendungen, deren Wochenend-Termine Wiederholungen sind. Keiner gewählt: alle Tage. |
| **Staffeln bei arte** | MediathekView liefert arte-Serien ohne Staffel im Titel ("... - (1/8)" für jede Staffel). Das Plugin liest Staffel und Folge dann aus arte's Seitenadresse (`...-staffel-3-1-8/`), damit jede Staffel ihre eigene Datei bekommt (`S03E01`). Das gilt auch für die Seiten in den anderen Sprachen (`...-saison-3-1-8/`). Automatisch, keine Einstellung. |
| **Sprachen bei arte** | MediathekView führt jede Sprache einer arte-Sendung als eigenen Eintrag mit eigenem Titel. Das Plugin erkennt an der Programmnummer in der Seitenadresse (`129848-012-A`), dass sie zusammengehören, und an der Videoadresse, welche Sprache Ton und Untertitel haben (nennt sie keine, liest das Plugin sie aus der Playlist des Videos). Alle Fassungen heißen wie die auf der deutschen Seite. Das Bild kommt von der deutschen Fassung, die anderen Sprachen kommen als Tonspur dazu (`S02E06 - Titel.fra.mka`). Gibt es keine deutsche Fassung oder ist Deutsch im Abo nicht ausgewählt (auch nicht, wenn es bei `fra, und` nur als Original dabei ist), kommt das Bild von der Sprache, die unter **Nur diese Sprachen laden** zuerst steht, sonst von der Fassung mit deutschen Untertiteln. Dieses Video hat kein Sprachkürzel im Namen (`Titel.mkv`), damit Jellyfin die Tonspuren und Untertitel dazu findet; seine Sprache steht in der Datei. Erscheint später eine deutsche Fassung, kommt nur ihr Ton dazu: `Titel.deu.default.mka`, Jellyfin spielt sie dann von allein. Ist sie anders lang als das vorhandene Video, passt der Ton nicht, und sie kommt als ganzes Video (`Titel.deu.mkv`). Ob der Ton passt, richtet sich immer nach dem Video, das schon da ist. Lässt sich dieses gerade nicht lesen (z. B. weil ein Netzlaufwerk nicht antwortet), wartet die Sendung auf den nächsten Lauf. Ohne **Sprachen bei arte abfragen** klappt das nur, wenn die Sendung auf der deutschen Seite genauso heißt wie auf der anderen, sonst kommt das deutsche Video unter seinem eigenen Namen dazu. Eine Fassung, die mehr als eine Sekunde länger oder kürzer ist als das Video, hat einen eigenen Schnitt und kommt als ganzes Video (`Titel.fra.mkv`), weil die Tonspur versetzt liefe. Dieselbe Tonspur mit verschiedenen Untertiteln (das Original steht auf jeder Sprachseite) kommt nur einmal. Sind die Untertitel in einer anderen Sprache als der Ton, stehen beide im Namen: `Titel.und.fra.vtt`. Automatisch, keine Einstellung. |
| **Gleicher Titel** | Viele Folgen heißen nur wie ihre Reihe („28 Minuten“, „Rendezvous Kultur“, „Westpol“). Die erste bekommt den Titel allein, bei jeder weiteren kommt das Datum der Ausstrahlung dazu: `Rendezvous Kultur - 2026-12-08.mkv`. Reicht das nicht, weil mehrere am selben Tag laufen, kommt noch die Uhrzeit dazu, bei arte die Programmnummer. Steht dieselbe Sendung zweimal in der Mediathek, erkennt das Plugin sie an der gleichen Länge und lädt sie nur einmal. Heißt eine Folge nur wie ihre Reihe, zählt bei anderen Sendern auch der Sendetag. Automatisch, keine Einstellung. |
| **Sprachen bei arte abfragen** | Fragt arte direkt nach allen Fassungen einer gefundenen Sendung, statt nur die Treffer aus MediathekView zu nehmen. Eine Suche auf `ARTE.DE` reicht dann für alle Sprachen, auch wenn die Sendung dort anders heißt („Beforeigners“ ist auf Polnisch „Przybysze“). Alle Fassungen heißen wie auf der deutschen Seite, Originalfassungen bekommen ihre echte Sprache (`nor` statt `und`), und das Bild hat keine eingebrannten Untertitel. Welche Sprachen geladen werden, bestimmt **Nur diese Sprachen laden**. Bei neuen Abos an, bestehende bleiben aus, bis man es einschaltet. Nennt die deutsche Seite nur die Reihe („28 Minuten“), kommt der Titel der Folge von der französischen dazu. Antwortet arte gerade nicht oder lassen sich die Untertitel nicht lesen, wartet die Sendung auf den nächsten Lauf; bleibt arte länger als einen Tag stumm, kommt sie aus MediathekView. Die Fassungen von arte haben 720p und 1080p. Will das Abo höchstens 480p, kommt das Video aus MediathekView, wenn es dort eine kleine Datei gibt. Bei einem Abo, das bisher die fremdsprachigen Seiten von arte durchsucht hat, heißen neue Dateien nach dem Einschalten anders als die vorhandenen Videos. |
| **Untertitel von arte** | Welche Untertitel dabei geladen werden: Deutsch und die Sprachen der Tonspuren (Standard), nur Deutsch oder alle. Neben den normalen sind das die für Hörgeschädigte (`Titel.deu.sdh.vtt`) und die nur für fremdsprachige Stellen (`Titel.deu.forced.vtt`), Jellyfin erkennt beide am Namen. Gilt nur, wenn **Untertitel herunterladen** an ist. |
| **Fassungen bei der ARD abfragen** | Fragt die ARD Mediathek direkt nach einer gefundenen Sendung, statt nur die Treffer aus MediathekView zu nehmen. Ein Treffer reicht dann für alle Fassungen: normales Video, Originalton, Audiodeskription, klare Sprache und Gebärdensprache. Originalfassungen bekommen ihre echte Sprache (`Titel.eng.mka` statt `Titel.und.mka`), solange die ARD sie nennt. Trailer, Making-ofs, Outtakes und anderes Bonusmaterial erkennt das Abo am Typ, den die ARD angibt. Hat eine Serie nur eine Staffel, steht sie oft nicht im Titel: Aus „Folge 6: Verloren“ wird dann `S01E06 - Verloren`. Einen Typ für Filme hat sie nicht: Als Film gilt, was die Beschreibung so nennt („Spielfilm Deutschland 2023“) oder was allein steht und mindestens eine Stunde dauert. Filme kommen in den Filmordner, auch wenn das Abo alles andere als Extra ablegt (nicht, wenn es Datum oder Uhrzeit an den Titel anhängt: damit gilt wie bisher alles als Folge). Welche Fassungen geladen werden, bestimmen wie bisher die Sprachen und die Einstellungen zur Barrierefreiheit. Antwortet die ARD nicht, wartet die Sendung auf den nächsten Lauf, höchstens einen Tag. Für neue Abos an, bestehende ändern sich nicht. |
| **Sendungen mit Altersfreigabe auch tagsüber laden** | arte, ARD und ZDF geben Sendungen ab 16 nur von 22 bis 6 Uhr frei, das ZDF außerdem solche ab 12 von 20 Uhr und solche ab 18 von 23 Uhr an. Tagsüber überspringt das Abo sie und zeigt unter **Abo-Läufe** einen Hinweis; geladen werden sie, wenn die geplante Aufgabe „Mediathek Abo-Downloader“ in dieser Zeit läuft (**Dashboard** > **Geplante Aufgaben**, z. B. täglich um 23 Uhr; die voreingestellten 6 Stunden Abstand treffen die Zeit einmal pro Nacht). Eingeschaltet lädt das Abo tagsüber das, was MediathekView nennt; Originalfassungen haben dann keine bekannte Sprache (`und`). Nur mit **Sprachen bei arte abfragen**, **Fassungen bei der ARD abfragen** oder **Fassungen beim ZDF abfragen**, denn MediathekView nennt keine Altersgrenzen. Bei anderen Sendern erkennt das Plugin sie deshalb nicht. |
| **Fassungen beim ZDF abfragen** | Fragt das ZDF direkt nach einer gefundenen Sendung, statt nur die Treffer aus MediathekView zu nehmen. Ein Treffer reicht dann für das normale Video, den Originalton und die Audiodeskription. Originalfassungen bekommen ihre echte Sprache (`Titel.nld.mka`), auch wenn im Titel nur „Originalversion“ steht. Filme mit eigener Filmseite und mindestens einer Stunde Dauer kommen in den Filmordner. Nennt nur das ZDF Staffel und Folge, kommen sie ebenfalls dazu. Bei 3sat klappt das nur für die Seiten, die auch das ZDF kennt. Alle anderen bleiben, wie MediathekView sie nennt, ebenso Trailer und Beiträge von ZDFheute. Die Fassung mit Gebärdensprache gibt das ZDF nicht frei, sie kommt weiter nur aus den Treffern der Suche. Antwortet das ZDF nicht, wartet die Sendung auf den nächsten Lauf, höchstens einen Tag. Für neue Abos an, bestehende ändern sich nicht. |
| **Staffel und Folge bei KiKA abfragen** | Einträge von KiKA haben in MediathekView keine Staffel, und die meisten Serien zählen ihre Folgen über alle Staffeln hinweg. Das Abo fragt KiKA nach der Staffel und rechnet die Nummer um: Aus „149. Böller-Alarm“ von „Tiere bis unters Dach“ wird `S12E06 - Böller-Alarm`. Dafür muss feststehen, wie viele Folgen vor der Staffel kamen. Das ist so, wenn KiKA die letzte Folge der vorigen und die erste dieser Staffel mit direkt aufeinanderfolgenden Nummern nennt (143 und 144). Fehlt eine davon, sieht das Abo bei der ARD oder dem ZDF nach, woher die Folge kommt: Eine bekannte Nummer reicht für die ganze Staffel. Lässt sich die Folge nicht sicher bestimmen oder gibt es ihre Seite bei KiKA nicht mehr, bleibt der Eintrag wie bisher (`149 - Böller-Alarm`). Antwortet KiKA oder die Stelle, bei der das Abo nachsieht, nicht, wartet die Folge auf den nächsten Lauf, höchstens einen Tag. Für neue Abos an, bestehende ändern sich nicht. Schaltet man es dort ein, heißen neue Folgen anders als die vorhandenen. |
| **Geteilte Folgen** | Manche Folgen zeigt das ZDF in zwei Hälften ("Der Weg zurück (1)" und "Der Weg zurück (2)", beide S16/E08). Ihre Dateinamen enden auf ` - part1` und ` - part2`: So kommen beide Hälften an, und Jellyfin spielt sie als eine Folge ab. Automatisch, keine Einstellung. |
| **arte mit eingebrannten Untertiteln** | Fassungen "... (mit Untertitel)" bzw. "... (Originalversion mit Untertitel)" werden übersprungen, wenn dieselbe Fassung ohne eingebrannte Untertitel ebenfalls in den Suchergebnissen steht. Automatisch, keine Einstellung. Neuere Einträge haben die Untertitel als eigene Spur statt im Bild, dort gilt das nicht. |
| **Nur Serien herunterladen** | Lädt nur Videos, die als Folge erkannt wurden (`EnforceSeriesParsing`): mit Staffel und Folge (`S01E05`), mit fortlaufender Nummer ("Folge 5") oder mit Datum. Trailer zählen nicht als Episode, auch wenn die Folgennummer in ihrem Titel steht. |
| **Metadaten (.nfo) erstellen** | Generiert NFO-Dateien mit Beschreibungen und Tags für Jellyfin/Kodi. Bei Folgen steht das Sendedatum (deutsche Zeit) als `<aired>` darin; Jellyfin zeigt es als Ausstrahlungsdatum. |
| **Originalsprache (ISO)** | Setzt einen ISO-Sprachcode (z.B. 'eng'), wenn der Inhalt als Originalversion erkannt wird. |
| **Streaming (.strm) verwenden** | Speichert keine Videodatei, sondern nur eine Textdatei, die auf den Online-Stream verweist. |
| **Vollständiges Video für sek. Audio** | Lädt das komplette Video, auch wenn es eine andere Sprache als Deutsch hat (sonst nur Audio-Extrakt). (Nicht bei .strm). Gibt es keine deutsche Fassung, kommt das Original immer mit Bild. Bei arte kommt das ganze Video auch, wenn das Abo Deutsch nicht will oder eine Sprache einen eigenen Schnitt hat. |
| **Nur diese Sprachen laden** | ISO-Codes, getrennt mit Komma oder Leerzeichen (`deu, eng`; `de`/`en` gehen auch). Die Oberfläche speichert sie als Liste. Fassungen in anderen Sprachen werden übersprungen – auch deutsche, wenn `deu` fehlt. Originalfassungen ohne bekannte Sprache haben den Code `und`. Bei arte, ARD und ZDF steht `und` für die Originalfassung in jeder Sprache: `deu, und` lädt Deutsch und das Original. Leer: alle Sprachen. |
| **Nicht-Episoden als Extras** | Behandelt Videos ohne Episodennummer als Bonusmaterial. Trailer gehören immer dazu: "Trailer zur Folge 1159 (S29/E29)" landet in `Staffel 29/trailers`. |
| ↳ **Trailer speichern** | Speichert Trailer. |
| ↳ **Interviews speichern** | Speichert Interviews. |
| ↳ **Generische Extras speichern** | Speichert sonstige Extras. |
| ↳ **Extras als Stream (.strm)** | Speichert Extras nur als Verknüpfung (spart Speicher). |
| **Audiodeskription erlauben** | Lädt auch Versionen mit Bildbeschreibung herunter, als zusätzliche Tonspur (`Titel.[AD].deu.mka`, in Jellyfin als „Audiodeskription (Deutsch)“ benannt). Sie startet nie von allein statt des normalen Tons. |
| **Gebärdensprache erlauben** | Lädt auch Versionen mit Gebärdensprache herunter. |
| **Klare Sprache erlauben** | Lädt auch Fassungen in klarer Sprache, wie die Audiodeskription als zusätzliche Tonspur (`Titel.[KS].deu.mka`, in Jellyfin als „Klare Sprache (Deutsch)“ benannt). Standardmäßig aus – bisher wurden solche Fassungen immer geladen, bei bestehenden Abos also bei Bedarf einschalten. |
| **Erweiterte Duplikaterkennung** | Scannt das Zielverzeichnis physisch nach vorhandenen Dateien (SxxExx), um Doppelte zu vermeiden. Jede Fassung zählt für sich: andere Sprachen (`.eng.mka`), Audiodeskription (`[AD]`), Gebärdensprache (`[DGS]`) und klare Sprache (`[KS]`) ersetzen die normale Folge nicht und umgekehrt. Bei Dateien ohne Sprache im Namen liest das Plugin die Sprache aus den eingebetteten Metadaten. Steht dort nichts (Dateien aus anderen Quellen oder von älteren Versionen), gelten sie als deutsch. Bei Dateien mit absoluter Nummer (`005 - Titel.mkv`) muss auch der Titel passen, weil solche Nummern mehrfach vorkommen. Die Hälften geteilter Folgen werden einzeln geprüft; eine Datei ohne `part1`/`part2` im Namen zählt als ganze Folge. |
| **Bevorzugte Reihenfolge** | Legt fest, welche Auflösung bevorzugt wird: *Höchste zuerst* (Standard) oder *Niedrigste zuerst* (spart Speicherplatz). |
| **Min. / Max. Auflösung** | Legt den zulässigen Auflösungsbereich fest (2160p/4K bis 144p). Streams außerhalb des Bereichs werden übersprungen. 4K gibt es bisher nur beim ZDF und nur mit **Fassungen beim ZDF abfragen**, vor allem bei Serien und Filmen, immer mit HDR (HEVC). Ohne Obergrenze lädt das Abo sie, außer bei *Niedrigste zuerst*. Wer Geräte ohne HDR hat, stellt als Maximum 1080p ein, sonst muss Jellyfin das Video beim Abspielen umwandeln. Für jeden Stream wird die reale Auflösung per ffmpeg ermittelt (verlangsamt den Scan leicht; prüft automatisch, ob die URL noch gültig ist). |
| ↳ **Streng** | Überspringt Streams, deren Auflösung nicht ermittelt werden konnte. Andernfalls wird eine Schätzung anhand der Ziel-Qualität (2160p/1080p/720p/480p) verwendet. (Nur aktiv wenn Min. oder Max. Auflösung gesetzt). |
| **Datum/Uhrzeit im Titel** | Hängt das Datum oder die Uhrzeit an den Titel an (ideal für News/Daily). |
| **Episodennummer dreistellig** | Dateinamen mit `S2026E005` statt `S2026E05`, für Sendungen mit mehr als 99 Folgen pro Staffel. Standardmäßig aus. |
| **Aus dem Titel entfernen** | Entfernt feste Textteile **nur aus dem Titel, den Jellyfin anzeigt** (in der .nfo und in den Metadaten der Datei), z.B. „Die Trödel-Show mit Horst Lichter“ bei *Bares für Rares*. Der Dateiname behält den Titel so, wie der Sender ihn liefert. Ein Eintrag pro Zeile; der Text wird samt Trennzeichen (` - `, ` \| `, `: `) entfernt. |
| **Zusatz am Dateinamen** | Fester Text, der **nur an den Dateinamen** angehängt wird, nie an den NFO-Titel – z.B. ` - Die Trödel-Show mit Horst Lichter`, damit alle Dateinamen gleich enden. Endet der Titel schon mit dem Text, wird er nicht doppelt angehängt. |
| **Abo prüfen (Dry Run)** | Testet die Sucheinstellungen, ohne Dateien herunterzuladen. |

</details>

### 🔄 Abo-Läufe
(Tab: *Abo-Läufe*)

Zeigt, welches Abo gerade läuft, was die letzten Läufe gefunden haben und warum etwas nicht geladen wurde.

*   **Fortschritt:** Läuft ein Abo, sehen Sie, was es gerade tut und wie weit es ist. Abos laufen nacheinander. Mit ✕ brechen Sie einen Lauf ab; was er schon in die Warteschlange gestellt hat, wird trotzdem geladen.
*   **Protokoll:** Klappen Sie ein Abo auf, steht bei jeder gefundenen Sendung, was daraus wurde: neu, übersprungen (z. B. „Trailer, im Abo ausgeschaltet“), schon vorhanden, wartet auf den nächsten Lauf oder fehlgeschlagen. Jede Folge und jeder Film hat eine Zeile und zählt einmal, auch wenn es sie in vielen Sprachen gibt. „▶ 5 Einträge“ zeigt, was aus den einzelnen Fassungen wurde. Fehlt eine davon, steht die ganze Folge als fehlgeschlagen da. Die Schaltflächen darüber blenden die Arten ein und aus, das Suchfeld findet einzelne Titel. Fragt das Abo die Sprachen bei arte ab, stehen unter einer Folge die Einträge von MediathekView und die Fassungen von arte.
*   **Ältere Läufe:** Die Läufe bleiben 90 Tage stehen, auch nach einem Neustart von Jellyfin. Welchen Sie sehen, wählen Sie im aufgeklappten Abo aus. Nur der letzte Lauf hat das ganze Protokoll. Bei älteren sind Übersprungenes und schon Vorhandenes nur noch gezählt. Läufe, die Sie vor ihrem Start abbrechen, stehen nicht darin.
*   **Am Abo:** In der Abo-Verwaltung steht bei jedem Abo, wie der letzte Lauf ausging. Ein Klick darauf öffnet das Protokoll. 🔄 startet einen Lauf im Hintergrund.
*   **Vorher testen:** Auch der Test im Abo-Editor nennt die Sendungen, die das Abo auslässt, mit dem Grund.

### 📥 Downloads
(Tab: *Downloads*)

Behalten Sie den Überblick über laufende und vergangene Downloads.

<img src="Images/Downloads.png" width="800" alt="Downloads Übersicht">

*   **Aktive Downloads:** Zeigt den aktuellen Fortschritt, Status und Geschwindigkeit. Laufende Downloads können hier abgebrochen werden.
*   **Historie:** Eine Liste der erfolgreich abgeschlossenen Downloads. Alle Fassungen einer Folge oder eines Films stehen zusammen.
*   **Livestreams:** Zeigt eine Sendung noch auf einen Livestream statt auf eine Aufzeichnung (typisch für angekündigte Sport-Übertragungen), wird sie übersprungen statt endlos mitgeschnitten – sonst würde sie die Warteschlange blockieren. Der nächste Abo-Lauf versucht es erneut; nach der Sendung steht meist die Aufzeichnung bereit.
*   **ZDF-Server:** ZDF liefert dieselben Dateien über zwei Server (`rodlzdf` und `nrodlzdf`). Fehlt eine Datei auf einem davon, wird derselbe Pfad auf dem anderen versucht.

### 📋 Logs
(Tab: *Logs*)

Zeigt die Server-Logs an, gefiltert auf Plugin-Einträge.

<details>
<summary><strong>🔽 Logs Ansicht (Bild)</strong></summary>
<br>

<img src="Images/Logs.png" width="800" alt="Logs Übersicht">
</details>

*   **Log-Datei Auswahl:** Wählen Sie eine beliebige Log-Datei aus dem Dropdown (sortiert nach Änderungsdatum).
*   **Nur MediathekViewDL:** Standardmäßig aktiv — filtert Einträge, die den Plugin-Namespace enthalten.
*   **Suche:** Durchsuchen Sie die geladenen Einträge (case-insensitive). Mit der Regex-Checkbox können reguläre Ausdrücke verwendet werden.
*   **Auto-Scroll:** Hält den automatischen Scroll nach unten beim Aktualisieren bei.
*   **Auto-Update (5s):** Aktualisiert den Log-Inhalt alle 5 Sekunden automatisch.
*   **Kopieren:** Kopiert alle sichtbaren (gefilterten) Einträge in die Zwischenablage.
*   **Doppelklick:** Kopiert einen einzelnen Log-Eintrag (inkl. Stack-Trace) in die Zwischenablage.

### 🏷️ Metadatenprovider
(Jellyfin: *Dashboard → Bibliotheken → Bibliothek verwalten*)

Das Plugin stellt **MediathekViewWeb** als Metadatenquelle für **Serien**, **Episoden** und **Filme** bereit. Damit erhalten Inhalte auch ohne lokale `.nfo`-Dateien Titel, Beschreibung, Sendedatum, Sender und Staffel-/Episodennummer – z. B. wenn TMDB & Co. eine Sendung nicht kennen.

**Aktivieren:** In den Einstellungen der Bibliothek unter *Metadaten-Downloader* den Eintrag **MediathekViewWeb** für den jeweiligen Typ (Serie, Episode, Film) anhaken. Standardmäßig steht er am Ende der Liste und füllt damit nur Felder, die andere Provider leer gelassen haben. Wird er nach oben geschoben, haben seine Daten Vorrang.

**So wird ein Eintrag gefunden** (Episoden & Filme, in dieser Reihenfolge):
1. **Gespeichertes Ergebnis:** Dateien, die das Plugin geladen hat, enthalten den fertigen Titel und die Staffel-/Episodennummer. Sie werden ohne Anfrage übernommen. Bei Dateien älterer Plugin-Versionen geht es mit Punkt 2 weiter.
2. **Download-Historie / ID:** Die MediathekView-ID aus der Download-Historie des Plugins (über den Dateipfad) oder aus der Provider-ID des Elements (z. B. aus einer NFO) wird über die MediathekViewWeb-API abgefragt.
3. **Eingebettete Metadaten:** Die von älteren Versionen beim Download in `.mkv`/`.strm` eingebetteten Metadaten werden gelesen – funktioniert auch, wenn ein Beitrag nicht mehr in der Mediathek verfügbar ist.
4. **Suche:** Für Dateien, die nicht über das Plugin geladen wurden, wird in MediathekViewWeb nach Thema (Serienname) und Titel gesucht und über Staffel/Episode bzw. Titelähnlichkeit abgeglichen. Die Suche entfällt, wenn ein anderer Provider das Element bereits erkannt hat (TMDB-, IMDb- oder TVDB-ID vorhanden).

**Serien** erhalten das Thema als Namen und den Sender als Studio. Das Thema wird zusätzlich als Provider-ID gespeichert und von den Episoden für die Suche verwendet.

**Weitere Funktionen:**
*   **Externe ID:** Die MediathekView-ID wird im Metadaten-Editor angezeigt und kann dort bearbeitet werden.
*   **Externer Link:** Elemente erhalten einen Link zur Sendungsseite in der Mediathek des Senders (bzw. eine MediathekViewWeb-Suche, falls keine Seite bekannt ist).
*   **Identifizieren:** Serien und Filme können über *Identifizieren* manuell einem MediathekViewWeb-Thema bzw. -Eintrag zugeordnet werden (Jellyfin bietet *Identifizieren* nicht für Episoden an).
*   **Filme:** Das Sendedatum wird bei Filmen nicht als Erscheinungsdatum/-jahr übernommen, da es nichts über das Produktionsjahr aussagt.

**Bilder:** Das Plugin holt sie direkt bei arte, ARD, ZDF (teils auch 3sat) und KiKA. **Aktivieren:** in den Einstellungen der Bibliothek unter *Bild-Downloader* den Eintrag **MediathekViewWeb** für den jeweiligen Typ anhaken. Er steht am Ende der Liste und füllt damit nur, was andere leer gelassen haben.

| | Folge | Film | Staffel | Serie |
| :--- | :--- | :--- | :--- | :--- |
| **ARD** | Vorschaubild | Vorschaubild, Poster nur bei einzeln stehenden Filmen | wie Serie | Poster, Hintergrund |
| **ZDF** | Vorschaubild | Poster, Hintergrund | wie Serie | Poster, Hintergrund, Logo |
| **KiKA** | Vorschaubild | Vorschaubild | eigenes Poster, Hintergrund | Poster, Hintergrund, Logo |
| **arte** | Vorschaubild | Vorschaubild | – | – |

*   **Vorhandene Medien:** Jellyfin sucht Bilder nur, wenn ein Element neu dazukommt. Danach hilft *Metadaten aktualisieren* mit *Nach fehlenden Metadaten suchen*.
*   Unter *Bilder bearbeiten* stehen alle zur Auswahl.
*   **Extras:** Für Trailer und anderes Bonusmaterial lädt Jellyfin grundsätzlich keine Bilder von selbst. Über *Bilder bearbeiten* lassen sie sich dort auswählen.
*   **Auflösung:** so groß, wie der Sender sie hat (ARD, ZDF und arte bis 3840 × 2160, KiKA bis 1920 × 1080). Eine Obergrenze lässt sich in den Einstellungen des Plugins unter *Bilder der Sender* setzen.
*   Ist die Seite einer Sendung nicht mehr online, gibt es dort auch kein Bild mehr. Für Serien und Staffeln fragt das Plugin deshalb bis zu fünf Folgen.

### 💬 Untertitelprovider
(Jellyfin: *Dashboard → Bibliotheken → Bibliothek verwalten → Untertitel-Downloads*)

Das Plugin stellt **MediathekViewWeb** als **Untertitel-Downloader** für **Episoden** und **Filme** bereit. Damit lassen sich die Untertitel der Sender nachträglich über Jellyfin laden – automatisch (geplante Aufgabe *Fehlende Untertitel herunterladen*) oder manuell über *Untertitel bearbeiten → Suchen*.

**Aktivieren:** In den Einstellungen der Bibliothek unter *Untertitel-Downloader* den Eintrag **MediathekViewWeb** anhaken und als Sprache *Deutsch* auswählen.

**So werden Untertitel gefunden** (in dieser Reihenfolge):
1. **Download-Historie:** Die MediathekView-ID aus der Historie wird bei MediathekViewWeb nach den Untertiteln abgefragt.
2. **Eingebettete Metadaten:** Die in `.mkv`/`.strm` eingebettete Untertitel-URL wird direkt angeboten.
3. **ID aus den eingebetteten Metadaten:** wird bei MediathekViewWeb nach den Untertiteln abgefragt.
4. **Suche** in MediathekViewWeb nach Titel, Thema und Episodennummer – jeweils erst mit Thema, dann nur nach dem Titel (falls das Thema in der Mediathek anders heißt, z. B. „Hubert und Staller“ statt „Hubert ohne Staller“):
    1. mit Originaltitel und Original-Thema aus den eingebetteten Metadaten (falls vorhanden),
    2. mit dem Namen aus Jellyfin. Als Thema werden bei Episoden nacheinander das vom Metadatenprovider an der Serie gespeicherte Mediathek-Thema, der Serienname und der Name des Serienordners versucht.

   Diese Treffer werden als Teiltreffer angeboten und nicht genutzt, wenn in der Bibliothek eine perfekte Übereinstimmung verlangt wird – das ist in Jellyfin standardmäßig aktiv, die automatische Aufgabe nutzt Teiltreffer also nur, wenn die Option abgeschaltet wird.

   Treffer, deren Länge mehr als 30 Sekunden von der Datei abweicht (andere Schnittfassung, Hörfassung, Trailer), werden dabei nicht angeboten - ihre Untertitel liefen versetzt. Die übrigen kommen nach Nähe der Länge sortiert, der passendste zuerst.

**Hinweise:**
*   Die Untertitel-URL wird immer in die MediathekViewDL-Metadaten eingebettet, auch wenn *Untertitel herunterladen* deaktiviert ist (gilt für neue Downloads).
*   Es werden ausschließlich **WebVTT**-Untertitel (`.vtt`) geliefert und nicht konvertiert, da Jellyfin TTML nicht als externe Untertitel akzeptiert.
*   Die Mediathek bietet nur deutsche Untertitel an – für andere Sprachen gibt der Provider keine Ergebnisse zurück.
*   Für Elemente des virtuellen Kanals *Mediathek (Virtual)* greift der Untertitelprovider nicht.

---

## ❤️ Danksagung & Disclaimer

*   **Danke:** Ein großer Dank geht an das Team von [MediathekViewWeb.de](https://mediathekviewweb.de/) für die Bereitstellung der API, ohne die dieses Plugin nicht möglich wäre.
*   **Disclaimer:** Dieses Plugin dient der Automatisierung des Zugriffs auf öffentlich verfügbare Inhalte. Bitte beachten Sie die Nutzungsbedingungen der jeweiligen Sender und Mediatheken. Die Nutzung erfolgt auf eigene Gefahr.

---
## Letze Anpassung der Readme
* Plugin: v0.8.0.3
