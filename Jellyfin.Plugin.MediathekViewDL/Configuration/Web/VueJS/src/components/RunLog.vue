<script setup>
import { computed, ref, watch } from 'vue'
import { groupEntries, OUTCOMES } from '../utils/RunFormat'

const props = defineProps({
  entries: { type: Array, required: true },
  // How many episodes there are of each kind, also of those that are not in the list any more
  counts: { type: Object, default: null }
})

const PAGE = 200

const episodes = computed(() => groupEntries(props.entries))
const opened = ref(new Set())

// What is there already is hardly ever of interest, and there is a lot of it. Unless there is nothing else.
const chosen = ref(null)
const shown = computed(() => chosen.value ?? new Set(OUTCOMES
  .map(outcome => outcome.key)
  .filter(key => key !== 'Existing' || episodes.value.every(episode => episode.outcome === 'Existing'))))
const query = ref('')
const limit = ref(PAGE)

const filters = computed(() => OUTCOMES
  .map(outcome => ({
    ...outcome,
    listed: episodes.value.filter(episode => episode.outcome === outcome.key).length,
    count: props.counts?.[outcome.key] ?? episodes.value.filter(episode => episode.outcome === outcome.key).length
  }))
  .filter(outcome => outcome.count > 0))

const missing = computed(() => filters.value.some(outcome => outcome.count > outcome.listed && shown.value.has(outcome.key)))

// What is new comes first: only the first ones are shown, and often hundreds were left out before.
const matching = computed(() => {
  const words = query.value.trim().toLowerCase()
  return episodes.value
    .filter(episode => shown.value.has(episode.outcome) && (!words || episode.entries.some(entry => getText(entry).includes(words))))
    .sort((a, b) => getRank(a) - getRank(b))
})

watch([query, chosen], () => { limit.value = PAGE })

function toggle(key) {
  const keys = new Set(shown.value)
  if (!keys.delete(key)) keys.add(key)
  chosen.value = keys
}

function open(episode) {
  const keys = new Set(opened.value)
  if (!keys.delete(episode.key)) keys.add(episode.key)
  opened.value = keys
}

const getText = entry => [entry.Title, entry.Version, entry.Text, entry.Channel].join(' ').toLowerCase()

const getRank = episode => OUTCOMES.findIndex(outcome => outcome.key === episode.outcome)

const getLabel = key => OUTCOMES.find(outcome => outcome.key === key)?.label ?? key

function formatDay(date) {
  const day = new Date(date)
  return day.getFullYear() > 1970 ? day.toLocaleDateString() : ''
}

// The address comes from MediathekView, so it could be anything.
function getPage(entry) {
  return /^https?:\/\//i.test(entry.WebsiteUrl ?? '') ? entry.WebsiteUrl : null
}
</script>

<template>
  <div class="run-log">
    <div class="log-tools">
      <button
        v-for="outcome in filters"
        :key="outcome.key"
        type="button"
        :class="['filter', 'outcome-' + outcome.key, { off: !shown.has(outcome.key) }]"
        :aria-pressed="shown.has(outcome.key)"
        @click="toggle(outcome.key)"
      >
        {{ outcome.label }} <span class="filter-count">{{ outcome.count }}</span>
      </button>
      <input v-if="entries.length > 0" v-model="query" class="field-input log-search" type="search" placeholder="Titel oder Grund suchen" aria-label="Protokoll durchsuchen">
    </div>

    <p v-if="missing" class="log-hint">Von älteren Läufen und bei sehr vielen Treffern steht nicht jeder Eintrag einzeln im Protokoll.</p>
    <p v-if="matching.length === 0" class="log-hint">
      {{ entries.length === 0 ? 'Keine Einträge.' : 'Nichts davon passt zum Filter.' }}
    </p>

    <ul v-else class="log-list">
      <li v-for="episode in matching.slice(0, limit)" :key="episode.key" class="log-entry">
        <span :class="['outcome', 'outcome-' + episode.outcome]">{{ getLabel(episode.outcome) }}</span>
        <div class="log-text">
          <a v-if="getPage(episode.main)" :href="getPage(episode.main)" target="_blank" rel="noopener noreferrer" class="log-title">{{ episode.title }}</a>
          <span v-else class="log-title">{{ episode.title }}</span>
          <span class="log-meta">{{ [episode.entries.length === 1 && episode.main.Version, episode.main.Channel, formatDay(episode.main.BroadcastAt)].filter(Boolean).join(', ') }}</span>
          <div class="log-reason">{{ episode.reason }}</div>
          <template v-if="episode.entries.length > 1">
            <button type="button" class="log-more" :aria-expanded="opened.has(episode.key)" :aria-label="`${episode.entries.length} Einträge zu ${episode.title}`" @click="open(episode)">
              {{ opened.has(episode.key) ? '▼' : '▶' }} {{ episode.entries.length }} Einträge
            </button>
            <ul v-if="opened.has(episode.key)" class="log-versions">
              <li v-for="(entry, index) in episode.entries" :key="index" class="log-version">
                <strong>{{ entry.Version ?? entry.Title }}</strong> <span class="log-meta">{{ getLabel(entry.Outcome) }}</span>
                <div class="log-reason">{{ entry.Text }}</div>
              </li>
            </ul>
          </template>
        </div>
      </li>
    </ul>
    <button v-if="matching.length > limit" type="button" class="btn btn-secondary btn-sm" @click="limit += PAGE">
      Weitere anzeigen ({{ matching.length - limit }})
    </button>
  </div>
</template>

<style scoped>
.run-log { display: flex; flex-direction: column; gap: 10px; align-items: flex-start; }
.log-tools { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; width: 100%; }
.filter, .outcome {
  border-radius: 4px;
  font-size: 0.75rem;
  font-weight: 600;
  color: white;
  background: #52525b;
  border: 1px solid transparent;
}
.filter { padding: 4px 10px; cursor: pointer; }
.filter.off { background: none; border-color: #52525b; color: #a1a1aa; }
.filter-count { opacity: 0.85; margin-left: 3px; }
.outcome { padding: 2px 8px; white-space: nowrap; align-self: start; min-width: 115px; text-align: center; box-sizing: border-box; }
.outcome-New { background: #047857; }
.outcome-Failed { background: #dc2626; }
.outcome-Waiting { background: #b45309; }
.outcome-Skipped { background: #52525b; }
.outcome-Existing { background: #3f3f46; }
.log-search { flex: 1 1 180px; max-width: 320px; margin: 0; }
.log-hint { margin: 0; font-size: 0.85rem; color: #a1a1aa; }
.log-list { list-style: none; margin: 0; padding: 0; width: 100%; max-height: 420px; overflow-y: auto; }
.log-entry { display: flex; gap: 12px; padding: 8px 0; border-top: 1px solid rgba(255, 255, 255, 0.05); }
.log-text { min-width: 0; overflow-wrap: anywhere; }
.log-title { font-weight: 500; font-size: 0.9rem; color: #e4e4e7; }
a.log-title:hover { text-decoration: underline; }
.log-meta { margin-left: 8px; font-size: 0.8rem; color: #a1a1aa; }
.log-reason { font-size: 0.8rem; color: #a1a1aa; }
.log-more { margin-top: 4px; padding: 2px 0; background: none; border: none; font: inherit; font-size: 0.8rem; color: #a78bfa; cursor: pointer; }
.log-versions { list-style: none; margin: 4px 0 0; padding: 0 0 0 10px; border-left: 2px solid #3f3f46; }
.log-version { padding: 4px 0; font-size: 0.85rem; color: #e4e4e7; }
@media (max-width: 600px) {
  .log-entry { flex-direction: column; gap: 4px; }
}
</style>
