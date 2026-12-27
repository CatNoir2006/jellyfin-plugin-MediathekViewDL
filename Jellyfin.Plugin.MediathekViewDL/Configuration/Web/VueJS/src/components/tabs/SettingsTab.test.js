import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

// SettingsTab reads window.Dashboard once when the module is loaded, so it has to exist before the import.
const pickerState = vi.hoisted(() => {
    const state = { selectedPath: '/neuer/pfad', lastHeader: null, closed: 0 }
    globalThis.window.Dashboard = {
        alert: () => {},
        confirm: () => {},
        showLoadingMsg: () => {},
        hideLoadingMsg: () => {},
        DirectoryBrowser: class {
            show(options) {
                state.lastHeader = options.header
                options.callback(state.selectedPath)
            }

            close() {
                state.closed += 1
            }
        }
    }
    return state
})

vi.mock('../../utils/ApiService.js', () => ({
    default: {
        getPluginConfig: vi.fn().mockResolvedValue({
            Paths: {
                DefaultDownloadPath: '',
                DefaultSubscriptionShowPath: '/alt/serien',
                DefaultSubscriptionMoviePath: '',
                DefaultManualShowPath: '',
                DefaultManualMoviePath: '',
                TempDownloadPath: ''
            },
            Download: {},
            Search: {},
            Network: {},
            Maintenance: {},
            SubscriptionDefaults: {}
        }),
        updatePluginConfig: vi.fn().mockResolvedValue({}),
        notifyConfigChanged: vi.fn().mockResolvedValue({}),
        getLiveTvConfig: vi.fn().mockResolvedValue({ TunerHosts: [], ListingProviders: [] }),
        addTunerHost: vi.fn().mockResolvedValue({}),
        addListingProvider: vi.fn().mockResolvedValue({})
    }
}))

import ApiService from '../../utils/ApiService.js'
import SettingsTab from './SettingsTab.vue'

const findPathRow = (wrapper, labelText) => {
    const field = wrapper.findAll('.field').find(f => f.find('.field-label').exists() && f.find('.field-label').text().includes(labelText))
    expect(field, `Feld "${labelText}" nicht gefunden`).toBeTruthy()
    return { input: field.find('input'), button: field.find('button') }
}

describe('SettingsTab', () => {
    beforeEach(() => {
        vi.clearAllMocks()
        pickerState.selectedPath = '/neuer/pfad'
        pickerState.lastHeader = null
        pickerState.closed = 0
    })

    afterEach(() => {
        document.body.innerHTML = ''
    })

    it.each([
        ['Globaler Standard Download Pfad', 'Globalen Standard Download Pfad wählen'],
        ['Standard Serien Pfad (Abo)', 'Standard Serien Pfad (Abo) wählen'],
        ['Temporärer Download Pfad', 'Temporären Download Pfad wählen']
    ])('SelectPath_ShouldSetPickedDirectory_For %s', async (label, header) => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()
        const { input, button } = findPathRow(wrapper, label)

        // Act
        await button.trigger('click')
        await flushPromises()

        // Assert
        expect(pickerState.lastHeader).toBe(header)
        expect(pickerState.closed).toBe(1)
        expect(input.element.value).toBe('/neuer/pfad')
        wrapper.unmount()
    })

    it('SelectPath_ShouldKeepValue_WhenPickerReturnsNoPath', async () => {
        // Arrange
        pickerState.selectedPath = ''
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()
        const { input, button } = findPathRow(wrapper, 'Standard Serien Pfad (Abo)')

        // Act
        await button.trigger('click')
        await flushPromises()

        // Assert
        expect(input.element.value).toBe('/alt/serien')
        wrapper.unmount()
    })

    it('LiveTv_ShouldShowConfiguredState_WhenZappIsAlreadyRegistered', async () => {
        // Arrange
        ApiService.getLiveTvConfig.mockResolvedValueOnce({ TunerHosts: [{ Type: 'zapp' }], ListingProviders: [{ Type: 'Zapp' }] })

        // Act
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Assert
        const tuner = wrapper.find('[data-testid="livetv-tuner"]')
        const guide = wrapper.find('[data-testid="livetv-guide"]')
        expect(tuner.text()).toContain('eingerichtet')
        expect(tuner.element.disabled).toBe(true)
        expect(guide.text()).toContain('eingerichtet')
        expect(guide.element.disabled).toBe(true)
        wrapper.unmount()
    })

    it('SetupTuner_ShouldMarkOnlyTheTunerAsConfigured', async () => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        await wrapper.find('[data-testid="livetv-tuner"]').trigger('click')
        await flushPromises()

        // Assert
        expect(ApiService.addTunerHost).toHaveBeenCalledTimes(1)
        expect(wrapper.find('[data-testid="livetv-tuner"]').element.disabled).toBe(true)
        expect(wrapper.find('[data-testid="livetv-guide"]').element.disabled).toBe(false)
        wrapper.unmount()
    })

    it('Save_ShouldReturnTrueAndEmitConfigSaved', async () => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        const result = await wrapper.vm.save()

        // Assert
        expect(result).toBe(true)
        expect(ApiService.updatePluginConfig).toHaveBeenCalledTimes(1)
        expect(wrapper.emitted('config-saved')).toBeTruthy()
        wrapper.unmount()
    })

    it.each([
        [undefined, null],
        [{ MaxSize: 1920 }, 1920]
    ])('Save_ShouldKeepTheSizeOfPictures %s', async (pictures, expected) => {
        // Arrange
        const config = await ApiService.getPluginConfig()
        ApiService.getPluginConfig.mockResolvedValueOnce({ ...config, Pictures: pictures })
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        await wrapper.vm.save()

        // Assert
        expect(ApiService.updatePluginConfig.mock.calls[0][1].Pictures.MaxSize).toBe(expected)
        wrapper.unmount()
    })

    it.each([
        [undefined, undefined, true, 'GermanAndAudio'],
        [false, 'All', false, 'All'],
        [true, 'German', true, 'German']
    ])('Save_ShouldKeepTheDefaultsForTheBroadcasters %s %s', async (searchArte, subtitles, expectedSearchArte, expectedSubtitles) => {
        // Arrange
        const config = await ApiService.getPluginConfig()
        ApiService.getPluginConfig.mockResolvedValueOnce({
            ...config,
            SubscriptionDefaults: { DownloadSettings: { SearchArteLanguages: searchArte, SearchArdVersions: searchArte, SearchZdfVersions: searchArte, SearchKikaSeasons: searchArte, SubtitleLanguages: subtitles } }
        })
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        await wrapper.vm.save()

        // Assert
        const saved = ApiService.updatePluginConfig.mock.calls[0][1].SubscriptionDefaults.DownloadSettings
        expect(saved.SearchArteLanguages).toBe(expectedSearchArte)
        expect(saved.SearchArdVersions).toBe(expectedSearchArte)
        expect(saved.SearchZdfVersions).toBe(expectedSearchArte)
        expect(saved.SearchKikaSeasons).toBe(expectedSearchArte)
        expect(saved.SubtitleLanguages).toBe(expectedSubtitles)
        wrapper.unmount()
    })

    it('Save_ShouldStoreTheClearLanguageDefault_WhenTicked', async () => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()
        const checkbox = wrapper.findAll('.checkbox-field').find(f => f.text().includes('Klare Sprache erlauben')).find('input')

        // Act
        await checkbox.setValue(true)
        await wrapper.vm.save()

        // Assert
        const saved = ApiService.updatePluginConfig.mock.calls[0][1]
        expect(saved.SubscriptionDefaults.AccessibilitySettings.AllowClearLanguage).toBe(true)
        wrapper.unmount()
    })

    it('SearchDepth_ShouldShowTheDefaults_AndAcceptThem', async () => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })

        // Act
        await flushPromises()

        // Assert
        const { input: pageSize } = findPathRow(wrapper, 'Seitengröße')
        const { input: maxPages } = findPathRow(wrapper, 'Maximale Seitenanzahl')
        expect(pageSize.element.value).toBe('500')
        expect(maxPages.element.value).toBe('10')
        expect(pageSize.element.checkValidity()).toBe(true)
        expect(pageSize.element.max).toBe('1000')
        expect(wrapper.text()).toContain('Bis zu 5000 Medien')
        wrapper.unmount()
    })

    it('SearchDepth_ShouldNotCountMoreThan1000PerPage_BeforeItIsSaved', async () => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        await findPathRow(wrapper, 'Seitengröße').input.setValue('2000')
        await findPathRow(wrapper, 'Maximale Seitenanzahl').input.setValue('3')

        // Assert
        expect(wrapper.text()).toContain('Bis zu 3000 Medien')
        wrapper.unmount()
    })

    it.each([
        ['', '', 500, 10, 5000],
        ['200', '3', 200, 3, 600],
        ['1000', '100', 1000, 100, 10000],
        ['2000', '200', 1000, 100, 10000],
        ['-5', '0', 1, 10, 10]
    ])('SearchDepth_ShouldStayWithinWhatMediathekViewAccepts_For %s x %s', async (pageSize, maxPages, savedSize, savedPages, shown) => {
        // Arrange
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()
        await findPathRow(wrapper, 'Seitengröße').input.setValue(pageSize)
        await findPathRow(wrapper, 'Maximale Seitenanzahl').input.setValue(maxPages)

        // Act
        await wrapper.vm.save()
        await flushPromises()

        // Assert
        const saved = ApiService.updatePluginConfig.mock.calls[0][1]
        expect([saved.Search.PageSize, saved.Search.MaxPages]).toEqual([savedSize, savedPages])
        expect(findPathRow(wrapper, 'Seitengröße').input.element.value).toBe(`${savedSize}`)
        expect(findPathRow(wrapper, 'Maximale Seitenanzahl').input.element.value).toBe(`${savedPages}`)
        expect(wrapper.text()).toContain(`Bis zu ${shown} Medien`)
        wrapper.unmount()
    })

    it('Settings_ShouldNotBeOverwritten_WhenTheyCouldNotBeLoaded', async () => {
        // Arrange
        ApiService.getPluginConfig.mockRejectedValueOnce(new Error('server is starting'))
        const wrapper = mount(SettingsTab, { attachTo: document.body })
        await flushPromises()

        // Act
        const saved = await wrapper.vm.save()
        const hadForm = wrapper.find('form').exists()
        const message = wrapper.find('[role="alert"]').text()
        await wrapper.find('[role="alert"] button').trigger('click')
        await flushPromises()

        // Assert
        expect(saved).toBe(false)
        expect(hadForm).toBe(false)
        expect(message).toContain('konnten nicht geladen werden')
        expect(ApiService.updatePluginConfig).not.toHaveBeenCalled()
        expect(findPathRow(wrapper, 'Standard Serien Pfad (Abo)').input.element.value).toBe('/alt/serien')
        wrapper.unmount()
    })
})
