import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('../../utils/ApiService.js', () => ({
    default: { getSubscriptions: vi.fn(), getSubscriptionRuns: vi.fn(), startSubscriptionRun: vi.fn() }
}))

import ApiService from '../../utils/ApiService.js'
import { formatTime } from '../../utils/RunFormat'
import SubscriptionsTab from './SubscriptionsTab.vue'

const STARTED_AT = '2026-12-25T00:10:00Z'

const run = (SubscriptionId, extra = {}) => ({
    Id: 'r', SubscriptionId, Status: 'Finished', Stage: 'Checking', Progress: 100, StartedAt: STARTED_AT, ErrorMessage: null,
    New: 0, Failed: 0, Waiting: 0, Skipped: 0, Existing: 0, ...extra
})

async function open(runs) {
    ApiService.getSubscriptions.mockResolvedValue([{ Id: 'a', Name: 'Karambolage', IsEnabled: true }, { Id: 'b', Name: 'Terra X', IsEnabled: true }])
    ApiService.getSubscriptionRuns.mockImplementation(async () => runs)
    const wrapper = mount(SubscriptionsTab, { props: { onEdit: () => {} } })
    await flushPromises()
    return wrapper
}

describe('SubscriptionsTab', () => {
    beforeEach(() => {
        vi.useFakeTimers()
        vi.clearAllMocks()
    })

    afterEach(() => vi.useRealTimers())

    it.each([
        [{ New: 3, Failed: 1, Existing: 412 }, '3 neu, 1 fehlgeschlagen'],
        [{ Waiting: 2 }, '2 warten auf den nächsten Lauf'],
        [{ Existing: 412 }, 'nichts Neues'],
        [{ ErrorMessage: 'Die Suche ist fehlgeschlagen' }, `Letzter Lauf: ${formatTime(STARTED_AT)}, Die Suche ist fehlgeschlagen`],
        [{ ErrorMessage: 'Die Suche ist fehlgeschlagen', New: 2 }, '2 neu, Die Suche ist fehlgeschlagen'],
        [{ ErrorMessage: 'Die Suche ist fehlgeschlagen', Failed: 1 }, '1 fehlgeschlagen, Die Suche ist fehlgeschlagen'],
        [{ Status: 'Failed', ErrorMessage: 'kaputt' }, 'fehlgeschlagen: kaputt'],
        [{ Status: 'Cancelled', New: 1 }, 'abgebrochen'],
        [{ Status: 'Running', Progress: 61.7 }, 'Läuft: Prüft die gefundenen Sendungen (62 %)'],
        [{ Status: 'Queued' }, 'Wartet, bis ein anderes Abo fertig ist']
    ])('Subscription_ShouldTellHowTheLastRunWent %o', async (latest, expected) => {
        // Act: newest first
        const wrapper = await open([run('a', latest), run('a', { New: 99 })])

        // Assert
        const shown = wrapper.findAll('.sub-run')
        expect(shown.length).toBe(1)
        expect(shown[0].text().endsWith(expected)).toBe(true)
        wrapper.unmount()
    })

    it('LastRun_ShouldLeadToItsLog', async () => {
        const wrapper = await open([run('b')])

        await wrapper.find('.sub-run').trigger('click')

        expect(wrapper.emitted('show-runs')).toEqual([['b']])
        wrapper.unmount()
    })

    it('Process_ShouldStartARunInTheBackground_AndShowIt', async () => {
        // Arrange
        const runs = []
        const wrapper = await open(runs)
        const button = wrapper.find('[title="Jetzt verarbeiten"]')
        ApiService.startSubscriptionRun.mockImplementation(async id => {
            runs.push(run(id, { Status: 'Running', Progress: 5, Stage: 'Searching' }))
            return runs[0]
        })

        // Act
        await button.trigger('click')
        await flushPromises()
        const started = [wrapper.find('.sub-run').text(), button.attributes('disabled')]
        runs[0] = run('a', { New: 1 })
        await vi.advanceTimersByTimeAsync(3000)

        // Assert
        expect(ApiService.startSubscriptionRun).toHaveBeenCalledWith('a')
        expect(started).toEqual(['Läuft: Sucht bei MediathekView (5 %)', ''])
        expect(wrapper.find('.sub-run').text()).toContain('1 neu')
        expect(button.attributes('disabled')).toBeUndefined()
        wrapper.unmount()
    })

    it('Process_ShouldShowTheRun_WhenAnOlderAnswerComesLater', async () => {
        // Arrange: a refresh is on its way when the user clicks
        const wrapper = await open([])
        let answerLate
        ApiService.getSubscriptionRuns.mockImplementationOnce(() => new Promise(resolve => { answerLate = resolve }))
        await vi.advanceTimersByTimeAsync(3000)
        ApiService.startSubscriptionRun.mockResolvedValue(run('a', { Status: 'Queued' }))

        // Act
        await wrapper.find('[title="Jetzt verarbeiten"]').trigger('click')
        await flushPromises()
        answerLate([])
        await flushPromises()

        // Assert
        expect(wrapper.find('.sub-run').exists()).toBe(true)
        wrapper.unmount()
    })

    it('LastDownload_ShouldBeUpToDate_AfterARunFoundSomething', async () => {
        // Arrange
        const runs = [run('a', { Status: 'Running' })]
        const wrapper = await open(runs)
        ApiService.getSubscriptions.mockResolvedValue([{ Id: 'a', Name: 'Karambolage', IsEnabled: false, LastDownloadedTimestamp: '2026-12-25T00:11:00Z' }])
        const before = wrapper.find('.sub-meta').text()

        // Act
        runs[0] = run('a', { New: 3 })
        await vi.advanceTimersByTimeAsync(6000)

        // Assert
        expect(before).toBe('Letzter Download: Nie')
        expect(wrapper.find('.sub-meta').text()).not.toContain('Nie')
        expect(ApiService.getSubscriptions).toHaveBeenCalledTimes(2)
        expect(wrapper.find('input[type=checkbox]').element.checked).toBe(true) // what the user changes is not touched
        wrapper.unmount()
    })

    it('Subscriptions_ShouldStayUsable_WithoutTheRuns', async () => {
        // Arrange
        ApiService.getSubscriptions.mockResolvedValue([{ Id: 'a', Name: 'Karambolage', IsEnabled: true }])
        ApiService.getSubscriptionRuns.mockRejectedValue(new Error('offline'))

        // Act
        const wrapper = mount(SubscriptionsTab, { props: { onEdit: () => {} } })
        await flushPromises()

        // Assert
        expect(wrapper.text()).toContain('Karambolage')
        expect(wrapper.find('.sub-run').exists()).toBe(false)
        wrapper.unmount()
        await vi.advanceTimersByTimeAsync(9000)
        expect(ApiService.getSubscriptionRuns).toHaveBeenCalledTimes(1)
    })
})
