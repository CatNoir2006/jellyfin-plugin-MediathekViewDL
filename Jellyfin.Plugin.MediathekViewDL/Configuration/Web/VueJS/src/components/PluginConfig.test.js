import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { defineComponent, h } from 'vue'

vi.mock('../utils/ApiService.js', () => ({
    default: {
        getPluginConfig: vi.fn(),
        updatePluginConfig: vi.fn().mockResolvedValue({}),
        saveSubscription: vi.fn().mockResolvedValue({}),
        testSubscription: vi.fn()
    }
}))

import ApiService from '../utils/ApiService.js'
import PluginConfig from './PluginConfig.vue'

const settingsSave = vi.fn().mockResolvedValue(true)
const tourNotify = vi.fn()

const tabStub = (name, exposed = {}) => defineComponent({
    name,
    setup(_, { expose }) {
        expose(exposed)
        return () => h('div', { 'data-testid': name })
    }
})

// The tour itself is tested separately; here it only records what the page passes to it.
const GuidedTourStub = defineComponent({
    name: 'GuidedTour',
    props: { active: Boolean, context: Object },
    emits: ['end'],
    setup(props, { expose }) {
        expose({ notify: tourNotify })
        return () => h('div', { 'data-testid': 'tour-stub', 'data-active': String(props.active) })
    }
})

const freshConfig = () => ({ WizardCompleted: false, Paths: {}, Subscriptions: [] })

const mountPage = async (config) => {
    globalThis.ApiClient = { getPluginConfiguration: vi.fn().mockResolvedValue(config) }
    ApiService.getPluginConfig.mockResolvedValue(JSON.parse(JSON.stringify(config)))
    const wrapper = mount(PluginConfig, {
        global: {
            stubs: {
                SearchTab: tabStub('SearchTab'),
                SettingsTab: tabStub('SettingsTab', { save: settingsSave }),
                SubscriptionsTab: tabStub('SubscriptionsTab', { refresh: vi.fn() }),
                RunsTab: defineComponent({ name: 'RunsTab', props: { open: String }, setup: props => () => h('div', { 'data-testid': 'RunsTab', 'data-open': props.open ?? '' }) }),
                DownloadsTab: tabStub('DownloadsTab'),
                LogsTab: tabStub('LogsTab'),
                SubscriptionEditor: true,
                GuidedTour: GuidedTourStub
            }
        }
    })
    await flushPromises()
    return wrapper
}

const tour = (wrapper) => wrapper.findComponent(GuidedTourStub)

describe('PluginConfig', () => {
    beforeEach(() => {
        vi.clearAllMocks()
    })

    afterEach(() => {
        delete globalThis.ApiClient
    })

    it('Runs_ShouldOpenAtTheSubscription_TheUserComesFrom', async () => {
        // Arrange
        const wrapper = await mountPage({ ...freshConfig(), WizardCompleted: true })
        await wrapper.find('[data-tour="tab-subscriptions"]').trigger('click')

        // Act
        wrapper.findComponent({ name: 'SubscriptionsTab' }).vm.$emit('show-runs', 'a')
        await flushPromises()
        const fromSubscription = wrapper.find('[data-testid="RunsTab"]').attributes('data-open')
        await wrapper.find('[data-tour="tab-search"]').trigger('click')
        await wrapper.find('[data-tour="tab-runs"]').trigger('click')

        // Assert
        expect([fromSubscription, wrapper.find('[data-testid="RunsTab"]').attributes('data-open')]).toEqual(['a', ''])
        wrapper.unmount()
    })

    it.each([
        [{ Items: [{ Title: 'Das Brot' }], Run: { Total: 2, Skipped: 1, Log: [{ Outcome: 'Skipped', Title: 'Das Rad', Text: 'Trailer, im Abo ausgeschaltet', Channel: 'ARD', BroadcastAt: null }] } }, ['Folgende 1 Sendungen', 'Das Brot', 'Nicht dabei', 'Das Rad', 'Trailer, im Abo ausgeschaltet']],
        [{ Items: [], Run: { Total: 1, Skipped: 1, Log: [{ Outcome: 'Skipped', Title: 'Das Rad', Text: 'Extra', Channel: 'ARD', BroadcastAt: null }] } }, ['Das Abo würde nichts davon herunterladen.', 'Das Rad']],
        [{ Items: [], Run: { Total: 0, Log: [] } }, ['Keine Sendungen gefunden.']],
        [{ Items: [], Run: { Total: 0, Log: [], ErrorMessage: 'Die Suche ist fehlgeschlagen' } }, ['Die Suche ist fehlgeschlagen']]
    ])('Test_ShouldTellWhatIsLeftOut_AndWhy %#', async (answer, expected) => {
        // Arrange
        ApiService.testSubscription.mockResolvedValue(answer)
        const wrapper = await mountPage({ ...freshConfig(), WizardCompleted: true })

        // Act
        wrapper.findComponent({ name: 'SubscriptionEditor' }).vm.$emit('test', { Name: 'Karambolage' })
        await flushPromises()

        // Assert
        const shown = document.querySelector('.test-modal').textContent
        expect(expected.filter(text => !shown.includes(text))).toEqual([])
        expect(shown.includes('Nicht dabei')).toBe(answer.Run.Log.length > 0)
        wrapper.unmount()
    })

    it('Mount_ShouldStartTour_OnFreshInstall', async () => {
        // Arrange / Act
        const wrapper = await mountPage(freshConfig())

        // Assert
        expect(tour(wrapper).props('active')).toBe(true)
        wrapper.unmount()
    })

    it('Mount_ShouldNotStartTour_WhenAlreadyCompleted', async () => {
        // Arrange / Act
        const wrapper = await mountPage({ ...freshConfig(), WizardCompleted: true })

        // Assert
        expect(tour(wrapper).props('active')).toBe(false)
        wrapper.unmount()
    })

    it('Mount_ShouldNotStartTour_WhenPathsAreConfigured', async () => {
        // Arrange / Act
        const wrapper = await mountPage({ ...freshConfig(), Paths: { DefaultSubscriptionShowPath: '/media/serien' } })

        // Assert
        expect(tour(wrapper).props('active')).toBe(false)
        wrapper.unmount()
    })

    it('StartButton_ShouldStartTour', async () => {
        // Arrange
        const wrapper = await mountPage({ ...freshConfig(), WizardCompleted: true })

        // Act
        await wrapper.find('[data-testid="tour-start-btn"]').trigger('click')

        // Assert
        expect(tour(wrapper).props('active')).toBe(true)
        wrapper.unmount()
    })

    it('TourEnd_ShouldStopTourAndPersistCompletedFlag', async () => {
        // Arrange
        const wrapper = await mountPage(freshConfig())

        // Act
        tour(wrapper).vm.$emit('end', { completed: false, stepId: 'welcome' })
        await flushPromises()

        // Assert
        expect(tour(wrapper).props('active')).toBe(false)
        expect(ApiService.updatePluginConfig).toHaveBeenCalledTimes(1)
        expect(ApiService.updatePluginConfig.mock.calls[0][1].WizardCompleted).toBe(true)
        wrapper.unmount()
    })

    it('TourEnd_ShouldNotSaveAgain_WhenFlagIsAlreadySet', async () => {
        // Arrange
        const wrapper = await mountPage({ ...freshConfig(), WizardCompleted: true })
        await wrapper.find('[data-testid="tour-start-btn"]').trigger('click')

        // Act
        tour(wrapper).vm.$emit('end', { completed: true, stepId: 'finish' })
        await flushPromises()

        // Assert
        expect(ApiService.updatePluginConfig).not.toHaveBeenCalled()
        wrapper.unmount()
    })

    it('TourContext_ShouldSwitchTabsAndSaveThroughTheSettingsTab', async () => {
        // Arrange
        const wrapper = await mountPage(freshConfig())
        const context = tour(wrapper).props('context')

        // Act
        context.setTab('settings')
        await flushPromises()
        await context.saveSettings()

        // Assert
        expect(wrapper.find('[data-testid="SettingsTab"]').exists()).toBe(true)
        expect(settingsSave).toHaveBeenCalledTimes(1)
        wrapper.unmount()
    })

    it('TourContext_ShouldOpenAndCloseEditorAndReportIt', async () => {
        // Arrange
        const wrapper = await mountPage(freshConfig())
        const context = tour(wrapper).props('context')

        // Act
        context.openEditor()
        await flushPromises()

        // Assert
        expect(context.isEditorOpen()).toBe(true)
        expect(tourNotify).toHaveBeenCalledWith('editor-opened')

        // Act
        context.closeEditor()
        await flushPromises()

        // Assert
        expect(context.isEditorOpen()).toBe(false)
        expect(tourNotify).toHaveBeenCalledWith('editor-closed')
        wrapper.unmount()
    })
})
