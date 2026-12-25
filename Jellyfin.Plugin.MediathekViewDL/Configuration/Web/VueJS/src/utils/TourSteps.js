/**
 * Steps of the guided setup tour.
 *
 * The tour does not have its own forms: every step points at an element of the real configuration page
 * (marked with a data-tour attribute) and explains it. Before a step is shown, the tour restores the
 * context the step needs:
 *
 * - tab:      the main tab to show ('search' | 'settings' | 'subscriptions' | 'runs' | 'downloads' | 'logs').
 * - section:  the collapsible settings section (data-tour-section) to expand; sections the tour opened
 *             for an earlier step are collapsed again.
 * - editor:   whether the subscription editor has to be open. A string selects one of the editor's tabs
 *             (data-tour="editor-tab-<name>"), true keeps the current editor tab. Steps without it close
 *             the editor.
 * - target:   data-tour id of the element to highlight. The element stays usable, the rest of the page is
 *             dimmed. Without a target the bubble is shown in the middle of the screen.
 *
 * Flow control:
 * - nextAction: action run by the "next" button instead of simply advancing ('saveSettings',
 *               'openEditor', 'saveEditor'). The tour then advances once the matching event arrives.
 * - advanceOn:  event that moves the tour to the next step, e.g. when the user clicks the real button.
 * - jumpOn:     map of event name to step id, for events that leave the step's context.
 * - skip:       secondary button: { label, to } jumps to the step with id `to`.
 * - backTo:     step id the back button returns to (default: the previous step).
 *
 * Bodies are static HTML defined here (never user input).
 */
export const TOUR_STEPS = [
    {
        id: 'welcome',
        chapter: 'Willkommen',
        title: 'Willkommen bei MediathekViewDL 👋',
        body: '<p>Mit diesem Plugin durchsuchst du die Mediatheken von ARD, ZDF, arte und weiteren Sendern und holst '
            + 'Sendungen in deine Jellyfin-Bibliothek: einzeln über die Suche oder automatisch per Abo.</p>'
            + '<p>Die Tour zeigt dir direkt auf dieser Seite, wo du was einstellst. Die hervorgehobenen Felder kannst du '
            + 'dabei gleich ausfüllen. Du kannst die Tour jederzeit beenden und über <strong>🧭 Einrichtungs-Tour</strong> '
            + 'oben rechts neu starten.</p>',
        nextLabel: 'Los geht\'s →',
        closeLabel: 'Später'
    },
    {
        id: 'settings-tab',
        chapter: 'Einstellungen',
        tab: 'settings',
        target: 'tab-settings',
        title: 'Die Einstellungen',
        body: '<p>Alle Einstellungen sind in aufklappbare Abschnitte gegliedert. Die wichtigsten öffnen wir jetzt '
            + 'gemeinsam, den Rest kannst du für den Anfang so lassen.</p>'
    },
    {
        id: 'paths-subscription',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'paths',
        target: 'paths-subscription',
        title: 'Wohin sollen Abos speichern?',
        body: '<p>Lege fest, wo Abos Serien und Filme ablegen. Mit 📁 wählst du einen Ordner auf dem Server.</p>'
            + '<p><strong>Wichtig:</strong> Der Ordner muss in einer Jellyfin-Bibliothek liegen, Serien in einer '
            + 'Serien-Bibliothek und Filme in einer Film-Bibliothek. Sonst erscheinen die Downloads nicht in Jellyfin.</p>'
    },
    {
        id: 'paths-manual',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'paths',
        target: 'paths-manual',
        title: 'Ordner für einzelne Downloads',
        body: '<p>Diese Ordner gelten, wenn du in der <strong>Suche</strong> einzelne Sendungen herunterlädst. '
            + 'Du kannst dieselben Ordner wie bei den Abos nehmen.</p>'
    },
    {
        id: 'paths-temp',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'paths',
        target: 'paths-temp',
        title: 'Zwischenspeicher (optional)',
        body: '<p>Downloads landen zuerst hier und werden erst fertig in den Zielordner verschoben. Das lohnt sich, '
            + 'wenn die Bibliothek auf einer langsamen Netzwerkfreigabe liegt.</p>'
            + '<p>Leer lassen, um direkt in den Zielordner zu laden.</p>'
    },
    {
        id: 'default-strm',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'defaults',
        target: 'default-strm',
        title: 'Speicher sparen mit .strm?',
        body: '<p>Statt das Video herunterzuladen, kann ein Abo nur eine kleine <strong>.strm</strong>-Datei mit dem '
            + 'Link zum Stream anlegen. Das spart viel Speicher. Zum Abspielen braucht Jellyfin dann aber Internet, '
            + 'und die Sendung muss noch in der Mediathek verfügbar sein.</p>'
            + '<p>Das ist nur der Standard für neue Abos. Jedes Abo kann es anders machen.</p>'
    },
    {
        id: 'download-subtitles',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'download',
        target: 'download-subtitles',
        title: 'Untertitel',
        body: '<p>Viele Sendungen haben Untertitel. Aktiviere die Option, damit sie als eigene Datei mitgeladen '
            + 'werden.</p>'
    },
    {
        id: 'livetv',
        chapter: 'Einstellungen',
        tab: 'settings',
        section: 'livetv',
        target: 'livetv',
        title: 'Live-TV (optional)',
        body: '<p>Die Live-Streams der Sender kannst du als Live-TV-Kanäle mit Programmführer in Jellyfin einbinden. '
            + 'Klicke dazu auf beide Buttons.</p>'
            + '<p>Wenn du kein Live-TV brauchst, geh einfach weiter.</p>'
    },
    {
        id: 'settings-save',
        chapter: 'Einstellungen',
        tab: 'settings',
        target: 'settings-save',
        title: 'Speichern nicht vergessen',
        body: '<p>Änderungen in den Einstellungen gelten erst nach <strong>Speichern</strong>.</p>'
            + '<p>Die übrigen Abschnitte (Suche, Netzwerk, Wartung …) kannst du für den Anfang so lassen.</p>',
        nextLabel: 'Speichern & weiter →',
        nextAction: 'saveSettings',
        advanceOn: 'settings-saved'
    },
    {
        id: 'subs-new',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        target: 'subs-new',
        title: 'Abos laden neue Folgen automatisch',
        body: '<p>Ein Abo sucht regelmäßig nach neuen Sendungen, die zu deinen Suchbegriffen passen, und lädt sie '
            + 'automatisch herunter. Lass uns ein erstes Abo anlegen.</p>',
        nextLabel: 'Abo anlegen →',
        nextAction: 'openEditor',
        advanceOn: 'editor-opened',
        skip: { label: 'Kein Abo anlegen', to: 'subs-list' }
    },
    {
        id: 'editor-basic',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        editor: 'basic',
        target: 'editor-basic',
        title: 'Name des Abos',
        body: '<p>Der Name wird zum Ordnernamen in deiner Bibliothek, z.B. <em>Tatort</em>.</p>'
            + '<p>Mit <strong>Virtuell</strong> wird nichts heruntergeladen: Die Sendungen erscheinen dann nur im '
            + 'Jellyfin-Kanal und werden direkt aus der Mediathek gestreamt.</p>',
        jumpOn: { 'subscription-saved': 'subs-list', 'editor-closed': 'subs-list' }
    },
    {
        id: 'editor-search',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        editor: 'search',
        target: 'editor-criteria',
        title: 'Was soll gesucht werden?',
        body: '<p>Eine Suchanfrage besteht aus den Feldern, in denen gesucht wird (Titel, Thema, Beschreibung, Sender), '
            + 'und einem Suchbegriff.</p>'
            + '<p>Mehrere Anfragen müssen alle zutreffen, z.B. Thema <em>Tatort</em> und Sender <em>ARD</em>. '
            + 'Mit <strong>SUCHE</strong> / <strong>NICHT</strong> schließt du Treffer aus, z.B. <em>Trailer</em>.</p>',
        jumpOn: { 'subscription-saved': 'subs-list', 'editor-closed': 'subs-list' }
    },
    {
        id: 'editor-download',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        editor: 'download',
        target: 'editor-download-main',
        title: 'Speicherort und Format',
        body: '<p>Lass den Pfad leer, dann gelten die Standard-Ordner aus den Einstellungen.</p>'
            + '<p>Hier kannst du für dieses Abo auch .strm-Dateien, die Qualität und die Duplikaterkennung einstellen.</p>',
        jumpOn: { 'subscription-saved': 'subs-list', 'editor-closed': 'subs-list' }
    },
    {
        id: 'editor-test',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        editor: true,
        target: 'editor-test',
        title: 'Erst testen',
        body: '<p><strong>Abo prüfen (Dry Run)</strong> zeigt, welche Sendungen das Abo finden würde, ohne etwas '
            + 'herunterzuladen. So siehst du sofort, ob die Suchbegriffe passen.</p>',
        jumpOn: { 'subscription-saved': 'subs-list', 'editor-closed': 'subs-list' }
    },
    {
        id: 'editor-save',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        editor: true,
        target: 'editor-save',
        title: 'Abo speichern',
        body: '<p>Passt alles? Dann speichere das Abo. Ab jetzt lädt es neue Sendungen automatisch.</p>',
        nextLabel: 'Abo speichern →',
        nextAction: 'saveEditor',
        advanceOn: 'subscription-saved',
        skip: { label: 'Verwerfen', to: 'subs-list' },
        jumpOn: { 'editor-closed': 'subs-list' }
    },
    {
        id: 'subs-list',
        chapter: 'Erstes Abo',
        tab: 'subscriptions',
        target: 'subs-card',
        title: 'Deine Abos',
        body: '<p>Hier stehen alle Abos. Mit dem Schalter pausierst du ein Abo, 🔄 verarbeitet es sofort und ✏️ '
            + 'öffnet es zum Bearbeiten.</p>'
            + '<p>Abos laufen automatisch alle 6 Stunden (geplante Aufgabe <em>Mediathek Abo-Downloader</em>). '
            + 'Mit <strong>Downloads manuell starten</strong> geht es sofort los.</p>',
        backTo: 'subs-new'
    },
    {
        id: 'search',
        chapter: 'Suche',
        tab: 'search',
        target: 'search-form',
        title: 'Einzelne Sendungen suchen',
        body: '<p>Suche nach Titel, Thema oder Sender. Bei jedem Treffer kannst du ihn ▶ im Browser ansehen, '
            + '⬇ herunterladen oder mit ⬇⚙ eigene Download-Optionen wählen.</p>'
            + '<p>➕ macht aus der Suche oder einem Treffer ein Abo mit denselben Suchbegriffen.</p>'
    },
    {
        id: 'runs',
        chapter: 'Downloads & Logs',
        tab: 'runs',
        target: 'runs-card',
        title: 'Was die Abos gefunden haben',
        body: '<p>Hier siehst du, welches Abo gerade läuft und was die letzten Läufe ergeben haben. Klappst du ein Abo auf, '
            + 'steht bei jeder Sendung, ob sie geladen wird oder warum nicht.</p>'
    },
    {
        id: 'downloads',
        chapter: 'Downloads & Logs',
        tab: 'downloads',
        target: 'downloads-active',
        title: 'Downloads im Blick',
        body: '<p>Hier siehst du laufende Downloads und die Warteschlange, darunter den Verlauf.</p>'
    },
    {
        id: 'logs',
        chapter: 'Downloads & Logs',
        tab: 'logs',
        target: 'logs-card',
        title: 'Wenn etwas hakt',
        body: '<p>Hier liest du die Logs des Jellyfin-Servers, auf Wunsch nur die Einträge dieses Plugins. '
            + 'Für einen Fehlerbericht kannst du sie direkt kopieren.</p>'
    },
    {
        id: 'finish',
        chapter: 'Fertig',
        tab: 'search',
        target: 'tour-button',
        title: 'Du bist startklar 🎉',
        body: '<p>Das war\'s. Die Tour kannst du hier jederzeit wieder starten.</p>',
        nextLabel: 'Fertig'
    }
]
