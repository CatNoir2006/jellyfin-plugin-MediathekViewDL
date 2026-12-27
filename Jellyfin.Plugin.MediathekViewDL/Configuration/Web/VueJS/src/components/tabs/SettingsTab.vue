<script setup>
import { ref, computed, onMounted } from 'vue'
import ApiService from "../../utils/ApiService.js";

const Dashboard = window.Dashboard ?? null
const PLUGIN_ID = 'a31b415a-5264-419d-b152-8c8192a54994'
const PLUGIN_NAME = 'MediathekViewDL'

const emit = defineEmits(['config-saved'])

// --- State ---
const loading = ref(false)
const loadFailed = ref(false)
const saving = ref(false)
const lastRun = ref(null)

// Paths
const useTopicForMoviePath = ref(false)
const defaultDownloadPath = ref('')
const subscriptionShowPath = ref('')
const subscriptionMoviePath = ref('')
const manualShowPath = ref('')
const manualMoviePath = ref('')
const tempDownloadPath = ref('')

// Download
const downloadSubtitles = ref(false)
const readRate = ref(0)
const maxParallelDownloads = ref(1)
const scanLibraryAfterDownload = ref(true)
const minFreeDiskSpaceMiB = ref('')

// Search
const fetchStreamSizes = ref(false)
const searchInFutureBroadcasts = ref(false)
const searchPageSize = ref(500)
const searchMaxPages = ref(10)

// Network
const allowUnknownDomains = ref(false)
const allowHttp = ref(false)
const apiBaseUrl = ref('')
const zappApiBaseUrl = ref('')
const testingZappConnection = ref(false)
const zappConnectionTestResult = ref(null)
const testingConnection = ref(false)
const connectionTestResult = ref(null)

// Subscription Defaults - Search
const defMinDuration = ref('')
const defMaxDuration = ref('')

// Subscription Defaults - Download
const defUseStreamingUrlFiles = ref(false)
const defDownloadFullVideoSecondaryAudio = ref(false)
const defAlwaysCreateSubfolder = ref(false)
const defEnhancedDuplicateDetection = ref(false)
const defSearchArteLanguages = ref(true)
const defSearchArdVersions = ref(true)
const defSearchZdfVersions = ref(true)
const defSearchKikaSeasons = ref(true)
const defSubtitleLanguages = ref('GermanAndAudio')
const defMinHeight = ref('')
const defMaxHeight = ref('')
const defSelectionOrder = ref('HighestToLowest')
const defStrictResolution = ref(false)
const defSkipVideoQualityProbing = ref(true)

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

// Subscription Defaults - Series
const defEnforceSeries = ref(false)
const defTreatNonEpisodesAsExtras = ref(false)
const defSaveExtrasAsStrm = ref(false)
const defSaveTrailers = ref(true)
const defSaveInterviews = ref(true)
const defSaveGenericExtras = ref(true)

// Subscription Defaults - Metadata
const defOriginalLanguage = ref('')
const defCreateNfo = ref(false)
const defAppendDateToTitle = ref(false)
const defKeepOriginalTitle = ref(false)
const defAppendTimeToTitle = ref(false)

// Subscription Defaults - Accessibility
const defAllowAudioDesc = ref(false)
const defAllowSignLanguage = ref(false)
const defAllowClearLanguage = ref(false)

// Live TV (Zapp tuner / guide provider already registered in Jellyfin?)
const zappTunerActive = ref(false)
const zappGuideActive = ref(false)

// Pictures: '' is the largest there is
const pictureMaxSize = ref('')

// Maintenance
const enableStrmCleanup = ref(false)
const allowDownloadOnUnknownDiskSpace = ref(false)

// Computed
const searchTotalItems = computed(() => {
  // MediathekView sends at most 1000 at once, and answers no further than 10,000.
  const ps = Math.min(parseInt(searchPageSize.value) || 0, 1000)
  const mp = parseInt(searchMaxPages.value) || 0
  return Math.min(ps * mp, 10000)
})

// --- API ---
async function loadConfig() {
  loading.value = true
  loadFailed.value = false
  try {
    const config = await ApiService.getPluginConfig(PLUGIN_ID)

    lastRun.value = config.LastRun ? new Date(config.LastRun).toLocaleString() : 'Noch nie'

    // Paths
    useTopicForMoviePath.value = config.Paths?.UseTopicForMoviePath ?? false
    defaultDownloadPath.value = config.Paths?.DefaultDownloadPath ?? ''
    subscriptionShowPath.value = config.Paths?.DefaultSubscriptionShowPath ?? ''
    subscriptionMoviePath.value = config.Paths?.DefaultSubscriptionMoviePath ?? ''
    manualShowPath.value = config.Paths?.DefaultManualShowPath ?? ''
    manualMoviePath.value = config.Paths?.DefaultManualMoviePath ?? ''
    tempDownloadPath.value = config.Paths?.TempDownloadPath ?? ''

    // Download
    downloadSubtitles.value = config.Download?.DownloadSubtitles ?? false
    readRate.value = config.Download?.ReadRate ?? 0
    maxParallelDownloads.value = config.Download?.MaxParallelDownloads ?? 1
    scanLibraryAfterDownload.value = config.Download?.ScanLibraryAfterDownload ?? true
    minFreeDiskSpaceMiB.value = config.Download?.MinFreeDiskSpaceBytes
      ? (config.Download.MinFreeDiskSpaceBytes / (1024 * 1024)).toString()
      : ''

    // Search
    fetchStreamSizes.value = config.Search?.FetchStreamSizes ?? false
    searchInFutureBroadcasts.value = config.Search?.SearchInFutureBroadcasts ?? false
    searchPageSize.value = config.Search?.PageSize ?? 500
    searchMaxPages.value = config.Search?.MaxPages ?? 10

    // Network
    allowUnknownDomains.value = config.Network?.AllowUnknownDomains ?? false
    allowHttp.value = config.Network?.AllowHttp ?? false
    apiBaseUrl.value = config.Network?.ApiBaseUrl ?? ''
    zappApiBaseUrl.value = config.Network?.ZappApiBaseUrl ?? ''

    // Maintenance
    pictureMaxSize.value = config.Pictures?.MaxSize ?? ''
    enableStrmCleanup.value = config.Maintenance?.EnableStrmCleanup ?? false
    allowDownloadOnUnknownDiskSpace.value = config.Maintenance?.AllowDownloadOnUnknownDiskSpace ?? false

    // Subscription Defaults
    const def = config.SubscriptionDefaults ?? {}
    const defDl = def.DownloadSettings ?? {}
    const defSearch = def.SearchSettings ?? {}
    const defSeries = def.SeriesSettings ?? {}
    const defMeta = def.MetadataSettings ?? {}
    const defAccess = def.AccessibilitySettings ?? {}

    defMinDuration.value = defSearch.MinDurationMinutes ?? ''
    defMaxDuration.value = defSearch.MaxDurationMinutes ?? ''

    defUseStreamingUrlFiles.value = defDl.UseStreamingUrlFiles ?? false
    defDownloadFullVideoSecondaryAudio.value = defDl.DownloadFullVideoForSecondaryAudio ?? false
    defAlwaysCreateSubfolder.value = defDl.AlwaysCreateSubfolder ?? false
    defEnhancedDuplicateDetection.value = defDl.EnhancedDuplicateDetection ?? false
    defSearchArteLanguages.value = defDl.SearchArteLanguages ?? true
    defSearchArdVersions.value = defDl.SearchArdVersions ?? true
    defSearchZdfVersions.value = defDl.SearchZdfVersions ?? true
    defSearchKikaSeasons.value = defDl.SearchKikaSeasons ?? true
    defSubtitleLanguages.value = defDl.SubtitleLanguages || 'GermanAndAudio'
    defMinHeight.value = defDl.MinHeight ?? ''
    defMaxHeight.value = defDl.MaxHeight ?? ''
    defSelectionOrder.value = defDl.SelectionOrder || 'HighestToLowest'
    defStrictResolution.value = defDl.StrictResolution ?? false
    defSkipVideoQualityProbing.value = defDl.SkipVideoQualityProbing ?? true

    defEnforceSeries.value = defSeries.EnforceSeriesParsing ?? false
    defTreatNonEpisodesAsExtras.value = defSeries.TreatNonEpisodesAsExtras ?? false
    defSaveExtrasAsStrm.value = defSeries.SaveExtrasAsStrm ?? false
    defSaveTrailers.value = defSeries.SaveTrailers !== undefined ? defSeries.SaveTrailers : true
    defSaveInterviews.value = defSeries.SaveInterviews !== undefined ? defSeries.SaveInterviews : true
    defSaveGenericExtras.value = defSeries.SaveGenericExtras !== undefined ? defSeries.SaveGenericExtras : true

    defOriginalLanguage.value = defMeta.OriginalLanguage ?? ''
    defCreateNfo.value = defMeta.CreateNfo ?? false
    defAppendDateToTitle.value = defMeta.AppendDateToTitle ?? false
    defKeepOriginalTitle.value = defMeta.KeepOriginalTitle ?? false
    defAppendTimeToTitle.value = defMeta.AppendTimeToTitle ?? false

    defAllowAudioDesc.value = defAccess.AllowAudioDescription ?? false
    defAllowSignLanguage.value = defAccess.AllowSignLanguage ?? false
    defAllowClearLanguage.value = defAccess.AllowClearLanguage ?? false

  } catch (e) {
    console.error('Failed to load config', e)
    loadFailed.value = true
  } finally {
    loading.value = false
  }
}

async function saveConfig() {
  // The fields are empty then, saving would overwrite the folders and everything else with that.
  if (loading.value || loadFailed.value) return false
  saving.value = true
  try {
    const config = await ApiService.getPluginConfig(PLUGIN_ID)

    // Paths
    if (!config.Paths) config.Paths = {}
    config.Paths.UseTopicForMoviePath = useTopicForMoviePath.value
    config.Paths.DefaultDownloadPath = defaultDownloadPath.value
    config.Paths.DefaultSubscriptionShowPath = subscriptionShowPath.value
    config.Paths.DefaultSubscriptionMoviePath = subscriptionMoviePath.value
    config.Paths.DefaultManualShowPath = manualShowPath.value
    config.Paths.DefaultManualMoviePath = manualMoviePath.value
    config.Paths.TempDownloadPath = tempDownloadPath.value

    // Download
    if (!config.Download) config.Download = {}
    config.Download.DownloadSubtitles = downloadSubtitles.value
    config.Download.ScanLibraryAfterDownload = scanLibraryAfterDownload.value
    config.Download.ReadRate = Math.max(0, parseFloat(readRate.value) || 0)
    config.Download.MaxParallelDownloads = Math.min(10, Math.max(1, parseInt(maxParallelDownloads.value) || 1))
    const minFree = parseInt(minFreeDiskSpaceMiB.value)
    config.Download.MinFreeDiskSpaceBytes = isNaN(minFree) ? (1.5 * 1024 * 1024 * 1024) : (minFree * 1024 * 1024)

    // Search
    if (!config.Search) config.Search = {}
    config.Search.FetchStreamSizes = fetchStreamSizes.value
    config.Search.SearchInFutureBroadcasts = searchInFutureBroadcasts.value
    searchPageSize.value = Math.min(1000, Math.max(1, parseInt(searchPageSize.value) || 500))
    config.Search.PageSize = searchPageSize.value
    searchMaxPages.value = Math.min(100, Math.max(1, parseInt(searchMaxPages.value) || 10))
    config.Search.MaxPages = searchMaxPages.value

    // Network
    if (!config.Network) config.Network = {}
    config.Network.AllowUnknownDomains = allowUnknownDomains.value
    config.Network.AllowHttp = allowHttp.value
    const defaultApiBaseUrl = 'https://mediathekviewweb.de'
    config.Network.ApiBaseUrl = (apiBaseUrl.value || '').trim() || defaultApiBaseUrl
    const defaultZappApiBaseUrl = 'https://api.zapp.mediathekview.de'
    config.Network.ZappApiBaseUrl = (zappApiBaseUrl.value || '').trim() || defaultZappApiBaseUrl

    // Pictures
    config.Pictures = { ...config.Pictures, MaxSize: pictureMaxSize.value !== '' ? parseInt(pictureMaxSize.value) : null }

    // Maintenance
    if (!config.Maintenance) config.Maintenance = {}
    config.Maintenance.EnableStrmCleanup = enableStrmCleanup.value
    config.Maintenance.AllowDownloadOnUnknownDiskSpace = allowDownloadOnUnknownDiskSpace.value

    // Subscription Defaults
    config.SubscriptionDefaults = {
      SearchSettings: {
        MinDurationMinutes: defMinDuration.value !== '' ? parseInt(defMinDuration.value) : null,
        MaxDurationMinutes: defMaxDuration.value !== '' ? parseInt(defMaxDuration.value) : null
      },
      DownloadSettings: {
        UseStreamingUrlFiles: defUseStreamingUrlFiles.value,
        DownloadFullVideoForSecondaryAudio: defDownloadFullVideoSecondaryAudio.value,
        AlwaysCreateSubfolder: defAlwaysCreateSubfolder.value,
        EnhancedDuplicateDetection: defEnhancedDuplicateDetection.value,
        SearchArteLanguages: defSearchArteLanguages.value,
        SearchArdVersions: defSearchArdVersions.value,
        SearchZdfVersions: defSearchZdfVersions.value,
        SearchKikaSeasons: defSearchKikaSeasons.value,
        SubtitleLanguages: defSubtitleLanguages.value,
        MinHeight: defMinHeight.value !== '' ? parseInt(defMinHeight.value) : null,
        MaxHeight: defMaxHeight.value !== '' ? parseInt(defMaxHeight.value) : null,
        SelectionOrder: defSelectionOrder.value,
        StrictResolution: defStrictResolution.value,
        SkipVideoQualityProbing: defSkipVideoQualityProbing.value
      },
      SeriesSettings: {
        EnforceSeriesParsing: defEnforceSeries.value,
        TreatNonEpisodesAsExtras: defTreatNonEpisodesAsExtras.value,
        SaveExtrasAsStrm: defSaveExtrasAsStrm.value,
        SaveTrailers: defSaveTrailers.value,
        SaveInterviews: defSaveInterviews.value,
        SaveGenericExtras: defSaveGenericExtras.value
      },
      MetadataSettings: {
        OriginalLanguage: defOriginalLanguage.value,
        CreateNfo: defCreateNfo.value,
        AppendDateToTitle: defAppendDateToTitle.value,
        KeepOriginalTitle: defKeepOriginalTitle.value,
        AppendTimeToTitle: defAppendTimeToTitle.value
      },
      AccessibilitySettings: {
        AllowAudioDescription: defAllowAudioDesc.value,
        AllowSignLanguage: defAllowSignLanguage.value,
        AllowClearLanguage: defAllowClearLanguage.value
      }
    }

     await ApiService.updatePluginConfig(PLUGIN_ID, config)
     // Notify plugin services so live settings (e.g. MaxParallelDownloads) apply without a restart.
     try {
       await ApiService.notifyConfigChanged()
     } catch (e) {
       console.warn('Config change notification failed (settings apply after restart):', e)
     }
     if (Dashboard) Dashboard.alert('Einstellungen gespeichert.')
     // Notify parent to refresh config
     emit('config-saved')
     return true
  } catch (e) {
    console.error('Failed to save config', e)
    if (Dashboard) Dashboard.alert('Fehler beim Speichern der Einstellungen.')
    return false
  } finally {
    saving.value = false
  }
}

async function testConnection() {
  if (testingConnection.value || loading.value) return
  testingConnection.value = true
  connectionTestResult.value = null
  try {
    const baseUrl = (apiBaseUrl.value || '').trim()
    const result = await ApiService.testApiConnection(baseUrl || null)
    connectionTestResult.value = result
    if (!result.Success) {
      confirmResetToDefault(apiBaseUrl, 'https://mediathekviewweb.de', 'MediathekViewWeb Server')
    }
  } catch (e) {
    console.error('Failed to test API connection', e)
    connectionTestResult.value = { Success: false, Message: 'Der Verbindungstest ist fehlgeschlagen.' }
    confirmResetToDefault(apiBaseUrl, 'https://mediathekviewweb.de', 'MediathekViewWeb Server')
  } finally {
    testingConnection.value = false
  }
}

async function testZappConnection() {
  if (testingZappConnection.value || loading.value) return
  testingZappConnection.value = true
  zappConnectionTestResult.value = null
  try {
    const baseUrl = (zappApiBaseUrl.value || '').trim()
    const result = await ApiService.testZappConnection(baseUrl || null)
    zappConnectionTestResult.value = result
    if (!result.Success) {
      confirmResetToDefault(zappApiBaseUrl, 'https://api.zapp.mediathekview.de', 'Zapp API')
    }
  } catch (e) {
    console.error('Failed to test Zapp API connection', e)
    zappConnectionTestResult.value = { Success: false, Message: 'Der Verbindungstest ist fehlgeschlagen.' }
    confirmResetToDefault(zappApiBaseUrl, 'https://api.zapp.mediathekview.de', 'Zapp API')
  } finally {
    testingZappConnection.value = false
  }
}

function confirmResetToDefault(targetRef, defaultUrl, serverName) {
  const reset = () => {
    targetRef.value = defaultUrl
  }

  if (!Dashboard) {
    reset()
    return
  }

  Dashboard.confirm(
    `Der Verbindungstest für ${serverName} ist fehlgeschlagen. Soll die Base-URL auf den Standard '${defaultUrl}' zurückgesetzt werden?`,
    'Base-URL zurücksetzen',
    (result) => {
      if (result) reset()
    }
  )
}

async function copyConfig() {
  try {
    const config = await ApiService.getPluginConfig(PLUGIN_ID)
    const text = JSON.stringify(config, null, 2)
    if (window.isSecureContext) {
      await navigator.clipboard.writeText(text)
      if (Dashboard) Dashboard.alert('Konfiguration in die Zwischenablage kopiert.')
    } else {
      prompt('Bitte manuell kopieren:', text)
    }
  } catch (e) {
    console.error('Failed to copy config', e)
  }
}

// Path refs selectable via the directory picker. The template passes the key instead of the ref itself,
// because Vue auto-unwraps refs in templates (the callback would otherwise receive the plain string value).
const pathRefs = {
  defaultDownloadPath,
  subscriptionShowPath,
  subscriptionMoviePath,
  manualShowPath,
  manualMoviePath,
  tempDownloadPath
}

function selectPath(pathKey, header) {
  const targetRef = pathRefs[pathKey]
  if (!targetRef || !Dashboard) return
  try {
    const picker = new Dashboard.DirectoryBrowser()
    picker.show({
      header: header,
      includeDirectories: true,
      includeFiles: false,
      callback: (path) => {
        if (path) targetRef.value = path
        picker.close()
      }
    })
  } catch (e) {
    const newPath = prompt(header + '\nAktueller Pfad: ' + targetRef.value, targetRef.value)
    if (newPath !== null && newPath.trim() !== '') targetRef.value = newPath.trim()
  }
}

async function setupTuner() {
  try {
    if (Dashboard) Dashboard.showLoadingMsg()
    await ApiService.addTunerHost({ Type: 'zapp', Url: 'zapp', FriendlyName: 'Zapp (MediathekView)', TunerCount: 0 })
    zappTunerActive.value = true
    if (Dashboard) { Dashboard.hideLoadingMsg(); Dashboard.alert('Zapp Tuner erfolgreich hinzugefügt.') }
  } catch (e) {
    if (Dashboard) Dashboard.hideLoadingMsg()
    console.error('Error adding tuner', e)
    if (Dashboard) Dashboard.alert('Fehler beim Hinzufügen des Tuners.')
  }
}

async function setupGuide() {
  try {
    if (Dashboard) Dashboard.showLoadingMsg()
    await ApiService.addListingProvider({ Type: 'zapp', Id: 'zapp_guide', Name: 'Zapp (MediathekView)' })
    zappGuideActive.value = true
    if (Dashboard) { Dashboard.hideLoadingMsg(); Dashboard.alert('Zapp Guide Provider erfolgreich hinzugefügt.') }
  } catch (e) {
    if (Dashboard) Dashboard.hideLoadingMsg()
    console.error('Error adding guide', e)
    if (Dashboard) Dashboard.alert('Fehler beim Hinzufügen des Guide Providers.')
  }
}

async function loadLiveTvState() {
  try {
    const config = await ApiService.getLiveTvConfig()
    const isZapp = (entry) => (entry?.Type || '').toLowerCase() === 'zapp'
    zappTunerActive.value = Array.isArray(config?.TunerHosts) && config.TunerHosts.some(isZapp)
    zappGuideActive.value = Array.isArray(config?.ListingProviders) && config.ListingProviders.some(isZapp)
  } catch (e) {
    console.error('Failed to check Live TV state', e)
  }
}

onMounted(() => {
  loadConfig()
  loadLiveTvState()
})

// Used by the guided tour ("Speichern & weiter").
defineExpose({ save: saveConfig })
</script>

<template>
  <div class="card settings-card">
    <div v-if="loading" class="state-msg"><div class="spinner"></div> Einstellungen werden geladen...</div>

    <div v-else-if="loadFailed" class="state-msg" role="alert">
      <p>Die Einstellungen konnten nicht geladen werden.</p>
      <button type="button" class="btn btn-secondary" @click="loadConfig">Erneut versuchen</button>
    </div>

    <form v-else @submit.prevent="saveConfig">

      <!-- ===== ALLGEMEIN (hidden, no active options) ===== -->
      <details hidden class="settings-section">
        <summary class="section-title">Allgemeine Einstellungen</summary>
        <div class="section-body"></div>
      </details>

      <!-- ===== PFADE ===== -->
      <details class="settings-section" data-tour-section="paths">
        <summary class="section-title">Pfade-Einstellungen</summary>
        <div class="section-body">
          <div class="checkbox-field">
            <label>
              <input v-model="useTopicForMoviePath" type="checkbox"> Beim Film Downloads Ordner für das Thema erstellen
            </label>
            <p class="field-desc">
              Beim Film Downloads einen Ordner für das Thema (bzw. den Abo-Namen bei Abonnements) erstellen.<br>
              z.B. Wenn an: /Filme/Filme im Ersten/Filmname/Filmname.mkv<br>
              Wenn aus: /Filme/Filmname/Filmname.mkv
            </p>
          </div>

          <div class="field">
            <label class="field-label">Globaler Standard Download Pfad <span class="badge-deprecated">Veraltet</span></label>
            <div class="path-row">
              <input v-model="defaultDownloadPath" type="text" class="field-input" placeholder="Leer lassen für Standard">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('defaultDownloadPath', 'Globalen Standard Download Pfad wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Der globale Fallback-Ordner für alle Downloads. <span style="color:#f87171;font-weight:bold;">Hinweis: Dieser Pfad ist veraltet und wird in einer zukünftigen Version entfernt.</span></p>
          </div>

          <div data-tour="paths-subscription">
          <div class="field">
            <label class="field-label">Standard Serien Pfad (Abo)</label>
            <div class="path-row">
              <input v-model="subscriptionShowPath" type="text" class="field-input" placeholder="Leer lassen für Standard">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('subscriptionShowPath', 'Standard Serien Pfad (Abo) wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Standard-Ordner für Serien-Downloads in Abonnements.</p>
          </div>

          <div class="field">
            <label class="field-label">Standard Film Pfad (Abo)</label>
            <div class="path-row">
              <input v-model="subscriptionMoviePath" type="text" class="field-input" placeholder="Leer lassen für Standard">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('subscriptionMoviePath', 'Standard Film Pfad (Abo) wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Standard-Ordner für Film-Downloads in Abonnements.</p>
          </div>
          </div>

          <div data-tour="paths-manual">
          <div class="field">
            <label class="field-label">Standard Serien Pfad (Manuell)</label>
            <div class="path-row">
              <input v-model="manualShowPath" type="text" class="field-input" placeholder="Leer lassen für Standard">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('manualShowPath', 'Standard Serien Pfad (Manuell) wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Standard-Ordner für manuelle Serien-Downloads.</p>
          </div>

          <div class="field">
            <label class="field-label">Standard Film Pfad (Manuell)</label>
            <div class="path-row">
              <input v-model="manualMoviePath" type="text" class="field-input" placeholder="Leer lassen für Standard">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('manualMoviePath', 'Standard Film Pfad (Manuell) wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Standard-Ordner für manuelle Film-Downloads.</p>
          </div>
          </div>

          <div class="field" data-tour="paths-temp">
            <label class="field-label">Temporärer Download Pfad</label>
            <div class="path-row">
              <input v-model="tempDownloadPath" type="text" class="field-input" placeholder="Leer lassen für direkten Download">
              <button type="button" class="btn btn-secondary btn-sm" @click="selectPath('tempDownloadPath', 'Temporären Download Pfad wählen')" title="Ordner auswählen">📁</button>
            </div>
            <p class="field-desc">Ein optionaler Ordner, in dem Downloads zwischengespeichert werden. Leer lassen, um direkt in den Zielordner herunterzuladen.</p>
          </div>
        </div>
      </details>

      <!-- ===== DOWNLOAD ===== -->
      <details class="settings-section" data-tour-section="download">
        <summary class="section-title">Download-Einstellungen</summary>
        <div class="section-body">
          <div class="checkbox-field" data-tour="download-subtitles">
            <label><input v-model="downloadSubtitles" type="checkbox"> Untertitel herunterladen (wenn verfügbar)</label>
            <p class="field-desc">Lädt eine separate VTT- oder TTML-Datei für Untertitel herunter, falls vom Sender bereitgestellt.</p>
          </div>

          <div class="checkbox-field">
            <label><input v-model="scanLibraryAfterDownload" type="checkbox"> Bibliotheks-Scan nach Download</label>
            <p class="field-desc">Startet automatisch einen Scan der Medienbibliothek, nachdem neue Inhalte heruntergeladen wurden.</p>
          </div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Mindestfreier Speicherplatz (MiB)</label>
              <input v-model="minFreeDiskSpaceMiB" type="number" class="field-input" placeholder="z.B. 1536">
              <p class="field-desc">So viel Platz bleibt immer frei. Ein Download startet nur, wenn das Video noch hineinpasst, und wird abgebrochen, wenn der Platz unterwegs knapp wird.</p>
            </div>
            <div class="field">
              <label class="field-label">Download-Geschwindigkeit</label>
              <input v-model="readRate" type="number" class="field-input" min="0" step="0.1" placeholder="0 = unbegrenzt">
              <p class="field-desc">FFmpeg readrate: 1 = Echtzeit, 2 = doppelte Geschwindigkeit, 0 = unbegrenzt.</p>
            </div>
          </div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Parallele Downloads</label>
              <input v-model="maxParallelDownloads" type="number" class="field-input" min="1" max="10">
              <p class="field-desc">Anzahl der gleichzeitig laufenden Downloads (1–10). Höhere Werte können die I/O-Last auf langsamen Festplatten erhöhen.</p>
            </div>
          </div>
        </div>
      </details>

      <!-- ===== SUCHE ===== -->
      <details class="settings-section" data-tour-section="search">
        <summary class="section-title">Suche-Einstellungen</summary>
        <div class="section-body">
          <div class="checkbox-field">
            <label><input v-model="fetchStreamSizes" type="checkbox"> Größe des Streams abrufen</label>
            <p class="field-desc">Wenn aktiviert, wird die Größe der Video-Dateien bei der Suche abgerufen. Dies verlangsamt die Suche erheblich: Für jedes Ergebnis kommen bis zu drei Anfragen dazu. Dann am besten eine kleinere Seitengröße einstellen.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="searchInFutureBroadcasts" type="checkbox"> Suche in zukünftigen Ausstrahlungen</label>
            <p class="field-desc">Manchmal sind Videos auch schon vor der eigentlichen TV-Ausstrahlung in der Mediathek verfügbar.</p>
          </div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Seitengröße (API-Anfragen)</label>
              <input v-model="searchPageSize" type="number" class="field-input" min="1" max="1000">
              <p class="field-desc">Wie viele Ergebnisse pro Seite von der API abgefragt werden (höchstens 1000). Die Suche zeigt eine Seite.</p>
            </div>
            <div class="field">
              <label class="field-label">Maximale Seitenanzahl</label>
              <input v-model="searchMaxPages" type="number" class="field-input" min="1" max="100">
              <p class="field-desc">Wie viele Seiten ein Abo-Lauf höchstens lädt. Mit ausgeschlossenen Begriffen oder einem Datum gilt das auch für die Suche.</p>
            </div>
          </div>
          <div v-if="searchTotalItems > 0" class="info-msg">
            Aktuelle Konfiguration: Bis zu <strong>{{ searchTotalItems }}</strong> Medien können pro Abo-Lauf gefunden werden.
          </div>
        </div>
      </details>

      <!-- ===== NETZWERK & SICHERHEIT ===== -->
      <details class="settings-section" data-tour-section="network">
        <summary class="section-title">Netzwerk &amp; Sicherheit</summary>
        <div class="section-body">
          <div class="field">
            <label class="field-label">MediathekViewWeb API Base-URL</label>
            <div style="display:flex; gap:8px;">
              <input v-model="apiBaseUrl" type="text" class="field-input" placeholder="https://mediathekviewweb.de" style="flex:1;">
              <button type="button" class="btn btn-secondary btn-sm" :disabled="testingConnection" @click="testConnection()">
                <span v-if="testingConnection" class="spinner-sm"></span>
                {{ testingConnection ? ' Prüfe…' : '🔌 Testen' }}
              </button>
            </div>
            <p class="field-desc">Basis-URL des MediathekViewWeb Servers (ohne <code>/api</code>). Leer lassen für den Standard. Kann z. B. auf einen lokalen Testserver wie <code>http://localhost:8000</code> gesetzt werden, um neue Backend-Features zu testen. Der Verbindungstest ruft <code>&lt;Base-URL&gt;/stats</code> auf; dieser muss mit 200 und "Server is up and running" antworten.</p>
            <p v-if="connectionTestResult" class="field-desc" :style="{ color: connectionTestResult.Success ? 'var(--primary-color, green)' : 'red' }">
              {{ connectionTestResult.Success ? '✔ ' : '✘ ' }}{{ connectionTestResult.Message }}
            </p>
          </div>
          <div class="field">
            <label class="field-label">Zapp API Base-URL</label>
            <div style="display:flex; gap:8px;">
              <input v-model="zappApiBaseUrl" type="text" class="field-input" placeholder="https://api.zapp.mediathekview.de" style="flex:1;">
              <button type="button" class="btn btn-secondary btn-sm" :disabled="testingZappConnection" @click="testZappConnection()">
                <span v-if="testingZappConnection" class="spinner-sm"></span>
                {{ testingZappConnection ? ' Prüfe…' : '🔌 Testen' }}
              </button>
            </div>
            <p class="field-desc">Basis-URL der Zapp API (ohne <code>/v1</code>). Leer lassen für den Standard. Kann z. B. auf einen lokalen Testserver wie <code>http://localhost:3000</code> gesetzt werden, um neue Backend-Features der Zapp API zu testen. Der Verbindungstest ruft <code>&lt;Base-URL&gt;/v1/channelInfoList</code> auf; ein parsbares Ergebnis gilt als Erfolg.</p>
            <p v-if="zappConnectionTestResult" class="field-desc" :style="{ color: zappConnectionTestResult.Success ? 'var(--primary-color, green)' : 'red' }">
              {{ zappConnectionTestResult.Success ? '✔ ' : '✘ ' }}{{ zappConnectionTestResult.Message }}
            </p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="allowUnknownDomains" type="checkbox"> Downloads von unbekannten Domains erlauben</label>
            <p class="field-desc">Ermöglicht das Herunterladen von Inhalten von Domains, die nicht auf der Whitelist stehen. Dies kann nützlich sein, wenn ARD oder ZDF neue CDNs hinzufügen. <strong>Sicherheitsrisiko – mit Vorsicht verwenden.</strong></p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="allowHttp" type="checkbox"> HTTP Downloads erlauben</label>
            <p class="field-desc">Dies kann notwendig sein, da manche URLs kein HTTPS unterstützen. Es wird empfohlen, dies deaktiviert zu lassen.</p>
          </div>
        </div>
      </details>

      <!-- ===== ABO-STANDARDWERTE ===== -->
      <details class="settings-section" data-tour-section="defaults">
        <summary class="section-title">Abo-Standardwerte</summary>
        <div class="section-body">
          <p class="field-desc" style="margin-bottom:15px;">Diese Werte werden als Standard für neue Abonnements verwendet.</p>

          <div class="sub-section-title">Suche</div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Min. Dauer (Minuten)</label>
              <input v-model="defMinDuration" type="number" class="field-input" placeholder="Kein Limit">
            </div>
            <div class="field">
              <label class="field-label">Max. Dauer (Minuten)</label>
              <input v-model="defMaxDuration" type="number" class="field-input" placeholder="Kein Limit">
            </div>
          </div>

          <div class="sub-section-title">Download</div>
          <div class="checkbox-field" data-tour="default-strm">
            <label><input v-model="defUseStreamingUrlFiles" type="checkbox"> Streaming-URL-Dateien (.strm) verwenden</label>
            <p class="field-desc">Verwendet Streaming-URL-Dateien (.strm) anstelle des Herunterladens der tatsächlichen Videodateien. Es werden keine Videodateien gespeichert, die Videos werden von ARD/ZDF direkt gestreamt. Untertitel sind hiervon nicht betroffen.</p>
          </div>
          <div v-if="!defUseStreamingUrlFiles" class="sub-options">
            <div class="checkbox-field">
              <label><input v-model="defDownloadFullVideoSecondaryAudio" type="checkbox"> Vollständiges Video für sekundäre Audiosprachen</label>
              <p class="field-desc">Wenn aktiviert, wird das vollständige Video heruntergeladen, auch wenn es eine andere Audiosprache als Deutsch enthält. Andernfalls wird nur die Audiospur dieser Sprache extrahiert.</p>
            </div>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defSearchArteLanguages" type="checkbox"> Sprachen bei arte abfragen</label>
            <p class="field-desc">Fragt bei Sendungen von arte direkt dort nach allen Sprachen und Untertiteln. Die anderen Sprachen kommen als Tonspur dazu. Bestehende Abos ändern sich nicht.</p>
          </div>
          <div v-if="defSearchArteLanguages" class="field">
            <label class="field-label">Untertitel von arte</label>
            <select v-model="defSubtitleLanguages" class="field-select">
              <option value="GermanAndAudio">Deutsch und die Sprachen der Tonspuren</option>
              <option value="German">Nur Deutsch</option>
              <option value="All">Alle Sprachen</option>
            </select>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defSearchArdVersions" type="checkbox"> Fassungen bei der ARD abfragen</label>
            <p class="field-desc">Fragt bei Sendungen der ARD Mediathek direkt dort nach allen Fassungen, der Sprache des Originals und ob es ein Trailer oder Bonusmaterial ist. Bestehende Abos ändern sich nicht.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defSearchZdfVersions" type="checkbox"> Fassungen beim ZDF abfragen</label>
            <p class="field-desc">Fragt bei Sendungen des ZDF direkt dort nach allen Fassungen und der Sprache des Originals. Bestehende Abos ändern sich nicht.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defSearchKikaSeasons" type="checkbox"> Staffel und Folge bei KiKA abfragen</label>
            <p class="field-desc">Fragt bei Sendungen von KiKA direkt dort nach der Staffel und rechnet die fortlaufende Nummer in die Folge der Staffel um. Bestehende Abos ändern sich nicht.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defAlwaysCreateSubfolder" type="checkbox"> Unterordner für Abo erstellen</label>
            <p class="field-desc">Erstellt immer einen Unterordner mit dem Namen des Abonnements, auch wenn es sich um Filme handelt und die globale Einstellung "Beim Film Downloads Ordner für das Thema erstellen" deaktiviert ist.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defEnhancedDuplicateDetection" type="checkbox"> Erweiterte Duplikaterkennung</label>
            <p class="field-desc">Scannt das Zielverzeichnis nach vorhandenen Dateien mit passenden SxxExx-Mustern (oder absoluter Nummerierung), um doppelte Downloads zu vermeiden (auch bei abweichenden Dateinamen).</p>
          </div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Bevorzugte Reihenfolge</label>
              <select v-model="defSelectionOrder" class="field-select">
                <option value="HighestToLowest">Höchste Qualität zuerst</option>
                <option value="LowestToHighest">Niedrigste Qualität zuerst</option>
              </select>
              <p class="field-desc">Legt fest, welche der zulässigen Auflösungen bevorzugt wird. Die Auflösung wird für jeden Stream per ffmpeg ermittelt.</p>
            </div>
          </div>
          <div class="grid-2">
            <div class="field">
              <label class="field-label">Minimale Auflösung</label>
              <select v-model="defMinHeight" class="field-select">
                <option value="">Kein Limit</option>
                <option v-for="opt in heightOptions" :key="'min-' + opt.value" :value="opt.value">{{ opt.label }}</option>
              </select>
              <p class="field-desc">Streams mit einer kleineren Auflösung werden übersprungen.</p>
            </div>
            <div class="field">
              <label class="field-label">Maximale Auflösung</label>
              <select v-model="defMaxHeight" class="field-select">
                <option value="">Kein Limit</option>
                <option v-for="opt in heightOptions" :key="'max-' + opt.value" :value="opt.value">{{ opt.label }}</option>
              </select>
              <p class="field-desc">Streams mit einer größeren Auflösung werden übersprungen (z.B. 720p wählen, um 1080p zu vermeiden). 4K gibt es bisher nur beim ZDF, immer mit HDR und nur mit „Fassungen beim ZDF abfragen“. Verlangsamt den Scan leicht, da jeder Stream geprüft werden muss.</p>
            </div>
          </div>
          <div v-if="defMinHeight !== '' || defMaxHeight !== ''" class="sub-options">
            <div class="checkbox-field">
              <label><input v-model="defStrictResolution" type="checkbox"> Streng</label>
              <p class="field-desc">Wenn aktiviert, werden Streams ohne ermittelbare Auflösung übersprungen. Andernfalls wird bei fehlender Auflösung eine Schätzung anhand der Ziel-Qualität (2160p/1080p/720p/480p) verwendet.</p>
            </div>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defSkipVideoQualityProbing" type="checkbox"> Auflösung-Prüfung überspringen (schnelleres Einreihen)</label>
            <p class="field-desc">Vertraut der von der API geschätzten Qualität statt jedes Video per ffprobe zu prüfen — deutlich schnelleres Einreihen. Min-/Max-Height-Filter arbeiten dann mit Schätzwerten (4K=2160, HD=1080, Mitte=720, Niedrig=480).</p>
          </div>

          <div class="sub-section-title">Serien</div>
          <div class="checkbox-field">
            <label><input v-model="defEnforceSeries" type="checkbox"> Nur Serien herunterladen</label>
            <p class="field-desc">Nur Videos herunterladen, die als Folge erkannt werden: mit Staffel und Folge, mit fortlaufender Nummer („Folge 5“) oder mit Datum.</p>
          </div>
          <div v-if="!defEnforceSeries">
            <div class="checkbox-field">
              <label><input v-model="defTreatNonEpisodesAsExtras" type="checkbox"> Nicht-Episoden als Extras behandeln</label>
              <p class="field-desc">Nicht als Episoden erkannte Videos als Extras behandeln.</p>
            </div>
            <div v-if="defTreatNonEpisodesAsExtras" class="sub-options">
              <div class="checkbox-field">
                <label><input v-model="defSaveExtrasAsStrm" type="checkbox"> Extras als Stream (.strm) speichern</label>
                <p class="field-desc">Extras werden als .strm Dateien gespeichert (spart Speicherplatz).</p>
              </div>
              <div class="checkbox-field">
                <label><input v-model="defSaveTrailers" type="checkbox"> Trailer speichern</label>
                <p class="field-desc">Trailer werden gespeichert.</p>
              </div>
              <div class="checkbox-field">
                <label><input v-model="defSaveInterviews" type="checkbox"> Interviews speichern</label>
                <p class="field-desc">Interviews werden gespeichert.</p>
              </div>
              <div class="checkbox-field">
                <label><input v-model="defSaveGenericExtras" type="checkbox"> Generische Extras speichern</label>
                <p class="field-desc">Alle anderen Extras (nicht Trailer/Interviews) werden gespeichert.</p>
              </div>
            </div>
          </div>

          <div class="sub-section-title">Metadaten</div>
          <div class="field">
            <label class="field-label">Originalsprache (ISO Code, z.B. 'eng')</label>
            <input v-model="defOriginalLanguage" type="text" class="field-input" placeholder="z.B. eng oder fra">
            <p class="field-desc">Falls gesetzt, wird dieser Sprachcode verwendet, wenn der Inhalt als Originalversion (OV/OmU) erkannt wird (statt 'und').</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defCreateNfo" type="checkbox"> NFO Dateien erstellen</label>
            <p class="field-desc">Erstellt eine .nfo Datei mit Metadaten (Beschreibung, Episodennummer) neben der Videodatei.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defAppendDateToTitle" type="checkbox"> Datum an Titel anhängen</label>
            <p class="field-desc">Hängt das Sendedatum an den Titel an (z.B. "Titel - 2026-01-01") und erzwingt die Erkennung als Serie. Nützlich für Sendungen wie "Tagesschau in 100 Sekunden", die kein Release-Datum im Titel haben.</p>
          </div>
          <div v-if="defAppendDateToTitle" class="sub-options">
            <div class="checkbox-field">
              <label><input v-model="defAppendTimeToTitle" type="checkbox"> Uhrzeit an Titel anhängen</label>
              <p class="field-desc">Hängt die Uhrzeit an den Titel an (z.B. "Titel - 2026-01-01 20-00").</p>
            </div>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defKeepOriginalTitle" type="checkbox"> Originaltitel beibehalten</label>
            <p class="field-desc">Behält den Originaltitel bei und entfernt keine Informationen wie (AD), Gebärdensprache oder Episodennummern aus dem Titel.</p>
          </div>

          <div class="sub-section-title">Barrierefreiheit</div>
          <div class="checkbox-field">
            <label><input v-model="defAllowAudioDesc" type="checkbox"> Audiodeskription erlauben</label>
            <p class="field-desc">Lädt auch Inhalte mit Audiodeskription herunter (sofern verfügbar).</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defAllowSignLanguage" type="checkbox"> Gebärdensprache erlauben</label>
            <p class="field-desc">Lädt auch Inhalte mit Gebärdensprache herunter. (sofern verfügbar).</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="defAllowClearLanguage" type="checkbox"> Klare Sprache erlauben</label>
            <p class="field-desc">Lädt auch Fassungen in klarer Sprache, als zusätzliche Tonspur (sofern verfügbar).</p>
          </div>
        </div>
      </details>

      <!-- ===== BILDER ===== -->
      <details class="settings-section" data-tour-section="pictures">
        <summary class="section-title">Bilder der Sender</summary>
        <div class="section-body">
          <div class="field">
            <label class="field-label">Höchste Auflösung</label>
            <select v-model="pictureMaxSize" class="field-select">
              <option value="">So groß wie möglich (bis 4K)</option>
              <option value="1920">Full HD (1920 Pixel)</option>
              <option value="1280">HD (1280 Pixel)</option>
            </select>
            <p class="field-desc">Gilt für die längere Seite. Die Bilder selbst schalten Sie in Jellyfin je Bibliothek ein: <strong>Dashboard → Bibliotheken → Bibliothek verwalten → Bild-Downloader</strong>, Eintrag „MediathekViewWeb“.</p>
          </div>
        </div>
      </details>

      <!-- ===== WARTUNG ===== -->
      <details class="settings-section" data-tour-section="maintenance">
        <summary class="section-title">Wartung</summary>
        <div class="section-body">
          <div class="checkbox-field">
            <label><input v-model="enableStrmCleanup" type="checkbox"> Bereinigung ungültiger Streaming-Dateien (.strm) aktivieren</label>
            <p class="field-desc">Überprüft regelmäßig alle erstellten .strm Dateien auf Gültigkeit der Links. Wenn ein Link nicht mehr erreichbar ist (z.B. 404), wird die Datei gelöscht.</p>
          </div>
          <div class="checkbox-field">
            <label><input v-model="allowDownloadOnUnknownDiskSpace" type="checkbox"> Download bei unbekanntem Speicherplatz erlauben</label>
            <p class="field-desc">Lädt Videos und Untertitel auch dann, wenn sich der freie Speicherplatz nicht ermitteln lässt (z.B. bei manchen Netzwerkfreigaben). Ist die Option aus, schlagen solche Downloads fehl.</p>
          </div>
        </div>
      </details>

      <!-- ===== LIVE TV ===== -->
      <details class="settings-section" data-tour-section="livetv">
        <summary class="section-title">Live TV Integration</summary>
        <div class="section-body" data-tour="livetv">
          <p class="field-desc">Hier können Sie die Live TV Integration einrichten. Da Jellyfin Plugins nicht automatisch als Guide-Provider anzeigt, können Sie diese hier manuell hinzufügen.</p>
          <div class="btn-row">
            <button type="button" class="btn btn-secondary" :disabled="zappTunerActive" @click="setupTuner" data-testid="livetv-tuner">
              {{ zappTunerActive ? '✓ Zapp Tuner ist eingerichtet' : 'Zapp Tuner hinzufügen' }}
            </button>
            <button type="button" class="btn btn-secondary" :disabled="zappGuideActive" @click="setupGuide" data-testid="livetv-guide">
              {{ zappGuideActive ? '✓ Zapp Guide Provider ist eingerichtet' : 'Zapp Guide Provider hinzufügen' }}
            </button>
          </div>
          <p class="field-desc" style="margin-top:10px;"><strong>Hinweis:</strong> Nach dem Hinzufügen müssen Sie möglicherweise die Seite neu laden oder den Guide-Refresh Task in Jellyfin starten, damit die Daten angezeigt werden.</p>
        </div>
      </details>

      <!-- ===== LETZTER LAUF + BUTTONS ===== -->
      <div class="footer-row">
        <div class="last-run">
          <span class="field-label">Letzter Lauf:</span>
          <span>{{ lastRun ?? 'Noch nie' }}</span>
        </div>
        <div class="action-row">
          <button type="button" class="btn btn-secondary btn-sm" @click="copyConfig" title="Konfiguration kopieren">📋 Kopieren</button>
          <button type="submit" class="btn btn-save" :disabled="saving" data-tour="settings-save">
            {{ saving ? 'Speichert...' : 'Speichern' }}
          </button>
        </div>
      </div>

    </form>
  </div>
</template>

<style scoped>
.spinner-sm {
  display: inline-block;
  vertical-align: middle;
  border: 2px solid rgba(255, 255, 255, 0.2);
  border-radius: 50%;
  border-top: 2px solid currentColor;
  width: 14px;
  height: 14px;
  animation: spin 0.8s linear infinite;
}

@keyframes spin {
  0% { transform: rotate(0deg); }
  100% { transform: rotate(360deg); }
}

.settings-card {
  padding: 0;
}

.settings-section {
  border-bottom: 1px solid #3f3f46;
}

.settings-section:last-of-type {
  border-bottom: none;
}

.section-title {
  list-style: none;
  padding: 16px 20px;
  font-weight: 600;
  font-size: 1rem;
  color: #e4e4e7;
  cursor: pointer;
  user-select: none;
  display: flex;
  align-items: center;
  gap: 8px;
}

.section-title::before {
  content: '▶';
  font-size: 0.7em;
  color: #7c3aed;
  transition: transform 0.2s;
}

details[open] > .section-title::before {
  transform: rotate(90deg);
}

.section-title::-webkit-details-marker {
  display: none;
}

.section-body {
  padding: 10px 20px 20px 20px;
  background: #1c1c1f;
  border-top: 1px solid #3f3f46;
}

.grid-2 {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 15px;
}

@media (max-width: 600px) {
  .grid-2 { grid-template-columns: 1fr; }
}

.path-row {
  display: flex;
  gap: 8px;
  align-items: center;
}

.path-row .field-input {
  flex: 1;
}

.sub-options {
  margin-left: 25px;
  border-left: 2px solid #3f3f46;
  padding-left: 15px;
  margin-top: 5px;
  margin-bottom: 5px;
}

.sub-section-title {
  font-size: 0.9rem;
  font-weight: 700;
  color: #a1a1aa;
  text-transform: uppercase;
  letter-spacing: 0.05em;
  margin: 20px 0 10px;
  padding-bottom: 5px;
  border-bottom: 1px solid #3f3f46;
}

.badge-deprecated {
  background: #7f1d1d;
  color: #fca5a5;
  font-size: 0.7rem;
  padding: 2px 6px;
  border-radius: 4px;
  margin-left: 8px;
  font-weight: 600;
}

.info-msg {
  background: #1e3a5f;
  border: 1px solid #2563eb;
  color: #93c5fd;
  border-radius: 6px;
  padding: 10px 14px;
  font-size: 0.875rem;
  margin-top: 10px;
}

.btn-row {
  display: flex;
  gap: 10px;
  flex-wrap: wrap;
  margin-top: 10px;
}

.footer-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 16px 20px;
  background: #18181b;
  border-top: 1px solid #3f3f46;
  flex-wrap: wrap;
  gap: 10px;
}

.last-run {
  display: flex;
  gap: 8px;
  align-items: center;
  font-size: 0.875rem;
  color: #a1a1aa;
}

.action-row {
  display: flex;
  gap: 10px;
  align-items: center;
}

.state-msg {
  text-align: center;
  padding: 40px;
  color: #a1a1aa;
}
</style>
