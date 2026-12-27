<script setup>
import {ref, watch} from 'vue'
import { MS_PER_DAY_MINUS_ONE } from '../utils/Constants'
import ApiService from '../utils/ApiService'
import { splitLanguageCodes, joinLanguageCodes } from '../utils/LanguageCodes'

// Day names as the server stores them (System.DayOfWeek), shown Monday first.
const WEEKDAYS = [
    { value: 'Monday', label: 'Mo' },
    { value: 'Tuesday', label: 'Di' },
    { value: 'Wednesday', label: 'Mi' },
    { value: 'Thursday', label: 'Do' },
    { value: 'Friday', label: 'Fr' },
    { value: 'Saturday', label: 'Sa' },
    { value: 'Sunday', label: 'So' }
]

const props = defineProps({
    subscription: {
        type: Object,
        default: null
    }
})

const emit = defineEmits(['save', 'cancel'])

const editedSub = ref(null)
const activeTab = ref('basic')
// Text of the language field; split into a list when saving
const audioLanguagesText = ref('')

// Download quality dropdown options (heights are stored as int on the backend).
const heightOptions = [
  { value: '2160', label: '2160p (4K)' },
  { value: '1440', label: '1440p (QHD)' },
  { value: '1080', label: '1080p (FullHD)' },
  { value: '720', label: '720p (HD)' },
  { value: '480', label: '480p (SD)' },
  { value: '360', label: '360p' },
  { value: '240', label: '240p' },
  { value: '144', label: '144p' }
]

const availableChannels = ref([])
const availableTopics = ref([])

const Dashboard = window.Dashboard ?? null

async function loadAutocompleteData() {
    try {
        const [channels, topics] = await Promise.all([
            ApiService.getChannels(),
            ApiService.getTopics()
        ])
        availableChannels.value = channels || []
        availableTopics.value = topics || []
    } catch (e) {
        console.error('Failed to load autocomplete data', e)
    }
}

loadAutocompleteData()

// Not deep: the list behind the editor updates its subscriptions when a run ends. That must not discard what was entered here.
watch(() => props.subscription, (newVal) => {
    if (newVal) {
        // Deep copy
        const copy = JSON.parse(JSON.stringify(newVal))
        // Ensure nested objects are initialized to prevent template crashes
        copy.Search = copy.Search || {}
        copy.Search.Criteria = copy.Search.Criteria || []
        copy.Download = copy.Download || {}
        copy.Series = copy.Series || {}
        copy.Metadata = copy.Metadata || {}
        copy.Accessibility = copy.Accessibility || {}
        // Normalize quality settings for subscriptions created before the new options existed
        copy.Download.MinHeight = copy.Download.MinHeight ?? null
        copy.Download.MaxHeight = copy.Download.MaxHeight ?? null
        copy.Download.SelectionOrder = copy.Download.SelectionOrder || 'HighestToLowest'
        copy.Download.StrictResolution = copy.Download.StrictResolution ?? false
        copy.Download.SkipVideoQualityProbing = copy.Download.SkipVideoQualityProbing ?? true
        copy.Download.SelectedAudioLanguages = splitLanguageCodes(joinLanguageCodes(copy.Download.SelectedAudioLanguages))
        audioLanguagesText.value = joinLanguageCodes(copy.Download.SelectedAudioLanguages)
        copy.Download.SearchArteLanguages = copy.Download.SearchArteLanguages ?? false
        copy.Download.SearchArdVersions = copy.Download.SearchArdVersions ?? false
        copy.Download.SearchZdfVersions = copy.Download.SearchZdfVersions ?? false
        copy.Download.SearchKikaSeasons = copy.Download.SearchKikaSeasons ?? false
        copy.Download.SubtitleLanguages = copy.Download.SubtitleLanguages || 'GermanAndAudio'
        copy.Accessibility.AllowClearLanguage = copy.Accessibility.AllowClearLanguage ?? false
        copy.Search.BroadcastWeekdays = copy.Search.BroadcastWeekdays ?? []
        copy.Metadata.TitleRemovals = copy.Metadata.TitleRemovals ?? ''
        copy.Metadata.ThreeDigitEpisodeNumbers = copy.Metadata.ThreeDigitEpisodeNumbers ?? false
        copy.Metadata.FileNameSuffix = copy.Metadata.FileNameSuffix ?? ''
        editedSub.value = copy
        // Reset active tab when a new subscription is opened
        activeTab.value = 'basic'
    } else {
        editedSub.value = null
    }
}, {immediate: true})

function addQuery() {
    editedSub.value.Search.Criteria.push({
        Fields: ['Title', 'Topic'],
        Query: '',
        IsExclude: false
    })
}

function removeQuery(index) {
    editedSub.value.Search.Criteria.splice(index, 1)
}

function toggleField(query, field) {
    const index = query.Fields.indexOf(field)
    if (index > -1) {
        if (query.Fields.length > 1) {
            query.Fields.splice(index, 1)
        }
    } else {
        query.Fields.push(field)
    }
}

async function save() {
    editedSub.value.Download.SelectedAudioLanguages = splitLanguageCodes(audioLanguagesText.value)
    emit('save', editedSub.value)
}

function cancel() {
    emit('cancel')
}

function selectPath() {
    if (!Dashboard) return
    const picker = new Dashboard.DirectoryBrowser()
    picker.show({
        header: 'Abo Pfad wählen',
        includeDirectories: true,
        includeFiles: false,
        callback: (path) => {
            if (path) {
                editedSub.value.Download.DownloadPath = path
            }
            picker.close()
        }
    })
}

// Utility to format date for input[type=date]
function formatDate(dateStr) {
    if (!dateStr) return ''
    return dateStr.split('T')[0]
}

function updateDate(target, field, value) {
    if (!value) {
        target[field] = null
        return
    }
    let date = new Date(value)
    if (field === 'MaxBroadcastDate') {
        date = new Date(date.getTime() + MS_PER_DAY_MINUS_ONE)
    }
    target[field] = date.toISOString()
}
</script>

<template>
    <div v-if="editedSub" class="editor-overlay">
        <div class="editor-modal card">
            <header class="editor-header">
                <h2>{{ editedSub.Id ? 'Abonnement bearbeiten' : 'Neues Abonnement' }}</h2>
                <div class="header-actions">
                    <button @click="cancel" class="btn-icon">✕</button>
                </div>
            </header>

            <div class="editor-tabs">
                <button class="tab-btn" :class="{ active: activeTab === 'basic' }" @click="activeTab = 'basic'" data-tour="editor-tab-basic">Allgemein</button>
                <button class="tab-btn" :class="{ active: activeTab === 'search' }" @click="activeTab = 'search'" data-tour="editor-tab-search">Suche</button>
                <button class="tab-btn" :class="{ active: activeTab === 'download' }" @click="activeTab = 'download'" data-tour="editor-tab-download">Download</button>
                <button class="tab-btn" :class="{ active: activeTab === 'series' }" @click="activeTab = 'series'" data-tour="editor-tab-series">Serien</button>
                <button class="tab-btn" :class="{ active: activeTab === 'metadata' }" @click="activeTab = 'metadata'" data-tour="editor-tab-metadata">Metadaten</button>
                <button class="tab-btn" :class="{ active: activeTab === 'accessibility' }" @click="activeTab = 'accessibility'" data-tour="editor-tab-accessibility">Barrierefreiheit</button>
            </div>

            <div class="editor-content">
                <!-- Allgemein Tab -->
                <div v-if="activeTab === 'basic'" class="tab-pane" data-tour="editor-basic">
                    <div class="field">
                        <label>Name (Serienname)</label>
                        <input v-model="editedSub.Name" type="text" class="field-input" placeholder="z.B. Tatort" required>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.IsEnabled" type="checkbox"> Aktiviert
                        </label>
                    </div>

                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.IsVirtual" type="checkbox"> Virtuell (nur Kanal, kein Download)
                        </label>
                        <p class="field-desc">Sendungen werden nicht heruntergeladen und es werden keine STRMs erstellt. Stattdessen erscheinen sie im Jellyfin-Kanal und werden direkt aus der Mediathek gestreamt.</p>
                    </div>

                    <div class="checkbox-field" hidden>
                        <label>
                            <input v-model="editedSub.IgnoreLocalFiles" type="checkbox"> Lokale Dateien ignorieren
                        </label>
                        <p class="field-desc">Erzwingt den Download, auch wenn die Datei bereits lokal existiert.</p>
                    </div>
                    <div class="checkbox-field" hidden>
                        <label>
                            <input v-model="editedSub.IgnoreHistory" type="checkbox"> Download-Verlauf ignorieren
                        </label>
                        <p class="field-desc">Erzwingt den Download, auch wenn die Sendung bereits früher geladen wurde.</p>
                    </div>
                </div>

                <!-- Suche Tab -->
                <div v-if="activeTab === 'search'" class="tab-pane">
                    <div data-tour="editor-criteria">
                    <h3>Suchanfragen</h3>
                    <div v-for="(query, idx) in editedSub.Search.Criteria" :key="idx" class="query-row">
                        <div class="query-fields">
                            <button
                                v-for="f in ['Title', 'Topic', 'Description', 'Channel']"
                                :key="f"
                                @click="toggleField(query, f)"
                                class="field-tag"
                                :class="{ active: query.Fields.includes(f) }"
                            >
                                {{ f === 'Title' ? 'Titel' : f === 'Topic' ? 'Thema' : f === 'Description' ? 'Beschreibung' : 'Sender' }}
                            </button>
                        </div>
                        <div class="query-input-row">
                            <input
                                v-model="query.Query"
                                type="text"
                                class="field-input"
                                :placeholder="query.IsExclude ? 'Ausschließen...' : 'Suchen...'"
                                :list="query.Fields.includes('Channel') && !query.Fields.includes('Topic') ? 'sub-channels' : (query.Fields.includes('Topic') ? 'sub-topics' : null)"
                            >
                            <button @click="query.IsExclude = !query.IsExclude" class="btn-small" :class="{ 'btn-danger': query.IsExclude }">
                                {{ query.IsExclude ? 'NICHT' : 'SUCHE' }}
                            </button>
                            <button @click="removeQuery(idx)" class="btn-icon">🗑️</button>
                        </div>
                    </div>
                    <datalist id="sub-channels">
                        <option v-for="channel in availableChannels" :key="channel" :value="channel" />
                    </datalist>
                    <datalist id="sub-topics">
                        <option v-for="topic in availableTopics" :key="topic" :value="topic" />
                    </datalist>
                    <button @click="addQuery" class="btn btn-secondary">Anfrage hinzufügen</button>
                    </div>

                    <hr>
                    <div class="grid-2">
                        <div class="field">
                            <label>Min. Dauer (Minuten)</label>
                            <input v-model="editedSub.Search.MinDurationMinutes" type="number" class="field-input">
                        </div>
                        <div class="field">
                            <label>Max. Dauer (Minuten)</label>
                            <input v-model="editedSub.Search.MaxDurationMinutes" type="number" class="field-input">
                        </div>
                    </div>
                    <div class="grid-2">
                        <div class="field">
                            <label>Min. Sendedatum</label>
                            <input :value="formatDate(editedSub.Search.MinBroadcastDate)" @input="updateDate(editedSub.Search, 'MinBroadcastDate', $event.target.value)" type="date" class="field-input">
                        </div>
                        <div class="field">
                            <label>Max. Sendedatum</label>
                            <input :value="formatDate(editedSub.Search.MaxBroadcastDate)" @input="updateDate(editedSub.Search, 'MaxBroadcastDate', $event.target.value)" type="date" class="field-input">
                        </div>
                    </div>
                    <div class="field">
                        <label>Nur an diesen Wochentagen gesendet</label>
                        <div class="weekday-options">
                            <label v-for="day in WEEKDAYS" :key="day.value" class="weekday-option">
                                <input v-model="editedSub.Search.BroadcastWeekdays" type="checkbox" :value="day.value"> {{ day.label }}
                            </label>
                        </div>
                        <p class="field-desc">Lädt nur Sendungen, die an einem der gewählten Tage gesendet wurden (deutsche Zeit) – z.B. Mo–Fr für tägliche Sendungen, deren Wochenend-Termine Wiederholungen sind. Keiner gewählt: alle Tage.</p>
                    </div>
                </div>

                <!-- Download Tab -->
                <div v-if="activeTab === 'download'" class="tab-pane">
                    <div data-tour="editor-download-main">
                    <div class="field">
                        <label>Download Pfad (Optional)</label>
                        <div class="input-with-btn">
                            <input v-model="editedSub.Download.DownloadPath" type="text" class="field-input" placeholder="Wenn leer werden die Standardpfade verwendet">
                            <button @click="selectPath" class="btn btn-secondary">Wählen</button>
                        </div>
                        <p class="field-desc">Leer lassen, um den Standardpfad zu nutzen. Bei Serien wird automatisch ein Unterordner mit dem Abo-Namen erstellt. Bei Filmen wird ein Unterordner mit dem Abo-Namen nur erstellt, wenn die Option "Ordner für das Thema erstellen" in den Einstellungen aktiviert ist.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.UseStreamingUrlFiles" type="checkbox"> Streaming-URL-Dateien (.strm) verwenden
                        </label>
                        <p class="field-desc">Verwendet Streaming-URL-Dateien (.strm) anstelle des Herunterladens der tatsächlichen Videodateien. Es werden keine Videodateien gespeichert, die Videos werden von ARD/ZDF direkt gestreamt. Untertitel sind hiervon nicht betroffen.</p>
                    </div>
                    </div>
                    <div v-if="!editedSub.Download.UseStreamingUrlFiles" class="sub-options">
                        <div class="checkbox-field">
                            <label>
                                <input v-model="editedSub.Download.DownloadFullVideoForSecondaryAudio" type="checkbox"> Vollständiges Video für sekundäre Audiosprachen herunterladen
                            </label>
                            <p class="field-desc">Wenn aktiviert, wird das vollständige Video heruntergeladen, auch wenn es eine andere Audiosprache als Deutsch enthält. Andernfalls wird nur die Audiospur dieser Sprache extrahiert. Gibt es keine deutsche Fassung, kommt das Original immer mit Bild. Bei arte kommt das ganze Video auch, wenn das Abo Deutsch nicht will oder eine Sprache einen eigenen Schnitt hat.</p>
                        </div>
                    </div>
                    <div class="field">
                        <label>Nur diese Sprachen laden</label>
                        <input v-model="audioLanguagesText" type="text" class="field-input" placeholder="z.B. deu, eng">
                        <p class="field-desc">ISO-Codes mit Komma getrennt (<code>deu</code>, <code>eng</code>, <code>fra</code> …; <code>de</code>/<code>en</code> gehen auch). Fassungen in anderen Sprachen werden übersprungen – auch deutsche, wenn <code>deu</code> fehlt. Originalfassungen ohne bekannte Sprache haben den Code <code>und</code>. Fragt das Abo den Sender ab, steht er für das Original in jeder Sprache. Leer: alle Sprachen.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.SearchArteLanguages" type="checkbox"> Sprachen bei arte abfragen
                        </label>
                        <p class="field-desc">Fragt bei Sendungen von arte direkt dort nach allen Fassungen. Eine Suche auf <code>ARTE.DE</code> reicht dann für alle Sprachen, das Bild hat keine eingebrannten Untertitel, und Originalfassungen bekommen ihre echte Sprache, z. B. <code>nor</code>. Welche Sprachen geladen werden, steht im Feld darüber. Antwortet arte gerade nicht, warten die Sendungen auf den nächsten Lauf. Bei einem Abo, das bisher fremdsprachige Seiten von arte durchsucht hat, heißen neue Dateien danach wie auf der deutschen Seite und passen nicht mehr zu den schon geladenen Videos.</p>
                    </div>
                    <div v-if="editedSub.Download.SearchArteLanguages" class="field">
                        <label>Untertitel von arte</label>
                        <select v-model="editedSub.Download.SubtitleLanguages" class="field-select">
                            <option value="GermanAndAudio">Deutsch und die Sprachen der Tonspuren</option>
                            <option value="German">Nur Deutsch</option>
                            <option value="All">Alle Sprachen</option>
                        </select>
                        <p class="field-desc">Lädt normale Untertitel, die für Hörgeschädigte (<code>.sdh</code>) und die für fremdsprachige Stellen (<code>.forced</code>), wenn in den Einstellungen „Untertitel herunterladen“ an ist. Manche Sendungen haben über 20 Sprachen.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.SearchArdVersions" type="checkbox"> Fassungen bei der ARD abfragen
                        </label>
                        <p class="field-desc">Fragt bei Sendungen der ARD Mediathek direkt dort nach allen Fassungen. Ein Treffer reicht dann für das normale Video, den Originalton, die Audiodeskription, die klare Sprache und die Gebärdensprache, und Originalfassungen bekommen ihre echte Sprache, z. B. <code>eng</code>. Trailer, Making-ofs und anderes Bonusmaterial erkennt das Abo ebenfalls daran, und viele Filme. Welche Fassungen geladen werden, stellen Sie wie bisher ein.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.SearchZdfVersions" type="checkbox"> Fassungen beim ZDF abfragen
                        </label>
                        <p class="field-desc">Fragt bei Sendungen des ZDF und teils von 3sat direkt beim ZDF nach allen Fassungen. Ein Treffer reicht dann für das normale Video, den Originalton mit seiner echten Sprache und die Audiodeskription. Filme erkennt das Abo ebenfalls daran. Die Gebärdensprache kommt weiter nur, wenn die Suche sie findet. Welche Fassungen geladen werden, stellen Sie wie bisher ein.</p>
                    </div>
                    <div v-if="editedSub.Download.SearchArteLanguages || editedSub.Download.SearchArdVersions || editedSub.Download.SearchZdfVersions" class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.DownloadAgeRestrictedByDay" type="checkbox"> Sendungen mit Altersfreigabe auch tagsüber laden
                        </label>
                        <p class="field-desc">arte, ARD und ZDF geben Sendungen ab 16 nur von 22 bis 6 Uhr frei, das ZDF auch solche ab 12 erst ab 20 Uhr. Ist die Einstellung aus, überspringt das Abo sie tagsüber und lädt sie, wenn die geplante Aufgabe „Mediathek Abo-Downloader“ in dieser Zeit läuft. Ist sie an, lädt es tagsüber das, was MediathekView nennt. Originalfassungen haben dann keine bekannte Sprache (<code>und</code>).</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.SearchKikaSeasons" type="checkbox"> Staffel und Folge bei KiKA abfragen
                        </label>
                        <p class="field-desc">In MediathekView haben Sendungen von KiKA keine Staffel, und viele zählen ihre Folgen über alle Staffeln hinweg. Das Abo fragt KiKA nach der Staffel und rechnet die Nummer um: Aus „149. Böller-Alarm“ wird <code>S12E06 - Böller-Alarm</code>. Lässt sie sich nicht sicher bestimmen, bleibt die Folge, wie sie ist. Nach dem Einschalten heißen neue Folgen anders als die vorhandenen.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.AlwaysCreateSubfolder" type="checkbox"> Unterordner für dieses Abo erstellen
                        </label>
                        <p class="field-desc">Erstellt immer einen Unterordner mit dem Namen des Abonnements, auch wenn es sich um Filme handelt und die globale Einstellung "Beim Film Downloads Ordner für das Thema erstellen" deaktiviert ist.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.EnhancedDuplicateDetection" type="checkbox"> Erweiterte Duplikaterkennung
                        </label>
                        <p class="field-desc">Scannt das Zielverzeichnis nach vorhandenen Dateien mit passenden SxxExx-Mustern (oder absoluter Nummerierung), um doppelte Downloads zu vermeiden (auch bei abweichenden Dateinamen).</p>
                    </div>
                    <div class="field">
                        <label class="field-label">Bevorzugte Reihenfolge</label>
                        <select v-model="editedSub.Download.SelectionOrder" class="field-select">
                            <option value="HighestToLowest">Höchste Qualität zuerst</option>
                            <option value="LowestToHighest">Niedrigste Qualität zuerst</option>
                        </select>
                        <p class="field-desc">Legt fest, welche der zulässigen Auflösungen bevorzugt wird. Die Auflösung wird für jeden Stream per ffmpeg ermittelt.</p>
                    </div>
                    <div class="grid-2">
                        <div class="field">
                            <label class="field-label">Minimale Auflösung</label>
                            <select v-model="editedSub.Download.MinHeight" class="field-select">
                                <option :value="null">Kein Limit</option>
                                <option v-for="opt in heightOptions" :key="'min-' + opt.value" :value="parseInt(opt.value)">{{ opt.label }}</option>
                            </select>
                            <p class="field-desc">Streams mit einer kleineren Auflösung werden übersprungen.</p>
                        </div>
                        <div class="field">
                            <label class="field-label">Maximale Auflösung</label>
                            <select v-model="editedSub.Download.MaxHeight" class="field-select">
                                <option :value="null">Kein Limit</option>
                                <option v-for="opt in heightOptions" :key="'max-' + opt.value" :value="parseInt(opt.value)">{{ opt.label }}</option>
                            </select>
                            <p class="field-desc">Streams mit einer größeren Auflösung werden übersprungen (z.B. 720p wählen, um 1080p zu vermeiden). 4K gibt es bisher nur beim ZDF, immer mit HDR und nur mit „Fassungen beim ZDF abfragen“. Verlangsamt den Scan leicht, da jeder Stream geprüft werden muss.</p>
                        </div>
                    </div>
                    <div v-if="editedSub.Download.MinHeight !== null || editedSub.Download.MaxHeight !== null" class="sub-options">
                        <div class="checkbox-field">
                            <label>
                                <input v-model="editedSub.Download.StrictResolution" type="checkbox"> Streng
                            </label>
                            <p class="field-desc">Wenn aktiviert, werden Streams ohne ermittelbare Auflösung übersprungen. Andernfalls wird bei fehlender Auflösung eine Schätzung anhand der Ziel-Qualität (2160p/1080p/720p/480p) verwendet.</p>
                        </div>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Download.SkipVideoQualityProbing" type="checkbox"> Auflösung-Prüfung überspringen (schnelleres Einreihen)
                        </label>
                        <p class="field-desc">Vertraut der von der API geschätzten Qualität statt jedes Video per ffprobe zu prüfen — deutlich schnelleres Einreihen. Min-/Max-Height-Filter arbeiten dann mit Schätzwerten (4K=2160, HD=1080, Mitte=720, Niedrig=480).</p>
                    </div>
                </div>

                <!-- Serien Tab -->
                <div v-if="activeTab === 'series'" class="tab-pane">
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Series.EnforceSeriesParsing" type="checkbox"> Nur Serien herunterladen
                        </label>
                        <p class="field-desc">Nur Videos herunterladen, die als Folge erkannt werden: mit Staffel und Folge, mit fortlaufender Nummer („Folge 5“) oder mit Datum.</p>
                    </div>
                    <div v-if="!editedSub.Series.EnforceSeriesParsing" class="sub-options">
                        <div class="checkbox-field">
                            <label>
                                <input v-model="editedSub.Series.TreatNonEpisodesAsExtras" type="checkbox"> Nicht Episoden als Extras behandeln
                            </label>
                            <p class="field-desc">Nicht als Episoden erkannte Videos als Extras behandeln.</p>
                        </div>
                        <div v-if="editedSub.Series.TreatNonEpisodesAsExtras" class="sub-options">
                            <div class="checkbox-field">
                                <label><input v-model="editedSub.Series.SaveTrailers" type="checkbox"> Trailer speichern</label>
                                <p class="field-desc">Trailer werden gespeichert.</p>
                            </div>
                            <div class="checkbox-field">
                                <label><input v-model="editedSub.Series.SaveInterviews" type="checkbox"> Interviews speichern</label>
                                <p class="field-desc">Interviews werden gespeichert.</p>
                            </div>
                            <div class="checkbox-field">
                                <label><input v-model="editedSub.Series.SaveGenericExtras" type="checkbox"> Generische Extras speichern</label>
                                <p class="field-desc">Alle anderen Extras (nicht Trailer/Interviews) werden gespeichert.</p>
                            </div>
                            <div class="checkbox-field">
                                <label><input v-model="editedSub.Series.SaveExtrasAsStrm" type="checkbox"> Extras als Stream (.strm) speichern</label>
                                <p class="field-desc">Extras werden als .strm Dateien gespeichert (spart Speicherplatz).</p>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- Metadaten Tab -->
                <div v-if="activeTab === 'metadata'" class="tab-pane">
                    <div class="field">
                        <label>Originalsprache (ISO Code, z.B. 'eng')</label>
                        <input v-model="editedSub.Metadata.OriginalLanguage" type="text" class="field-input" placeholder="z.B. eng oder fra">
                        <p class="field-desc">Falls gesetzt, wird dieser Sprachcode verwendet, wenn der Inhalt als Originalversion (OV/OmU) erkannt wird (statt 'und').</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Metadata.CreateNfo" type="checkbox"> NFO Dateien erstellen
                        </label>
                        <p class="field-desc">Erstellt eine .nfo Datei mit Metadaten (Beschreibung, Episodennummer) neben der Videodatei.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Metadata.AppendDateToTitle" type="checkbox"> Datum an Titel anhängen
                        </label>
                        <p class="field-desc">Hängt das Sendedatum an den Titel an (z.B. "Titel - 2026-01-01") und erzwingt die Erkennung als Serie. Nützlich für Sendungen wie "Tagesschau in 100 Sekunden", die kein Release-Datum im Titel haben.</p>
                    </div>
                    <div v-if="editedSub.Metadata.AppendDateToTitle" class="sub-options">
                        <div class="checkbox-field">
                            <label>
                                <input v-model="editedSub.Metadata.AppendTimeToTitle" type="checkbox"> Uhrzeit an Titel anhängen
                            </label>
                            <p class="field-desc">Hängt die Uhrzeit an den Titel an (z.B. "Titel - 2026-01-01 20-00").</p>
                        </div>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Metadata.KeepOriginalTitle" type="checkbox"> Originaltitel beibehalten
                        </label>
                        <p class="field-desc">Behält den Originaltitel bei und entfernt keine Informationen wie (AD), Gebärdensprache oder Episodennummern aus dem Titel.</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Metadata.ThreeDigitEpisodeNumbers" type="checkbox"> Episodennummer dreistellig
                        </label>
                        <p class="field-desc">Dateinamen mit <code>S2026E005</code> statt <code>S2026E05</code> – für Sendungen mit mehr als 99 Folgen pro Staffel.</p>
                    </div>
                    <div v-if="!editedSub.Metadata.KeepOriginalTitle" class="field">
                        <label class="field-label">Aus dem Titel entfernen</label>
                        <textarea v-model="editedSub.Metadata.TitleRemovals" class="field-input" rows="3" placeholder="z.B. Die Trödel-Show mit Horst Lichter"></textarea>
                        <p class="field-desc">Entfernt den Text <strong>nur aus dem Titel, den Jellyfin anzeigt</strong> (in der .nfo und in den Metadaten der Datei). Der Dateiname ist davon nicht betroffen und behält den Titel so, wie der Sender ihn liefert. Ein Eintrag pro Zeile; der Text wird samt Trennzeichen (" - ", " | ", ": ") entfernt, Groß-/Kleinschreibung egal. Gilt für neue Downloads.</p>
                    </div>
                    <div class="field">
                        <label class="field-label">Zusatz am Dateinamen</label>
                        <input v-model="editedSub.Metadata.FileNameSuffix" type="text" class="field-input" placeholder="z.B.  - Die Trödel-Show mit Horst Lichter">
                        <p class="field-desc">Wird <strong>nur an den Dateinamen</strong> angehängt, nie an den Titel in der .nfo – so enden alle Dateinamen gleich. Endet der Titel schon mit diesem Text, wird er nicht noch einmal angehängt. Leerzeichen und Trennzeichen am Anfang gehören zum Zusatz, z.B. <code> - Die Trödel-Show mit Horst Lichter</code>.</p>
                    </div>
                </div>

                <!-- Barrierefreiheit Tab -->
                <div v-if="activeTab === 'accessibility'" class="tab-pane">
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Accessibility.AllowAudioDescription" type="checkbox"> Versionen mit Audiodeskription herunterladen
                        </label>
                        <p class="field-desc">Lädt auch Inhalte mit Audiodeskription herunter (sofern verfügbar).</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Accessibility.AllowSignLanguage" type="checkbox"> Versionen mit Gebärdensprache herunterladen
                        </label>
                        <p class="field-desc">Lädt auch Inhalte mit Gebärdensprache herunter. (sofern verfügbar).</p>
                    </div>
                    <div class="checkbox-field">
                        <label>
                            <input v-model="editedSub.Accessibility.AllowClearLanguage" type="checkbox"> Versionen in klarer Sprache herunterladen
                        </label>
                        <p class="field-desc">Lädt auch Fassungen in klarer Sprache – wie die Audiodeskription als zusätzliche Tonspur (<code>Titel.[KS].deu.mka</code>).</p>
                    </div>
                </div>
            </div>

            <footer class="editor-footer">
                <button @click="cancel" class="btn btn-secondary">Abbrechen</button>
                <button @click="$emit('test', editedSub)" class="btn btn-secondary" data-tour="editor-test">Abo prüfen (Dry Run)</button>
                <button @click="save" class="btn btn-primary" data-tour="editor-save">Abo Speichern</button>
            </footer>
        </div>
    </div>
</template>

<style scoped>
.editor-overlay {
    position: fixed;
    top: 0;
    left: 0;
    width: 100%;
    height: 100%;
    background: rgba(0, 0, 0, 0.8);
    display: flex;
    justify-content: center;
    align-items: center;
    z-index: 9999;
    padding: 20px;
}

.editor-modal {
    width: 100%;
    max-width: 800px;
    height: 80vh;
    min-height: 500px;
    display: flex;
    flex-direction: column;
    overflow: hidden;
}

.editor-header {
    padding: 20px;
    border-bottom: 1px solid #3f3f46;
    display: flex;
    justify-content: space-between;
    align-items: center;
}

.editor-tabs {
    display: flex;
    background: #27272a;
    border-bottom: 1px solid #3f3f46;
    overflow-x: auto;
}

.editor-content {
    padding: 20px;
    overflow-y: auto;
    flex: 1;
}

.editor-footer {
    padding: 20px;
    border-top: 1px solid #3f3f46;
    display: flex;
    justify-content: flex-end;
    gap: 15px;
}

.tab-btn {
    padding: 12px 20px;
    background: none;
    border: none;
    color: #a1a1aa;
    cursor: pointer;
    white-space: nowrap;
}

.tab-btn.active {
    color: #7c3aed;
    background: #18181b;
    border-bottom: 2px solid #7c3aed;
}

.grid-2 {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 20px;
}

.query-row {
    background: #27272a;
    padding: 15px;
    border-radius: 8px;
    margin-bottom: 15px;
    border: 1px solid #3f3f46;
}

.query-fields {
    display: flex;
    gap: 8px;
    margin-bottom: 10px;
}

.field-tag {
    padding: 4px 10px;
    border-radius: 12px;
    background: #3f3f46;
    border: none;
    color: #a1a1aa;
    font-size: 0.75rem;
    cursor: pointer;
}

.field-tag.active {
    background: #7c3aed;
    color: white;
}

.query-input-row {
    display: flex;
    gap: 10px;
    align-items: center;
}

.input-with-btn {
    display: flex;
    gap: 10px;
}

.sub-options {
    margin-left: 25px;
    border-left: 2px solid #3f3f46;
    padding-left: 15px;
    margin-top: 10px;
    margin-bottom: 10px;
}

.btn-small {
    padding: 5px 10px;
    border-radius: 4px;
    border: 1px solid #3f3f46;
    background: #27272a;
    color: white;
    cursor: pointer;
    font-size: 0.75rem;
}

.btn-danger {
    background: #ef4444;
    border-color: #ef4444;
}
.weekday-options {
    display: flex;
    flex-wrap: wrap;
    gap: 0.75em;
}

.weekday-option {
    display: inline-flex;
    align-items: center;
    gap: 0.25em;
}
</style>
