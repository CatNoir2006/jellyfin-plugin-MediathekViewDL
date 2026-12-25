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
    if (decided < total) return `${decided} von ${total} ${total === 1 ? 'Eintrag' : 'Einträgen'} geprüft`
    return total === 1 ? '1 Eintrag geprüft' : `${total} Einträge geprüft`
}

export function getDuration(run) {
    if (!run.StartedAt || !run.EndedAt) return ''
    const seconds = Math.max(0, Math.round((new Date(run.EndedAt) - new Date(run.StartedAt)) / 1000))
    return seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min ${seconds % 60} s`
}

export const formatTime = date => date ? new Date(date).toLocaleString() : '-'
