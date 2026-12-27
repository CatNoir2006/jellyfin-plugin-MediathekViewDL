import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('../../utils/ApiService.js', () => ({
    default: { getActiveDownloads: vi.fn(), getDownloadHistory: vi.fn(), cancelDownload: vi.fn(), cancelAllDownloads: vi.fn(), clearInactiveDownloads: vi.fn() }
}))

const confirm = vi.hoisted(() => {
    const mock = vi.fn((message, title, callback) => callback(true))
    globalThis.window.Dashboard = { confirm: mock, alert: vi.fn() }
    return mock
})

import ApiService from '../../utils/ApiService.js'
import DownloadsTab from './DownloadsTab.vue'

let nextId = 0

// An episode of arte: all of them have the same title.
const download = (episode, Language, Status = 'Finished', extra = {}) => ({
    Id: `${++nextId}`,
    SubscriptionId: 'abo',
    Status,
    Progress: Status === 'Finished' ? 100 : 0,
    ErrorMessage: Status === 'Failed' ? 'kaputt' : null,
    Job: {
        ItemId: `${episode} ${Language}`,
        Group: episode === null ? null : { Value: `129848-00${episode}-A`, Origin: 'Arte', Role: { Kind: 'Programme' } },
        Title: 'Mörderische Zeiten',
        ItemInfo: { Topic: 'Beforeigners', SeasonNumber: episode === null ? null : 1, EpisodeNumber: episode, AbsoluteEpisodeNumber: null, Language },
        DownloadItems: [{ DestinationPath: `/serien/S01E0${episode}.${Language}.strm` }]
    },
    ItemResults: [],
    ...extra
})

const titles = wrapper => wrapper.findAll('.active-item .item-title').map(title => title.text().replace(/^[▶▼]\s*/, ''))

async function open(downloads) {
    ApiService.getActiveDownloads.mockResolvedValue(downloads)
    ApiService.getDownloadHistory.mockResolvedValue([])
    const wrapper = mount(DownloadsTab)
    await flushPromises()
    return wrapper
}

describe('DownloadsTab', () => {
    beforeEach(() => {
        vi.useFakeTimers()
        vi.clearAllMocks()
    })

    afterEach(() => vi.useRealTimers())

    it('Downloads_ShouldBeOneEntryForEachEpisode_WithItsNumberAndLanguages', async () => {
        // Act: newest first, as the API lists them
        const wrapper = await open([download(1, 'nor'), download(1, 'fra'), download(1, 'deu'), download(2, 'und'), download(2, 'deu')])

        // Assert
        expect(titles(wrapper)).toEqual(['Beforeigners - S01E01 - Mörderische Zeiten', 'Beforeigners - S01E02 - Mörderische Zeiten'])
        expect(wrapper.findAll('.version-names').map(names => names.text())).toEqual(['Norwegisch · Französisch · Deutsch', 'Originalversion · Deutsch'])
        wrapper.unmount()
    })

    it('Downloads_ShouldOnlyShowTheLastAttempt', async () => {
        // Act: the folder could not be written to, then the user chose another one. The IDs of MediathekView can change
        const old = download(1, 'deu', 'Failed')
        old.Job.ItemId = 'former ID'
        const wrapper = await open([download(1, 'fra'), download(1, 'deu'), download(1, 'fra', 'Failed'), old])

        // Assert
        expect(titles(wrapper).length).toBe(1)
        expect(wrapper.find('.active-item .status-badge').text()).toBe('Abgeschlossen')
        expect(wrapper.text()).not.toContain('kaputt')
        wrapper.unmount()
    })

    it.each([
        [['Finished', 'Downloading', 'Queued'], 'Wird heruntergeladen'],
        [['Finished', 'Queued', 'Failed'], 'In Warteschlange'],
        [['Finished', 'Failed'], 'Fehlgeschlagen'],
        [['Finished', 'Cancelled'], 'Abgebrochen'],
        [['Finished', 'Finished'], 'Abgeschlossen']
    ])('Status_ShouldTellWhatMattersMost %o', async (statuses, expected) => {
        const wrapper = await open(statuses.map((status, i) => download(1, ['deu', 'fra', 'nor'][i], status)))

        expect(wrapper.find('.active-item .status-badge').text()).toBe(expected)
        expect(wrapper.find('.active-item').text().includes('kaputt')).toBe(statuses.includes('Failed'))
        wrapper.unmount()
    })

    it('Progress_ShouldCountAllVersions', async () => {
        const wrapper = await open([download(1, 'deu', 'Downloading', { Progress: 50 }), download(1, 'fra'), download(1, 'nor', 'Queued')])

        expect(wrapper.find('.progress-text').text()).toBe('50%')
        wrapper.unmount()
    })

    it('Details_ShouldShowTheFilesOfEveryVersion_AndLetTheUserCancelOne', async () => {
        // Arrange
        const wrapper = await open([download(1, 'deu', 'Downloading'), download(1, 'fra', 'Queued'), download(1, 'nor')])
        const [german, french] = (await ApiService.getActiveDownloads()).map(dl => dl.Id)

        // Act
        await wrapper.find('.active-item .item-header').trigger('click')
        await wrapper.find('[title="Französisch abbrechen"]').trigger('click')
        await flushPromises()
        const single = ApiService.cancelDownload.mock.calls.map(call => call[0])
        await wrapper.find('.active-item [title="Abbrechen"]').trigger('click')
        await flushPromises()

        // Assert
        expect(wrapper.findAll('.active-item .file-name').map(name => name.text())).toEqual(['S01E01.deu.strm', 'S01E01.fra.strm', 'S01E01.nor.strm'])
        expect(single).toEqual([french])
        expect(ApiService.cancelDownload.mock.calls.slice(1).map(call => call[0])).toEqual([german, french])
        expect(confirm.mock.calls[1][0]).toContain('alle 2 Fassungen')
        wrapper.unmount()
    })

    it.each([[true, 1], [false, 0]])('Cancel_ShouldOnlyComplain_WhenItIsStillLoading %o', async (isStillLoading, alerts) => {
        // Arrange: one version has ended while the user was asked
        const versions = [download(1, 'deu', 'Downloading'), download(1, 'fra', 'Downloading')]
        const wrapper = await open(versions)
        ApiService.cancelDownload.mockImplementation(async id => { if (id === versions[0].Id) throw new Error('400') })
        ApiService.getActiveDownloads.mockResolvedValue([{ ...versions[0], Status: isStillLoading ? 'Downloading' : 'Finished' }, { ...versions[1], Status: 'Cancelled' }])

        // Act
        await wrapper.find('.active-item [title="Abbrechen"]').trigger('click')
        await flushPromises()

        // Assert
        expect(ApiService.cancelDownload).toHaveBeenCalledTimes(2)
        expect(window.Dashboard.alert).toHaveBeenCalledTimes(alerts)
        wrapper.unmount()
    })

    it('Title_ShouldNameThePart_AndNotRepeatTheNumber', async () => {
        const [first, second, original] = [download(1, 'deu'), download(2, 'deu'), download(3, 'deu')]
        first.Job.ItemInfo.PartNumber = 1
        second.Job.ItemInfo.PartNumber = 2
        original.Job.Title = 'Mörderische Zeiten (S01/E03)'

        const wrapper = await open([first, second, original])

        expect(titles(wrapper)).toEqual(['Beforeigners - S01E01 Teil 1 - Mörderische Zeiten', 'Beforeigners - S01E02 Teil 2 - Mörderische Zeiten', 'Mörderische Zeiten (S01/E03)'])
        wrapper.unmount()
    })

    it('Downloads_ShouldBeOneEntry_WithTheAudioDescriptionOfOtherBroadcasters', async () => {
        // Arrange: each entry of MediathekView is a group of its own there
        const create = (episode, info, kind = 'Programme') => {
            const created = download(episode, 'deu')
            created.Job.Group = { Value: created.Id, Origin: 'Derived', Role: { Kind: kind } }
            Object.assign(created.Job.ItemInfo, info)
            return created
        }

        // Act
        const wrapper = await open([create(1, { HasAudiodescription: true }), create(1, {}), create(2, {}), create(2, {}, 'Trailer')])

        // Assert
        expect(titles(wrapper)).toEqual(['Beforeigners - S01E01 - Mörderische Zeiten', 'Beforeigners - S01E02 - Mörderische Zeiten', 'Beforeigners - S01E02 - Mörderische Zeiten'])
        expect(wrapper.find('.version-names').text()).toBe('Deutsch, Audiodeskription · Deutsch')
        wrapper.unmount()
    })

    it('Downloads_ShouldStayApart_WithoutAGroup', async () => {
        // Act: two films by hand, the same title
        const films = [download(null, 'deu'), download(null, 'deu')]
        films.forEach(film => { film.SubscriptionId = null })
        films[1].Job.ItemId = 'another one'
        const wrapper = await open(films)

        // Assert
        expect(titles(wrapper)).toEqual(['Mörderische Zeiten', 'Mörderische Zeiten'])
        wrapper.unmount()
    })

    it('Refresh_ShouldEnd_WhenTheTabIsLeftBeforeTheFirstAnswer', async () => {
        // Arrange
        ApiService.getActiveDownloads.mockResolvedValue([])
        let answer
        ApiService.getDownloadHistory.mockReturnValue(new Promise(resolve => { answer = resolve }))
        const wrapper = mount(DownloadsTab)

        // Act
        wrapper.unmount()
        answer([])
        await flushPromises()
        await vi.advanceTimersByTimeAsync(10_000)

        // Assert
        expect(ApiService.getActiveDownloads).toHaveBeenCalledTimes(1)
    })
})
