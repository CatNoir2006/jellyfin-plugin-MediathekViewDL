/**
 * How the runs of subscriptions are shown, at the subscription itself and in their own tab.
 */

/** The decisions of a run, most important first. The key is the RunOutcome of the API, and the name of its number. */
export const OUTCOMES = [
    { key: 'New', label: 'Neu', summary: count => `${count} neu` },
    { key: 'Failed', label: 'Fehlgeschlagen', summary: count => `${count} fehlgeschlagen` },
    { key: 'Waiting', label: 'Wartet', summary: count => `${count} ${count === 1 ? 'wartet' : 'warten'} auf den nächsten Lauf` },
    { key: 'Skipped', label: 'Übersprungen', summary: count => `${count} übersprungen` },
    { key: 'Existing', label: 'Schon vorhanden', summary: count => `${count} schon vorhanden` }
]

// What the user has to know first. An episode has the first one that any of its entries has, like the numbers of the API.
const BY_IMPORTANCE = ['Failed', 'New', 'Waiting', 'Existing', 'Skipped']

const getImportance = entry => BY_IMPORTANCE.indexOf(entry.Outcome)

/**
 * Puts the entries of a log together that belong to the same episode or film: one for each language, and those of MediathekView
 * that arte's own versions were put in place of.
 * @param {Array} entries - The log
 * @returns {Array} - The episodes in the order of their first entries
 */
export function groupEntries(entries) {
    const episodes = new Map()
    entries.forEach((entry, index) => {
        const key = entry.Episode ?? index
        if (!episodes.has(key)) episodes.set(key, [])
        episodes.get(key).push(entry)
    })
    return [...episodes].map(([key, all]) => {
        const sorted = [...all].sort((a, b) => getImportance(a) - getImportance(b))
        const outcome = sorted[0].Outcome

        // The title the broadcaster gave can name the version, too: "Das Brot (Audiodeskription)".
        const named = sorted.filter(entry => entry.Version).sort((a, b) => a.Title.length - b.Title.length)[0] ?? sorted[0]
        return { key, outcome, title: named.Title, main: named, entries: sorted, reason: getReason(sorted.filter(entry => entry.Outcome === outcome)) }
    })
}

/** The reason if there is only one, otherwise the versions: "Deutsch, Französisch". */
function getReason(entries) {
    const texts = new Set(entries.map(entry => entry.Text))
    return [...texts.size === 1 ? texts : new Set(entries.map(entry => entry.Version ?? entry.Title))].join(', ')
}

const STATUS = {
    Queued: { label: 'Wartet', class: 'status-queued' },
    Running: { label: 'Läuft', class: 'status-running' },
    Finished: { label: 'Fertig', class: 'status-finished' },
    Failed: { label: 'Fehlgeschlagen', class: 'status-failed' },
    Cancelled: { label: 'Abgebrochen', class: 'status-cancelled' }
}

const STAGES = {
    Searching: 'Sucht bei MediathekView',
    Asking: 'Fragt die Sender ab',
    Checking: 'Prüft die gefundenen Sendungen'
}

export const isActive = run => run?.Status === 'Queued' || run?.Status === 'Running'

// It went through, but something is missing or needs to be explained.
const HINT = { label: 'Mit Hinweis', class: 'status-hint' }

export const getStatus = run => run.Status === 'Finished' && run.ErrorMessage ? HINT : STATUS[run.Status] ?? { label: run.Status, class: '' }

export function getStage(run) {
    return run.Status === 'Queued' ? 'Wartet, bis ein anderes Abo fertig ist' : STAGES[run.Stage] ?? ''
}

/** "3 neu, 12 übersprungen, 412 schon vorhanden". */
export function getSummary(run) {
    return summarize(run, OUTCOMES)
}

/** Only what needs attention: "3 neu, 1 fehlgeschlagen", and what went wrong. */
export function getShortSummary(run) {
    const news = summarize(run, OUTCOMES.filter(outcome => ['New', 'Failed', 'Waiting'].includes(outcome.key)))
    return [news, run.ErrorMessage].filter(Boolean).join(', ') || 'nichts Neues'
}

function summarize(run, outcomes) {
    return outcomes.filter(outcome => run[outcome.key] > 0).map(outcome => outcome.summary(run[outcome.key])).join(', ')
}

export function getTotal(run) {
    const total = run.Total ?? 0
    const decided = OUTCOMES.reduce((sum, outcome) => sum + (run[outcome.key] ?? 0), 0)
    if (decided < total) return `${decided} von ${total} ${total === 1 ? 'Sendung' : 'Sendungen'} geprüft`
    return total === 1 ? '1 Sendung geprüft' : `${total} Sendungen geprüft`
}

export function getDuration(run) {
    if (!run.StartedAt || !run.EndedAt) return ''
    const seconds = Math.max(0, Math.round((new Date(run.EndedAt) - new Date(run.StartedAt)) / 1000))
    return seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min ${seconds % 60} s`
}

export const formatTime = date => date ? new Date(date).toLocaleString() : '-'
