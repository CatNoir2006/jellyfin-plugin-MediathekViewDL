import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import GuidedTour from './GuidedTour.vue'
import { TOUR_STEPS } from '../utils/TourSteps'

const testSteps = () => ([
    { id: 'welcome', chapter: 'A', title: 'Willkommen', body: '<p>Hallo</p>' },
    { id: 'paths', chapter: 'B', title: 'Pfade', body: '<p>Pfade</p>', tab: 'settings', section: 'paths', target: 'paths-field' },
    { id: 'save', chapter: 'B', title: 'Speichern', body: '<p>Speichern</p>', tab: 'settings', target: 'save-button',
        nextAction: 'saveSettings', advanceOn: 'settings-saved' },
    { id: 'new-sub', chapter: 'C', title: 'Neues Abo', body: '<p>Abo</p>', tab: 'subscriptions', target: 'new-sub',
        nextAction: 'openEditor', advanceOn: 'editor-opened', skip: { label: 'Kein Abo', to: 'list' } },
    { id: 'editor', chapter: 'C', title: 'Editor', body: '<p>Editor</p>', tab: 'subscriptions', editor: 'search', target: 'editor-pane',
        jumpOn: { 'editor-closed': 'list' } },
    { id: 'list', chapter: 'C', title: 'Liste', body: '<p>Liste</p>', tab: 'subscriptions', target: 'list', backTo: 'new-sub' },
    { id: 'finish', chapter: 'D', title: 'Fertig', body: '<p>Fertig</p>' }
])

const createContext = () => {
    const state = { editorOpen: false }
    return {
        state,
        setTab: vi.fn(),
        openEditor: vi.fn(() => { state.editorOpen = true }),
        closeEditor: vi.fn(() => { state.editorOpen = false }),
        isEditorOpen: vi.fn(() => state.editorOpen),
        saveSettings: vi.fn().mockResolvedValue(true)
    }
}

const addPageElements = () => {
    document.body.insertAdjacentHTML('beforeend', `
        <div id="fake-page">
            <details data-tour-section="paths"><summary>Pfade</summary><div data-tour="paths-field">Feld</div></details>
            <details data-tour-section="network"><summary>Netzwerk</summary></details>
            <button data-tour="save-button">Speichern</button>
            <button data-tour="new-sub">Neues Abo</button>
            <div data-tour="list">Liste</div>
            <button data-tour="editor-tab-search">Suche</button>
            <div data-tour="editor-pane">Pane</div>
        </div>`)
}

const bubble = () => document.body.querySelector('[data-testid="tour-bubble"]')
const click = async (testId) => {
    document.body.querySelector(`[data-testid="${testId}"]`).click()
    await flushPromises()
}

const mountTour = (context, props = {}) => mount(GuidedTour, {
    props: { active: true, context, steps: testSteps(), ...props },
    attachTo: document.body
})

describe('GuidedTour', () => {
    let context

    beforeEach(() => {
        context = createContext()
        addPageElements()
    })

    afterEach(() => {
        document.body.innerHTML = ''
    })

    it('Render_ShouldShowNothing_WhenInactive', async () => {
        // Arrange / Act
        const wrapper = mountTour(context, { active: false })
        await flushPromises()

        // Assert
        expect(bubble()).toBeNull()
        wrapper.unmount()
    })

    it('Start_ShouldShowFirstStepWithFullBackdrop_WhenActivated', async () => {
        // Arrange / Act
        const wrapper = mountTour(context)
        await flushPromises()

        // Assert
        expect(bubble().dataset.step).toBe('welcome')
        expect(bubble().textContent).toContain('Willkommen')
        expect(document.body.querySelectorAll('.tour-blocker')).toHaveLength(1)
        expect(document.body.querySelector('.tour-ring')).toBeNull()
        expect(document.body.querySelector('[data-testid="tour-prev"]')).toBeNull()
        wrapper.unmount()
    })

    it('Next_ShouldSwitchTabExpandSectionAndHighlightTarget', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()

        // Act
        await click('tour-next')

        // Assert
        expect(bubble().dataset.step).toBe('paths')
        expect(context.setTab).toHaveBeenCalledWith('settings')
        expect(document.body.querySelector('[data-tour-section="paths"]').open).toBe(true)
        expect(document.body.querySelector('.tour-ring')).not.toBeNull()
        expect(document.body.querySelectorAll('.tour-blocker')).toHaveLength(4)
        wrapper.unmount()
    })

    it('Next_ShouldCollapseOnlySectionsOpenedByTheTour_WhenLeavingTheSection', async () => {
        // Arrange
        document.body.querySelector('[data-tour-section="network"]').open = true
        const wrapper = mountTour(context)
        await flushPromises()
        await click('tour-next') // -> paths (opens the paths section)

        // Act
        await click('tour-prev') // -> welcome

        // Assert
        expect(document.body.querySelector('[data-tour-section="paths"]').open).toBe(false)

        // Act
        await click('tour-next') // -> paths (expanded again)
        await click('tour-next') // -> save step on the settings tab without a section

        // Assert
        expect(document.body.querySelector('[data-tour-section="paths"]').open).toBe(false)
        expect(document.body.querySelector('[data-tour-section="network"]').open).toBe(true)
        wrapper.unmount()
    })

    it('Next_ShouldRunActionAndWaitForEvent_WhenStepHasNextAction', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(2)
        await flushPromises()

        // Act
        await click('tour-next')

        // Assert - the tour waits until the save is reported
        expect(context.saveSettings).toHaveBeenCalledTimes(1)
        expect(bubble().dataset.step).toBe('save')

        // Act
        wrapper.vm.notify('settings-saved')
        await flushPromises()

        // Assert
        expect(bubble().dataset.step).toBe('new-sub')
        wrapper.unmount()
    })

    it('Notify_ShouldAdvance_WhenUserTriggersTheAwaitedEventDirectly', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(3)
        await flushPromises()

        // Act - the user clicks the real "Neues Abo" button instead of the tour's button
        context.state.editorOpen = true
        wrapper.vm.notify('editor-opened')
        await flushPromises()

        // Assert
        expect(bubble().dataset.step).toBe('editor')
        expect(context.openEditor).not.toHaveBeenCalled()
        wrapper.unmount()
    })

    it('EnterStep_ShouldOpenEditorAndSelectEditorTab_WhenStepNeedsEditor', async () => {
        // Arrange
        const tabClick = vi.fn()
        document.body.querySelector('[data-tour="editor-tab-search"]').addEventListener('click', tabClick)
        const wrapper = mountTour(context)
        await flushPromises()

        // Act
        wrapper.vm.start(4)
        await flushPromises()

        // Assert
        expect(context.openEditor).toHaveBeenCalledTimes(1)
        expect(tabClick).toHaveBeenCalledTimes(1)
        expect(bubble().dataset.step).toBe('editor')
        wrapper.unmount()
    })

    it('Notify_ShouldJumpToConfiguredStep_WhenEditorIsClosedDuringEditorSteps', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(4)
        await flushPromises()

        // Act
        context.state.editorOpen = false
        wrapper.vm.notify('editor-closed')
        await flushPromises()

        // Assert
        expect(bubble().dataset.step).toBe('list')
        wrapper.unmount()
    })

    it('EnterStep_ShouldCloseEditor_WhenStepNeedsNoEditor', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(4)
        await flushPromises()

        // Act
        await click('tour-next') // -> list

        // Assert
        expect(context.closeEditor).toHaveBeenCalledTimes(1)
        expect(bubble().dataset.step).toBe('list')
        wrapper.unmount()
    })

    it('Skip_ShouldJumpToSkipTarget', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(3)
        await flushPromises()

        // Act
        await click('tour-skip')

        // Assert
        expect(bubble().dataset.step).toBe('list')
        expect(context.openEditor).not.toHaveBeenCalled()
        wrapper.unmount()
    })

    it('Prev_ShouldUseBackTo_WhenConfigured', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(5)
        await flushPromises()

        // Act
        await click('tour-prev')

        // Assert
        expect(bubble().dataset.step).toBe('new-sub')
        wrapper.unmount()
    })

    it('Close_ShouldEmitEndWithCompletedFalse', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        await click('tour-next')

        // Act
        await click('tour-close')

        // Assert
        expect(wrapper.emitted('end')[0][0]).toEqual({ completed: false, stepId: 'paths' })
        wrapper.unmount()
    })

    it('Next_ShouldEmitEndWithCompletedTrue_OnLastStep', async () => {
        // Arrange
        const wrapper = mountTour(context)
        await flushPromises()
        wrapper.vm.start(6)
        await flushPromises()

        // Assert - no separate close link on the last step
        expect(document.body.querySelector('[data-testid="tour-close"]')).toBeNull()

        // Act
        await click('tour-next')

        // Assert
        expect(wrapper.emitted('end')[0][0]).toEqual({ completed: true, stepId: 'finish' })
        wrapper.unmount()
    })
})

describe('TOUR_STEPS', () => {
    it('Steps_ShouldHaveUniqueIds', () => {
        // Arrange
        const ids = TOUR_STEPS.map(s => s.id)

        // Act
        const unique = new Set(ids)

        // Assert
        expect(unique.size).toBe(ids.length)
    })

    it('Steps_ShouldOnlyReferenceExistingSteps', () => {
        // Arrange
        const ids = new Set(TOUR_STEPS.map(s => s.id))

        // Act
        const references = TOUR_STEPS.flatMap(s => [
            s.skip?.to,
            s.backTo,
            ...Object.values(s.jumpOn ?? {})
        ]).filter(Boolean)

        // Assert
        expect(references.length).toBeGreaterThan(0)
        references.forEach(ref => expect(ids.has(ref), `unbekannter Schritt "${ref}"`).toBe(true))
    })

    it('Steps_ShouldOnlyUseKnownActionsAndTabs', () => {
        // Arrange
        const actions = new Set(['saveSettings', 'openEditor', 'saveEditor'])
        const tabs = new Set(['search', 'settings', 'subscriptions', 'runs', 'downloads', 'logs'])

        // Act / Assert
        TOUR_STEPS.forEach(s => {
            if (s.nextAction) expect(actions.has(s.nextAction), s.id).toBe(true)
            if (s.nextAction) expect(s.advanceOn, `${s.id} braucht advanceOn`).toBeTruthy()
            if (s.tab) expect(tabs.has(s.tab), s.id).toBe(true)
            if (s.editor) expect(s.tab, `${s.id}: Editor-Schritte gehören zum Abos-Tab`).toBe('subscriptions')
        })
    })
})
