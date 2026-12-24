import { describe, it, expect, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('../../utils/ApiService.js', () => ({
    default: {
        search: vi.fn(),
        getChannels: vi.fn().mockResolvedValue([]),
        getTopics: vi.fn().mockResolvedValue([])
    }
}))

import ApiService from '../../utils/ApiService.js'
import SearchTab from './SearchTab.vue'

const createResults = count => Array.from({ length: count }, (_, i) => ({
    Id: `${i}`, Title: `Folge ${i}`, Topic: 'Serie', Channel: 'ARD', Description: '', Timestamp: '2026-12-23T20:15:00Z', Duration: '00:45:00', VideoUrls: [], SubtitleUrls: []
}))

describe('SearchTab', () => {
    it.each([
        [3, { Search: { PageSize: 20 } }, 'Ergebnisse (3)'],
        [20, { Search: { PageSize: 20 } }, 'Ergebnisse (20+)'],
        [1000, { Search: { PageSize: 2000 } }, 'Ergebnisse (1000+)'],
        [60, null, 'Ergebnisse (60)']
    ])('Search_ShouldShowHowManyResultsThereAre_For %i', async (count, pluginConfig, expected) => {
        // Arrange
        ApiService.search.mockResolvedValue(createResults(count))
        const wrapper = mount(SearchTab, { props: { onCreateSub: () => {}, pluginConfig } })
        await wrapper.find('input').setValue('Serie')

        // Act
        await wrapper.find('form').trigger('submit')
        await flushPromises()

        // Assert
        expect(wrapper.find('h3').text()).toBe(expected)
        wrapper.unmount()
    })
})
