import { describe, it, expect, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('../utils/ApiService.js', () => ({
    default: {
        getChannels: vi.fn().mockResolvedValue([]),
        getTopics: vi.fn().mockResolvedValue([])
    }
}))

import SubscriptionEditor from './SubscriptionEditor.vue'

const openEditor = async (download) => {
    const wrapper = mount(SubscriptionEditor, { props: { subscription: null }, global: { stubs: { teleport: true } } })
    await wrapper.setProps({ subscription: { Id: '1', Name: 'Karambolage', Search: { Criteria: [] }, Download: download } })
    await flushPromises()
    return wrapper
}

describe('SubscriptionEditor', () => {
    it.each([
        [{}, false, 'GermanAndAudio'], // from before the settings existed: opening and saving must not switch it on
        [{ SearchArteLanguages: null }, false, 'GermanAndAudio'],
        [{ SearchArteLanguages: true, SubtitleLanguages: 'All' }, true, 'All']
    ])('Save_ShouldKeepTheSettingsForArte %o', async (download, expectedSearchArte, expectedSubtitles) => {
        // Arrange
        const wrapper = await openEditor(download)

        // Act
        await wrapper.find('[data-tour="editor-save"]').trigger('click')
        await flushPromises()

        // Assert
        const saved = wrapper.emitted('save')[0][0]
        expect(saved.Download.SearchArteLanguages).toBe(expectedSearchArte)
        expect(saved.Download.SearchArdVersions).toBe(false)
        expect(saved.Download.SubtitleLanguages).toBe(expectedSubtitles)
        wrapper.unmount()
    })

    it.each(['SearchArteLanguages', 'SearchArdVersions'])('Save_ShouldKeepWhetherToLoadAgeRestrictedProgrammesByDay %s', async (setting) => {
        // Arrange
        const wrapper = await openEditor({ [setting]: true })
        await wrapper.find('[data-tour="editor-tab-download"]').trigger('click')
        const option = wrapper.findAll('.checkbox-field').find(field => field.text().startsWith('Sendungen ab 16 auch tagsüber laden')).find('input')
        const before = option.element.checked

        // Act
        await option.setValue(true)
        await wrapper.find('[data-tour="editor-save"]').trigger('click')
        await flushPromises()

        // Assert: skipping them by day is the default
        expect(before).toBe(false)
        expect(wrapper.emitted('save')[0][0].Download).toMatchObject({ DownloadAgeRestrictedByDay: true, [setting]: true })
        wrapper.unmount()
    })
})
