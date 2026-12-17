<script setup>
import { ref, computed, watch, nextTick, onBeforeUnmount } from 'vue'
import { TOUR_STEPS } from '../utils/TourSteps'

/**
 * Guided tour through the real configuration page.
 *
 * The parent passes the actions the tour needs (switching tabs, opening the subscription editor, saving)
 * as `context` and reports what the user did through `notify(eventName)`.
 */
const props = defineProps({
    active: {
        type: Boolean,
        default: false
    },
    context: {
        type: Object,
        required: true
    },
    steps: {
        type: Array,
        default: () => TOUR_STEPS
    }
})

const emit = defineEmits(['end'])

const WAIT_TIMEOUT_MS = 4000
const HOLE_PADDING = 6
const MARGIN = 12
const MOBILE_BREAKPOINT = 600

const stepIndex = ref(0)
const ready = ref(false)
const busy = ref(false)
const targetRect = ref(null)
const bubbleSize = ref({ width: 360, height: 200 })
const viewport = ref({ width: window.innerWidth, height: window.innerHeight })
const bubbleRef = ref(null)

let targetEl = null
let enterToken = 0
let frameHandle = null
const sectionsOpenedByTour = new Set()

const step = computed(() => props.steps[stepIndex.value] ?? null)
const isFirst = computed(() => stepIndex.value === 0)
const isLast = computed(() => stepIndex.value === props.steps.length - 1)
const progressPercent = computed(() => Math.round(((stepIndex.value + 1) / props.steps.length) * 100))
const nextLabel = computed(() => step.value?.nextLabel ?? (isLast.value ? 'Fertig' : 'Weiter →'))
const closeLabel = computed(() => step.value?.closeLabel ?? 'Tour beenden')

// --- Navigation ---

function indexOfStep(id) {
    return props.steps.findIndex(s => s.id === id)
}

function start(index = 0) {
    sectionsOpenedByTour.clear()
    enterStep(index)
}

async function next() {
    if (busy.value || !step.value) return
    const action = step.value.nextAction
    if (action) {
        busy.value = true
        try {
            // The matching advanceOn event moves the tour on; if the action fails the step stays.
            await runAction(action)
        } finally {
            busy.value = false
        }
        return
    }
    advance()
}

function advance() {
    if (isLast.value) {
        end(true)
        return
    }
    enterStep(stepIndex.value + 1)
}

function prev() {
    if (isFirst.value || busy.value) return
    const backTo = step.value?.backTo ? indexOfStep(step.value.backTo) : -1
    enterStep(backTo >= 0 ? backTo : stepIndex.value - 1)
}

function skip() {
    const to = step.value?.skip ? indexOfStep(step.value.skip.to) : -1
    if (to >= 0) enterStep(to)
}

function end(completed) {
    stopTracking()
    ready.value = false
    emit('end', { completed, stepId: step.value?.id ?? null })
}

/**
 * Reports something the user did on the page. Advances the tour if the current step waits for it.
 * @param {string} eventName - e.g. 'settings-saved', 'editor-opened', 'subscription-saved', 'editor-closed'.
 */
function notify(eventName) {
    if (!props.active || !step.value) return
    if (step.value.advanceOn === eventName) {
        advance()
        return
    }
    const jumpTo = step.value.jumpOn?.[eventName]
    if (jumpTo) {
        const index = indexOfStep(jumpTo)
        if (index >= 0) enterStep(index)
    }
}

async function runAction(action) {
    const ctx = props.context
    if (action === 'saveSettings') {
        await ctx.saveSettings?.()
    } else if (action === 'openEditor') {
        ctx.openEditor?.()
    } else if (action === 'saveEditor') {
        const saveButton = findTarget('editor-save')
        if (saveButton) saveButton.click()
    }
}

// --- Context of a step ---

function findTarget(id) {
    return document.querySelector(`[data-tour="${id}"]`)
}

function waitFor(finder, token) {
    return new Promise(resolve => {
        const started = Date.now()
        const poll = () => {
            if (token !== enterToken) {
                resolve(null)
                return
            }
            const found = finder()
            if (found || Date.now() - started > WAIT_TIMEOUT_MS) {
                resolve(found ?? null)
                return
            }
            setTimeout(poll, 50)
        }
        poll()
    })
}

function collapseSectionsExcept(keep) {
    for (const name of Array.from(sectionsOpenedByTour)) {
        if (name === keep) continue
        const details = document.querySelector(`[data-tour-section="${name}"]`)
        if (details) details.open = false
        sectionsOpenedByTour.delete(name)
    }
}

async function enterStep(index) {
    const token = ++enterToken
    stepIndex.value = index
    ready.value = false
    targetEl = null
    targetRect.value = null

    const s = props.steps[index]
    const ctx = props.context
    if (!s) return

    if (s.tab) ctx.setTab?.(s.tab)
    if (s.editor) {
        if (!ctx.isEditorOpen?.()) ctx.openEditor?.()
    } else if (ctx.isEditorOpen?.()) {
        ctx.closeEditor?.()
    }
    await nextTick()

    if (typeof s.editor === 'string') {
        const tabButton = await waitFor(() => findTarget(`editor-tab-${s.editor}`), token)
        if (token !== enterToken) return
        if (tabButton) tabButton.click()
        await nextTick()
    }

    // Collapse what the tour expanded for earlier steps (gone anyway if the settings tab was left);
    // sections the user opened stay as they are.
    collapseSectionsExcept(s.section ?? null)
    if (s.section) {
        const details = await waitFor(() => document.querySelector(`[data-tour-section="${s.section}"]`), token)
        if (token !== enterToken) return
        if (details && !details.open) {
            details.open = true
            sectionsOpenedByTour.add(s.section)
        }
        await nextTick()
    }

    let el = null
    if (s.target) {
        el = await waitFor(() => findTarget(s.target), token)
        if (token !== enterToken) return
    }

    targetEl = el
    if (el) scrollIntoViewIfNeeded(el)
    measure()
    ready.value = true
    startTracking()
}

function scrollIntoViewIfNeeded(el) {
    const rect = el.getBoundingClientRect()
    const vh = window.innerHeight
    const fullyVisible = rect.top >= 70 && rect.bottom <= vh - 10
    if (fullyVisible || typeof el.scrollIntoView !== 'function') return
    el.scrollIntoView({ block: rect.height > vh * 0.6 ? 'start' : 'center', behavior: 'smooth' })
}

// --- Position tracking ---

function measure() {
    viewport.value = { width: window.innerWidth, height: window.innerHeight }

    if (targetEl && targetEl.isConnected) {
        const r = targetEl.getBoundingClientRect()
        const next = {
            top: Math.round(r.top - HOLE_PADDING),
            left: Math.round(r.left - HOLE_PADDING),
            width: Math.round(r.width + HOLE_PADDING * 2),
            height: Math.round(r.height + HOLE_PADDING * 2)
        }
        const cur = targetRect.value
        if (!cur || cur.top !== next.top || cur.left !== next.left || cur.width !== next.width || cur.height !== next.height) {
            targetRect.value = next
        }
    } else if (targetRect.value) {
        targetRect.value = null
    }

    const bubble = bubbleRef.value
    if (bubble) {
        const width = bubble.offsetWidth
        const height = bubble.offsetHeight
        if (width && height && (width !== bubbleSize.value.width || height !== bubbleSize.value.height)) {
            bubbleSize.value = { width, height }
        }
    }
}

function startTracking() {
    if (frameHandle !== null || typeof window.requestAnimationFrame !== 'function') return
    const loop = () => {
        measure()
        frameHandle = window.requestAnimationFrame(loop)
    }
    frameHandle = window.requestAnimationFrame(loop)
}

function stopTracking() {
    if (frameHandle !== null && typeof window.cancelAnimationFrame === 'function') {
        window.cancelAnimationFrame(frameHandle)
    }
    frameHandle = null
}

// Dimmed areas around the highlighted element. They catch clicks, so only the element itself stays usable.
const blockers = computed(() => {
    const r = targetRect.value
    const { width: vw, height: vh } = viewport.value
    if (!r) {
        return [{ key: 'full', style: { top: '0px', left: '0px', width: vw + 'px', height: vh + 'px' } }]
    }
    const top = Math.max(0, r.top)
    const bottom = Math.min(vh, r.top + r.height)
    const left = Math.max(0, r.left)
    const right = Math.min(vw, r.left + r.width)
    return [
        { key: 'top', style: { top: '0px', left: '0px', width: vw + 'px', height: top + 'px' } },
        { key: 'bottom', style: { top: bottom + 'px', left: '0px', width: vw + 'px', height: Math.max(0, vh - bottom) + 'px' } },
        { key: 'left', style: { top: top + 'px', left: '0px', width: left + 'px', height: Math.max(0, bottom - top) + 'px' } },
        { key: 'right', style: { top: top + 'px', left: right + 'px', width: Math.max(0, vw - right) + 'px', height: Math.max(0, bottom - top) + 'px' } }
    ]
})

const ringStyle = computed(() => {
    const r = targetRect.value
    if (!r) return null
    return { top: r.top + 'px', left: r.left + 'px', width: r.width + 'px', height: r.height + 'px' }
})

const bubblePlacement = computed(() => {
    const r = targetRect.value
    const { width: vw, height: vh } = viewport.value
    const { width: w, height: h } = bubbleSize.value
    const clampLeft = (x) => Math.min(Math.max(MARGIN, x), Math.max(MARGIN, vw - w - MARGIN))
    const clampTop = (y) => Math.min(Math.max(MARGIN, y), Math.max(MARGIN, vh - h - MARGIN))

    if (!r) {
        return { mode: 'center', style: { top: clampTop((vh - h) / 2) + 'px', left: clampLeft((vw - w) / 2) + 'px' } }
    }

    const dockTop = r.top + r.height / 2 > vh / 2
    if (vw < MOBILE_BREAKPOINT) {
        return { mode: dockTop ? 'dock-top' : 'dock-bottom', style: {} }
    }

    const centeredLeft = clampLeft(r.left + r.width / 2 - w / 2)
    if (r.top + r.height + MARGIN + h <= vh - MARGIN) {
        return { mode: 'below', style: { top: (r.top + r.height + MARGIN) + 'px', left: centeredLeft + 'px' } }
    }
    if (r.top - MARGIN - h >= MARGIN) {
        return { mode: 'above', style: { top: (r.top - MARGIN - h) + 'px', left: centeredLeft + 'px' } }
    }
    if (r.left + r.width + MARGIN + w <= vw - MARGIN) {
        return { mode: 'right', style: { top: clampTop(r.top) + 'px', left: (r.left + r.width + MARGIN) + 'px' } }
    }
    if (r.left - MARGIN - w >= MARGIN) {
        return { mode: 'left', style: { top: clampTop(r.top) + 'px', left: (r.left - MARGIN - w) + 'px' } }
    }
    // The element fills the screen: keep the bubble at the edge farther away from its centre.
    return { mode: dockTop ? 'dock-top' : 'dock-bottom', style: {} }
})

function onResize() {
    measure()
}

watch(() => props.active, (active) => {
    if (active) {
        window.addEventListener('resize', onResize)
        start(0)
    } else {
        window.removeEventListener('resize', onResize)
        stopTracking()
        enterToken++
        ready.value = false
    }
}, { immediate: true })

onBeforeUnmount(() => {
    window.removeEventListener('resize', onResize)
    stopTracking()
    enterToken++
})

defineExpose({ notify, start, stepIndex, step })
</script>

<template>
    <Teleport to="body">
        <div v-if="active" class="tour-root" data-testid="tour-root">
            <div v-for="b in blockers" :key="b.key" class="tour-blocker" :style="b.style"></div>
            <div v-if="ringStyle" class="tour-ring" :style="ringStyle"></div>

            <div v-if="step" ref="bubbleRef" class="tour-bubble" :class="['tour-bubble--' + bubblePlacement.mode, { 'tour-bubble--loading': !ready }]"
                :style="bubblePlacement.style" role="dialog" aria-live="polite" :aria-label="step.title"
                data-testid="tour-bubble" :data-step="step.id">
                <div class="tour-progress"><div class="tour-progress-bar" :style="{ width: progressPercent + '%' }"></div></div>
                <div class="tour-meta">
                    <span class="tour-chapter">{{ step.chapter }}</span>
                    <span class="tour-count">{{ stepIndex + 1 }} / {{ steps.length }}</span>
                </div>
                <h3 class="tour-title">{{ step.title }}</h3>
                <div class="tour-body" v-html="step.body"></div>
                <footer class="tour-footer">
                    <button v-if="!isLast" type="button" class="tour-link" @click="end(false)" data-testid="tour-close">{{ closeLabel }}</button>
                    <div class="tour-footer-spacer"></div>
                    <button v-if="!isFirst" type="button" class="btn btn-secondary btn-sm" :disabled="busy"
                        @click="prev" data-testid="tour-prev">←</button>
                    <button v-if="step.skip" type="button" class="btn btn-secondary btn-sm" :disabled="busy"
                        @click="skip" data-testid="tour-skip">{{ step.skip.label }}</button>
                    <button type="button" class="btn btn-primary btn-sm" :disabled="busy || !ready"
                        @click="next" data-testid="tour-next">{{ busy ? 'Einen Moment…' : nextLabel }}</button>
                </footer>
            </div>
        </div>
    </Teleport>
</template>

<style scoped>
.tour-root {
    position: fixed;
    inset: 0;
    /* Above the subscription editor (9999), below the test results modal (10010) and Jellyfin's own
       dialogs (directory picker, alerts: 999999), so those stay usable during the tour. */
    z-index: 10002;
    pointer-events: none;
}

.tour-blocker {
    position: fixed;
    background: rgba(0, 0, 0, 0.62);
    pointer-events: auto;
}

.tour-ring {
    position: fixed;
    border: 2px solid #7c3aed;
    border-radius: 8px;
    box-shadow: 0 0 0 4px rgba(124, 58, 237, 0.25), 0 0 24px rgba(124, 58, 237, 0.45);
    pointer-events: none;
    transition: top 0.15s ease, left 0.15s ease, width 0.15s ease, height 0.15s ease;
}

.tour-bubble {
    position: fixed;
    width: 360px;
    max-width: calc(100vw - 24px);
    max-height: calc(100vh - 24px);
    overflow-y: auto;
    box-sizing: border-box;
    background: #18181b;
    border: 1px solid #7c3aed;
    border-radius: 10px;
    box-shadow: 0 12px 40px rgba(0, 0, 0, 0.6);
    color: #e4e4e7;
    pointer-events: auto;
    padding: 0 16px 14px 16px;
    z-index: 1;
}

.tour-bubble--loading {
    opacity: 0.85;
}

.tour-bubble--dock-bottom,
.tour-bubble--dock-top {
    left: 12px;
    right: 12px;
    width: auto;
    max-width: 560px;
    margin: 0 auto;
    max-height: 45vh;
}

.tour-bubble--dock-bottom {
    bottom: 12px;
}

.tour-bubble--dock-top {
    top: 12px;
}

.tour-progress {
    height: 3px;
    margin: 0 -16px 12px -16px;
    background: #27272a;
    border-radius: 10px 10px 0 0;
    overflow: hidden;
}

.tour-progress-bar {
    height: 100%;
    background: linear-gradient(90deg, #7c3aed, #10b981);
    transition: width 0.3s ease;
}

.tour-meta {
    display: flex;
    justify-content: space-between;
    font-size: 0.75rem;
    color: #a1a1aa;
    text-transform: uppercase;
    letter-spacing: 0.05em;
}

.tour-chapter {
    color: #a78bfa;
    font-weight: 700;
}

.tour-title {
    margin: 6px 0 8px 0;
    font-size: 1.05rem;
    color: #f4f4f5;
}

.tour-body {
    font-size: 0.9rem;
    line-height: 1.5;
    color: #d4d4d8;
}

.tour-body :deep(p) {
    margin: 0 0 8px 0;
}

.tour-body :deep(strong) {
    color: #f4f4f5;
}

.tour-footer {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-top: 12px;
    flex-wrap: wrap;
}

.tour-footer-spacer {
    flex: 1;
}

.tour-link {
    background: none;
    border: none;
    color: #a1a1aa;
    cursor: pointer;
    font-size: 0.85rem;
    padding: 6px 0;
    text-decoration: underline;
    font-family: inherit;
}

.tour-link:hover {
    color: #e4e4e7;
}
</style>
