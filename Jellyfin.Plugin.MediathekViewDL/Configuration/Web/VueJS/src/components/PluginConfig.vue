<script setup>
import { ref, computed, watch, onMounted, nextTick } from 'vue'
import ApiService from '../utils/ApiService'
import { SubscriptionFactory } from '../utils/SubscriptionFactory'
import SearchTab from './tabs/SearchTab.vue'
import SettingsTab from './tabs/SettingsTab.vue'
import SubscriptionsTab from './tabs/SubscriptionsTab.vue'
import DownloadsTab from './tabs/DownloadsTab.vue'
import RunsTab from './tabs/RunsTab.vue'
import LogsTab from './tabs/LogsTab.vue'
import RunLog from './RunLog.vue'
import SubscriptionEditor from './SubscriptionEditor.vue'
import GuidedTour from './GuidedTour.vue'

const Dashboard = window.Dashboard ?? null
const PLUGIN_ID = 'a31b415a-5264-419d-b152-8c8192a54994'

const currentTab = ref('search')
const pluginConfig = ref(null)

// Subscription Editor State
const editingSub = ref(null)
const showTestModal = ref(false)
const testResults = ref([])
const testRun = ref(null)
const openRun = ref(null)
const testLoading = ref(false)
const subscriptionsTabRef = ref(null)
const settingsTabRef = ref(null)

// Guided tour state (replaces the former setup wizard; the config flag is still called WizardCompleted)
const showTour = ref(false)
const tourRef = ref(null)
const tourAutoTriggered = ref(false)

async function fetchConfig() {
  if (!ApiClient) return
  pluginConfig.value = await ApiClient.getPluginConfiguration(PLUGIN_ID)
  maybeAutoStartTour()
}

function isPathsEmpty(paths) {
  if (!paths) return true
  return !paths.DefaultDownloadPath &&
         !paths.DefaultSubscriptionShowPath &&
         !paths.DefaultSubscriptionMoviePath &&
         !paths.DefaultManualShowPath &&
         !paths.DefaultManualMoviePath &&
         !paths.TempDownloadPath &&
         !paths.UseTopicForMoviePath
}

const isFreshInstall = computed(() => {
  const cfg = pluginConfig.value
  if (!cfg) return false
  if (cfg.WizardCompleted) return false
  if (!isPathsEmpty(cfg.Paths)) return false
  if (cfg.Subscriptions && cfg.Subscriptions.length > 0) return false
  return true
})

function maybeAutoStartTour() {
  if (tourAutoTriggered.value) return
  if (isFreshInstall.value) {
    tourAutoTriggered.value = true
    showTour.value = true
  }
}

function openEditor(subData = null) {
  if (subData) {
    editingSub.value = subData
  } else {
    // New subscription with defaults
    const def = pluginConfig.value?.SubscriptionDefaults || {}
    editingSub.value = SubscriptionFactory.createDefault(def)
  }
}

async function saveSubscription(sub) {
  try {
     await ApiService.saveSubscription(sub)
     editingSub.value = null
     tourRef.value?.notify('subscription-saved')
     if (Dashboard) Dashboard.alert('Abonnement gespeichert.')
     // Ensure Abos tab is mounted before refreshing
     currentTab.value = 'subscriptions'
     await nextTick()
     if (subscriptionsTabRef.value) {
       subscriptionsTabRef.value.refresh()
     }
  } catch (e) {
    console.error('Save failed', e)
    if (Dashboard) Dashboard.alert('Fehler beim Speichern des Abonnements.')
  }
}

async function testSubscription(sub) {
  testResults.value = []
  testRun.value = null
  testLoading.value = true
  showTestModal.value = true
  try {
    const { Items, Run } = await ApiService.testSubscription(sub)
    testResults.value = Items
    testRun.value = Run
  } catch (e) {
    console.error('Test failed', e)
    if (Dashboard) Dashboard.alert('Fehler beim Testen des Abonnements.')
    showTestModal.value = false
  } finally {
    testLoading.value = false
  }
}

function showRuns(subscriptionId) {
  openRun.value = subscriptionId
  currentTab.value = 'runs'
}

function onSettingsSaved() {
  fetchConfig()
  tourRef.value?.notify('settings-saved')
}

// Lets the tour report the editor being opened or closed, no matter whether the tour or the user did it.
watch(() => editingSub.value !== null, (open, wasOpen) => {
  if (open && !wasOpen) tourRef.value?.notify('editor-opened')
  if (!open && wasOpen) tourRef.value?.notify('editor-closed')
})

// Actions the guided tour performs on the real page.
const tourContext = {
  setTab: (tab) => { currentTab.value = tab },
  openEditor: () => openEditor(),
  closeEditor: () => { editingSub.value = null },
  isEditorOpen: () => editingSub.value !== null,
  saveSettings: async () => {
    if (settingsTabRef.value?.save) {
      await settingsTabRef.value.save()
    } else {
      tourRef.value?.notify('settings-saved')
    }
  }
}

async function markTourCompleted() {
  if (pluginConfig.value?.WizardCompleted) return
  try {
    // updatePluginConfig replaces the whole configuration, so start from the current server state.
    const cfg = await ApiService.getPluginConfig(PLUGIN_ID)
    cfg.WizardCompleted = true
    await ApiService.updatePluginConfig(PLUGIN_ID, cfg)
    if (pluginConfig.value) pluginConfig.value.WizardCompleted = true
  } catch (e) {
    console.error('Failed to persist tour state', e)
  }
}

async function onTourEnd({ completed } = {}) {
  showTour.value = false
  if (Dashboard) {
    Dashboard.alert(completed
      ? 'Einrichtung abgeschlossen. Viel Spaß mit MediathekViewDL!'
      : 'Tour beendet. Du kannst sie jederzeit über „🧭 Einrichtungs-Tour“ oben rechts neu starten.')
  }
  await markTourCompleted()
}

function startTour() {
  if (showTour.value) return
  showTour.value = true
}

onMounted(() => {
  fetchConfig()
})
</script>

<template>
  <div class="plugin-config">
    <header class="config-header">
      <h1 class="config-title">MediathekViewDL</h1>
      <button class="btn btn-secondary btn-sm tour-start-btn" @click="startTour"
        title="Geführte Tour durch die Einrichtung starten" data-testid="tour-start-btn" data-tour="tour-button">
        🧭 Einrichtungs-Tour
      </button>
    </header>

    <div class="tab-row">
      <button class="tab-btn" :class="{ active: currentTab === 'search' }" @click="currentTab = 'search'" data-tour="tab-search">Suche</button>
      <button class="tab-btn" :class="{ active: currentTab === 'settings' }" @click="currentTab = 'settings'" data-tour="tab-settings">Einstellungen</button>
      <button class="tab-btn" :class="{ active: currentTab === 'subscriptions' }" @click="currentTab = 'subscriptions'" data-tour="tab-subscriptions">Abos</button>
      <button class="tab-btn" :class="{ active: currentTab === 'runs' }" @click="showRuns(null)" data-tour="tab-runs">Abo-Läufe</button>
      <button class="tab-btn" :class="{ active: currentTab === 'downloads' }" @click="currentTab = 'downloads'" data-tour="tab-downloads">Downloads</button>
      <button class="tab-btn" :class="{ active: currentTab === 'logs' }" @click="currentTab = 'logs'" data-tour="tab-logs">Logs</button>
    </div>

    <div class="tab-content">
      <SearchTab v-if="currentTab === 'search'" @create-sub="openEditor" :plugin-config="pluginConfig" />
      <SettingsTab ref="settingsTabRef" v-if="currentTab === 'settings'" @config-saved="onSettingsSaved" />
      <SubscriptionsTab ref="subscriptionsTabRef" v-if="currentTab === 'subscriptions'" :on-edit="openEditor" @show-runs="showRuns" />
      <RunsTab v-if="currentTab === 'runs'" :open="openRun" />
      <DownloadsTab v-if="currentTab === 'downloads'" />
      <LogsTab v-if="currentTab === 'logs'" />
    </div>

    <!-- Shared Subscription Editor -->
    <Teleport to="body">
      <SubscriptionEditor
        :subscription="editingSub"
        @save="saveSubscription"
        @test="testSubscription"
        @cancel="editingSub = null"
      />
    </Teleport>

    <!-- Guided setup tour through the real page -->
    <GuidedTour ref="tourRef" :active="showTour" :context="tourContext" @end="onTourEnd" />

    <!-- Shared Test Results Modal -->
    <Teleport to="body">
      <div v-if="showTestModal" class="modal-overlay">
        <div class="modal-card test-modal card">
          <header class="modal-header">
            <h2>Abo-Test Ergebnisse</h2>
            <button @click="showTestModal = false" class="btn-icon">✕</button>
          </header>
          <div class="modal-content">
            <div v-if="testLoading" class="state-msg">
              <div class="spinner"></div>
              Suche nach Treffern...
            </div>
            <template v-else>
              <div v-if="testRun?.ErrorMessage" class="test-error">{{ testRun.ErrorMessage }}</div>
              <div v-if="testResults.length === 0" class="no-data">
                {{ testRun?.Total ? 'Das Abo würde nichts davon herunterladen.' : 'Keine Sendungen gefunden.' }}
              </div>
              <div v-else class="test-results-list">
                <p>Folgende {{ testResults.length }} Sendungen würden heruntergeladen werden:</p>
                <div v-for="(item, idx) in testResults" :key="idx" class="test-item">
                  <div class="test-item-title">{{ item.Title }}</div>
                  <div class="test-item-meta">{{ item.Channel }} | {{ item.Topic }} | {{ item.Duration }}</div>
                  <div class="test-item-meta">{{ item.Description }}</div>
                </div>
              </div>
              <section v-if="testRun?.Log?.length" class="test-log">
                <h3>Nicht dabei</h3>
                <RunLog :entries="testRun.Log" :counts="testRun" />
              </section>
            </template>
          </div>
          <footer class="modal-footer">
            <button @click="showTestModal = false" class="btn btn-primary">Schließen</button>
          </footer>
        </div>
      </div>
    </Teleport>
  </div>
</template>

<style scoped>
.plugin-config { width: 100%; margin: 0 auto; padding: 1rem; color: #e4e4e7; box-sizing: border-box; }
.config-header {
  margin-bottom: 2rem;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 1rem;
  flex-wrap: wrap;
}
.tour-start-btn {
  white-space: nowrap;
}
.tab-row { display: flex; flex-wrap: wrap; gap: 10px; margin-bottom: 20px; border-bottom: 1px solid #333; padding-bottom: 10px; }
.tab-btn { background: none; border: none; color: #a1a1aa; cursor: pointer; padding: 10px; font-weight: 600; }
.tab-btn.active { color: #7c3aed; border-bottom: 2px solid #7c3aed; }

/* Shared Modal Styles */
.modal-overlay {
  position: fixed;
  top: 0;
  left: 0;
  width: 100%;
  height: 100%;
  background: rgba(0, 0, 0, 0.95);
  display: flex;
  justify-content: center;
  align-items: center;
  /* Above the guided tour (10002), so the test results stay usable during the tour. */
  z-index: 10010;
  padding: 20px;
}
.modal-card {
  width: 100%;
  max-width: 800px;
  max-height: 80vh;
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.modal-header { padding: 20px; border-bottom: 1px solid #3f3f46; display: flex; justify-content: space-between; align-items: center; }
.modal-content { padding: 20px; overflow-y: auto; flex: 1; }
.modal-footer { padding: 20px; border-top: 1px solid #3f3f46; display: flex; justify-content: flex-end; }
.test-item { padding: 12px; border-bottom: 1px solid #333; }
.test-item-title { font-weight: bold; margin-bottom: 2px; }
.test-item-meta { font-size: 0.8rem; color: #a1a1aa; }
.test-log { margin-top: 24px; }
.test-error { color: #f87171; margin-bottom: 12px; }
.state-msg, .no-data { text-align: center; padding: 40px; color: #a1a1aa; }
@keyframes spin { 0% { transform: rotate(0deg); } 100% { transform: rotate(360deg); } }
</style>
