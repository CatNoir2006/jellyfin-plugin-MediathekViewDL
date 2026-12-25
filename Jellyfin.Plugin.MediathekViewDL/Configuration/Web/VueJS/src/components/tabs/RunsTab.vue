<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import ApiService from '../../utils/ApiService'
import RunLog from '../RunLog.vue'
import { getDuration, getShortSummary, getStage, getStatus, getSummary, getTotal, formatTime, isActive } from '../../utils/RunFormat'

const props = defineProps({
  // The subscription to open, if the user comes from there
  open: { type: String, default: null }
})

const Dashboard = window.Dashboard ?? null
const REFRESH_MS = 3000

const runs = ref([])
const loading = ref(true)
const error = ref(null)
const openId = ref(props.open)

// The run of the open subscription the user wants to see, or null for the latest one
const chosen = ref(null)
const details = ref(null)

// The runs of the open subscription that have ended, and which one was the latest when they were loaded
const ended = ref([])
let endedAsOf = null
let timer = null

// An answer can be overtaken by that of a later request, for example after the user ended a run.
let lastRequest = 0
let lastDetailsRequest = 0
let lastEndedRequest = 0

const RANKS = { Running: 0, Queued: 1 }
const getRank = run => RANKS[run.Status] ?? 2

// One card for each subscription with its latest run. What is running comes first, then what is waiting in the order of its turn.
const subscriptions = computed(() => {
  const known = new Map()
  for (const run of runs.value) {
    if (!known.has(run.SubscriptionId)) known.set(run.SubscriptionId, [])
    known.get(run.SubscriptionId).push(run)
  }
  return [...known.values()]
    .map((all, index) => ({ id: all[0].SubscriptionId, latest: all[0], runs: all, index }))
    .sort((a, b) => getRank(a.latest) - getRank(b.latest) || (a.latest.Status === 'Queued' ? b.index - a.index : 0))
})

const activeCount = computed(() => runs.value.filter(isActive).length)

function getRuns(subscription) {
  const listed = subscription.runs
  return subscription.id === openId.value ? [...listed, ...ended.value.filter(run => !listed.some(other => other.Id === run.Id))] : listed
}

function getChosen(subscription) {
  return getRuns(subscription).find(run => run.Id === chosen.value) ?? subscription.latest
}

async function refresh() {
  const request = ++lastRequest
  try {
    const answer = await ApiService.getSubscriptionRuns()
    if (request !== lastRequest) return
    runs.value = answer
    error.value = null
    await refreshEnded()
    await refreshDetails()
  } catch (e) {
    console.error('Failed to fetch subscription runs', e)
    if (request === lastRequest) error.value = 'Fehler beim Laden der Abo-Läufe.'
  } finally {
    loading.value = false
  }
}

const getOpen = () => subscriptions.value.find(known => known.id === openId.value)

async function refreshEnded() {
  const subscription = getOpen()
  if (!subscription) return

  // Nothing changes as long as there is no other run.
  const asOf = `${subscription.latest.Id} ${subscription.latest.Status}`
  if (asOf === endedAsOf) return
  const request = ++lastEndedRequest
  try {
    const answer = await ApiService.getRunsOfSubscription(subscription.id)
    if (request !== lastEndedRequest) return
    ended.value = answer
    endedAsOf = asOf
  } catch (e) {
    // The latest one is there nevertheless, and the next refresh tries it again.
    console.error('Failed to fetch the runs of the subscription', e)
  }
}

async function refreshDetails() {
  const subscription = getOpen()
  if (!subscription) {
    details.value = null
    return
  }

  // What has ended does not change any more.
  const run = getChosen(subscription)
  if (details.value?.Id === run.Id && !isActive(details.value)) return
  const request = ++lastDetailsRequest

  // Only what is new, there can be thousands.
  const known = details.value?.Id === run.Id ? details.value.Log ?? [] : []
  try {
    const loaded = await ApiService.getSubscriptionRun(run.Id, known.length)
    if (request === lastDetailsRequest && openId.value === subscription.id && getChosen(subscription).Id === run.Id) {
      details.value = { ...loaded, Log: [...known, ...(loaded.Log ?? [])] }
    }
  } catch (e) {
    // It can be forgotten by now, the next refresh takes it out of the list.
    console.error('Failed to fetch the subscription run', e)
  }
}

async function toggle(subscription) {
  openId.value = openId.value === subscription.id ? null : subscription.id
  chosen.value = null
  details.value = null
  ended.value = []
  endedAsOf = null
  lastEndedRequest++
  await Promise.all([refreshDetails(), refreshEnded()])
}

async function choose(id) {
  chosen.value = id
  details.value = null
  await refreshDetails()
}

function cancel(run) {
  Dashboard?.confirm('Soll dieser Abo-Lauf abgebrochen werden? Was er schon in die Warteschlange gestellt hat, wird trotzdem geladen.', 'Abo-Lauf abbrechen', async (result) => {
    if (!result) return
    try {
      await ApiService.cancelSubscriptionRun(run.Id)
    } catch (e) {
      // It has ended in the meantime.
      console.error('Cancel failed', e)
    }
    await refresh()
  })
}

// One after another, so that a slow answer does not overtake the next one.
async function poll() {
  await refresh()
  if (timer !== null) timer = setTimeout(poll, REFRESH_MS)
}

onMounted(() => {
  timer = 0
  poll()
})

onUnmounted(() => {
  clearTimeout(timer)
  timer = null
})
</script>

<template>
  <section class="card runs-tab" data-tour="runs-card">
    <h2>Abo-Läufe</h2>
    <p class="field-desc">
      Was die Abos bei ihren Läufen gefunden haben und warum etwas nicht geladen wurde.
      Die Läufe bleiben 90 Tage stehen.
    </p>

    <div v-if="loading" class="state-msg">
      <div class="spinner"></div>
      Lade Abo-Läufe...
    </div>
    <div v-else-if="error" class="error-container">{{ error }}</div>
    <div v-else-if="subscriptions.length === 0" class="no-data">
      Es ist noch kein Abo gelaufen.
    </div>

    <div v-if="subscriptions.length > 0" class="run-list">
      <p v-if="activeCount > 1" class="field-desc">Abos laufen nacheinander, {{ activeCount - 1 }} {{ activeCount === 2 ? 'wartet' : 'warten' }} noch.</p>
      <article v-for="subscription in subscriptions" :key="subscription.id" class="run-card">
        <div class="run-header">
          <button type="button" class="run-toggle" :aria-expanded="openId === subscription.id" @click="toggle(subscription)">
            <span class="expand-icon">{{ openId === subscription.id ? '▼' : '▶' }}</span>
            <span class="run-info">
              <span class="run-name">{{ subscription.latest.SubscriptionName }}</span>
              <span class="run-meta">
                <span :class="['status-badge', getStatus(subscription.latest).class]">{{ getStatus(subscription.latest).label }}</span>
                <span v-if="isActive(subscription.latest)">{{ getStage(subscription.latest) }}</span>
                <span v-else>{{ formatTime(subscription.latest.StartedAt) }}</span>
                <span>{{ getSummary(subscription.latest) || (subscription.latest.Status === 'Finished' ? 'nichts gefunden' : '') }}</span>
              </span>
            </span>
          </button>
          <button v-if="isActive(subscription.latest)" type="button" class="btn-icon btn-cancel" title="Abbrechen" :aria-label="`Lauf von ${subscription.latest.SubscriptionName} abbrechen`" @click="cancel(subscription.latest)">✕</button>
        </div>

        <div v-if="subscription.latest.Status === 'Running'" class="progress-bar-bg" role="progressbar" :aria-label="`Fortschritt von ${subscription.latest.SubscriptionName}`" :aria-valuenow="Math.round(subscription.latest.Progress)" aria-valuemin="0" aria-valuemax="100">
          <div class="progress-bar-fill" :style="{ width: subscription.latest.Progress + '%' }"></div>
        </div>
        <div v-if="subscription.latest.ErrorMessage" :class="['run-error', { hint: subscription.latest.Status !== 'Failed' }]">{{ subscription.latest.ErrorMessage }}</div>

        <div v-if="openId === subscription.id" class="run-details">
          <label v-if="getRuns(subscription).length > 1" class="run-choice">
            Lauf vom
            <select class="field-select" :value="getChosen(subscription).Id" @change="choose($event.target.value)">
              <option v-for="run in getRuns(subscription)" :key="run.Id" :value="run.Id">{{ formatTime(run.StartedAt) }} ({{ getShortSummary({ ...run, ErrorMessage: null }) }})</option>
            </select>
          </label>
          <div v-if="!details" class="state-msg">Lade Protokoll...</div>
          <template v-else>
            <p class="run-facts">
              {{ getTotal(details) }}<template v-if="getDuration(details)">, Dauer {{ getDuration(details) }}</template>
            </p>
            <div v-if="details.ErrorMessage && details.Id !== subscription.latest.Id" class="run-error">{{ details.ErrorMessage }}</div>
            <RunLog :key="details.Id" :entries="details.Log ?? []" :counts="details" />
          </template>
        </div>
      </article>
    </div>
  </section>
</template>

<style scoped>
.run-list { display: grid; gap: 10px; }
.run-card { background: #27272a; border: 1px solid #3f3f46; border-radius: 8px; overflow: hidden; }
.run-header { display: flex; align-items: center; }
.run-header:hover { background: rgba(255, 255, 255, 0.03); }
.run-toggle {
  flex: 1; min-width: 0; display: flex; gap: 10px; align-items: baseline;
  padding: 15px; background: none; border: none; color: inherit; font: inherit; text-align: left; cursor: pointer;
}
.expand-icon { font-size: 0.7rem; color: #a1a1aa; width: 12px; }
.run-info { display: flex; flex-direction: column; gap: 5px; min-width: 0; }
.run-name { font-weight: bold; overflow-wrap: anywhere; }
.run-meta { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 10px; font-size: 0.85rem; color: #a1a1aa; }
.status-badge { padding: 2px 8px; border-radius: 4px; font-size: 0.75rem; font-weight: 600; background: #52525b; color: white; }
.status-queued { background: #b45309; }
.status-running { background: #2563eb; }
.status-finished { background: #047857; }
.status-failed { background: #dc2626; }
.status-hint { background: #b45309; }
.btn-cancel { color: #ef4444; font-size: 1.2rem; font-weight: bold; margin-right: 10px; }
.progress-bar-bg { background: #18181b; height: 8px; border-radius: 4px; overflow: hidden; margin: 0 15px 15px; }
.progress-bar-fill { background: #7c3aed; height: 100%; transition: width 0.3s ease; }
.run-error { padding: 0 15px 12px 37px; font-size: 0.85rem; color: #f87171; overflow-wrap: anywhere; }
.run-error.hint { color: #fbbf24; }
.run-details { padding: 12px 15px 15px 37px; border-top: 1px solid rgba(255, 255, 255, 0.05); display: flex; flex-direction: column; gap: 12px; }
.run-details .run-error { padding: 0; }
.run-choice { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; font-size: 0.85rem; color: #a1a1aa; }
.run-choice .field-select { width: auto; max-width: 100%; margin: 0; }
.run-facts { margin: 0; font-size: 0.85rem; color: #a1a1aa; }
.no-data, .state-msg { text-align: center; color: #a1a1aa; padding: 30px; }
@media (max-width: 600px) {
  .run-details { padding-left: 15px; }
  .run-error { padding-left: 15px; }
}
</style>
