import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('../../utils/ApiService.js', () => ({
    default: { getSubscriptionRuns: vi.fn(), getRunsOfSubscription: vi.fn(), getSubscriptionRun: vi.fn(), cancelSubscriptionRun: vi.fn() }
}))

const confirm = vi.hoisted(() => {
    const mock = vi.fn((message, title, callback) => callback(true))
    globalThis.window.Dashboard = { confirm: mock, alert: vi.fn() }
    return mock
})

import ApiService from '../../utils/ApiService.js'
import RunsTab from './RunsTab.vue'

const run = (Id, SubscriptionId, extra = {}) => ({
    Id, SubscriptionId, SubscriptionName: `Abo ${SubscriptionId}`, Status: 'Finished', Stage: 'Checking', Progress: 100,
    StartedAt: '2026-12-25T00:10:00Z', EndedAt: '2026-12-25T00:11:23Z', ErrorMessage: null, Total: 5, New: 0, Failed: 0, Waiting: 0, Skipped: 0, Existing: 0, Log: null, ...extra
})
const log = title => [{ Outcome: 'New', Title: title, Text: `${title}.mkv`, Channel: 'ARD', BroadcastAt: '2026-12-18T19:15:00Z', WebsiteUrl: null }]
const cards = wrapper => wrapper.findAll('.run-card')

async function open(runs, props = {}) {
    ApiService.getSubscriptionRuns.mockResolvedValue(runs)
    const wrapper = mount(RunsTab, { props })
    await flushPromises()
    return wrapper
}

describe('RunsTab', () => {
    beforeEach(() => {
        vi.useFakeTimers()
        vi.clearAllMocks()
        ApiService.getSubscriptionRun.mockImplementation(async id => run(id, 'a', { New: 1, Log: log(`Folge aus ${id}`) }))
        ApiService.getRunsOfSubscription.mockResolvedValue([])
    })

    afterEach(() => vi.useRealTimers())

    it('List_ShouldShowTheLatestRunOfEachSubscription_ActiveOnesFirst', async () => {
        // Act
        const wrapper = await open([
            run('3', 'a', { New: 2, Existing: 41 }),
            run('2', 'b', { Status: 'Running', Progress: 62.4, New: 1 }),
            run('1', 'a', { New: 7 }),
            run('0', 'c', { Status: 'Failed', ErrorMessage: 'kaputt' })
        ])

        // Assert
        expect(cards(wrapper).map(card => card.find('.run-name').text())).toEqual(['Abo b', 'Abo a', 'Abo c'])
        expect(cards(wrapper)[0].find('[role=progressbar]').attributes('aria-valuenow')).toBe('62')
        expect(cards(wrapper)[0].text()).toContain('Prüft die gefundenen Sendungen')
        expect(cards(wrapper)[1].text()).toContain('2 neu, 41 schon vorhanden')
        expect(cards(wrapper)[1].text()).not.toContain('7 neu')
        expect(cards(wrapper)[2].text()).toContain('kaputt')
        wrapper.unmount()
    })

    it('List_ShouldShowWhatIsRunning_BeforeWhatWaits_InTheOrderOfItsTurn', async () => {
        // Act: five were started one after another, the API names the latest first
        const wrapper = await open([
            run('6', 'e', { Status: 'Queued' }), run('5', 'd', { Status: 'Queued' }), run('4', 'c', { Status: 'Queued' }),
            run('3', 'b', { Status: 'Running' }), run('2', 'a'), run('1', 'c')
        ])

        // Assert
        expect(cards(wrapper).map(card => card.find('.run-name').text())).toEqual(['Abo b', 'Abo c', 'Abo d', 'Abo e', 'Abo a'])
        wrapper.unmount()
    })

    it('List_ShouldSayWhyItIsEmpty', async () => {
        const wrapper = await open([])

        expect(wrapper.text()).toContain('Es ist noch kein Abo gelaufen.')
        wrapper.unmount()
    })

    it('Card_ShouldShowTheLog_AndThatOfOlderRuns', async () => {
        // Arrange
        ApiService.getRunsOfSubscription.mockResolvedValue([run('2', 'a', { New: 1 }), run('1', 'a', { New: 3 }), run('0', 'a')])
        const wrapper = await open([run('2', 'a', { New: 1 })])

        // Act
        await wrapper.find('.run-toggle').trigger('click')
        await flushPromises()
        const latest = wrapper.find('.log-title').text()
        const choice = wrapper.findAll('.run-choice option').map(option => option.text().replace(/^.*\(/, '('))
        await wrapper.find('.run-choice select').setValue('1')
        await flushPromises()

        // Assert
        expect(ApiService.getRunsOfSubscription).toHaveBeenCalledExactlyOnceWith('a')
        expect(choice).toEqual(['(1 neu)', '(3 neu)', '(nichts Neues)'])
        expect(latest).toBe('Folge aus 2')
        expect(wrapper.find('.log-title').text()).toBe('Folge aus 1')
        expect(wrapper.find('.run-facts').text()).toBe('1 von 5 Sendungen geprüft, Dauer 1 min 23 s')
        await wrapper.find('.run-toggle').trigger('click')
        expect(wrapper.find('.run-details').exists()).toBe(false)
        wrapper.unmount()
    })

    it('Card_ShouldKnowTheRunThatHasJustEnded', async () => {
        // Arrange: the runs that have ended are only loaded again if there is another one
        ApiService.getRunsOfSubscription.mockResolvedValue([run('1', 'a')])
        const wrapper = await open([run('2', 'a', { Status: 'Running' }), run('1', 'a')], { open: 'a' })
        await vi.advanceTimersByTimeAsync(6000)
        const whileRunning = ApiService.getRunsOfSubscription.mock.calls.length

        // Act
        ApiService.getRunsOfSubscription.mockResolvedValue([run('2', 'a', { New: 4 }), run('1', 'a')])
        ApiService.getSubscriptionRuns.mockResolvedValue([run('2', 'a', { New: 4 })])
        await vi.advanceTimersByTimeAsync(9000)

        // Assert
        expect([whileRunning, ApiService.getRunsOfSubscription.mock.calls.length]).toEqual([1, 2])
        expect(wrapper.findAll('.run-choice option').map(option => option.element.value)).toEqual(['2', '1'])
        wrapper.unmount()
    })

    it('Card_ShouldLoadTheOlderRuns_AfterAFailure', async () => {
        // Arrange
        vi.spyOn(console, 'error').mockImplementation(() => {})
        ApiService.getRunsOfSubscription.mockRejectedValueOnce(new Error('500')).mockResolvedValue([run('2', 'a'), run('1', 'a')])
        const wrapper = await open([run('2', 'a')], { open: 'a' })
        const before = wrapper.find('.run-choice').exists()

        // Act
        await vi.advanceTimersByTimeAsync(3000)

        // Assert
        expect([before, wrapper.findAll('.run-choice option').length]).toEqual([false, 2])
        console.error.mockRestore()
        wrapper.unmount()
    })

    it('Card_ShouldBeOpen_WhenTheUserComesFromTheSubscription', async () => {
        const wrapper = await open([run('2', 'b'), run('1', 'a')], { open: 'a' })

        expect(ApiService.getSubscriptionRun).toHaveBeenCalledWith('1', 0)
        expect(cards(wrapper).map(card => card.find('.run-details').exists())).toEqual([false, true])
        wrapper.unmount()
    })

    it('Log_ShouldOnlyBeLoadedAgain_WhileTheRunGoesOn', async () => {
        // Arrange
        ApiService.getSubscriptionRun.mockImplementation(async id => run(id, 'a', { Status: 'Running', Log: [] }))
        const wrapper = await open([run('1', 'a', { Status: 'Running' })], { open: 'a' })

        // Act: it ends after the next refresh
        await vi.advanceTimersByTimeAsync(3000)
        const whileRunning = ApiService.getSubscriptionRun.mock.calls.length
        ApiService.getSubscriptionRuns.mockResolvedValue([run('1', 'a', { New: 1 })])
        ApiService.getSubscriptionRun.mockImplementation(async id => run(id, 'a', { New: 1, Log: log('Neu') }))
        await vi.advanceTimersByTimeAsync(9000)

        // Assert
        expect([whileRunning, ApiService.getSubscriptionRun.mock.calls.length]).toEqual([2, 3])
        expect(wrapper.find('.log-title').text()).toBe('Neu')
        wrapper.unmount()
    })

    it('Log_ShouldOnlyLoadWhatIsNew_WhileTheRunGoesOn', async () => {
        // Arrange
        const all = ['Eins', 'Zwei', 'Drei'].flatMap(log)
        let decided = 1
        ApiService.getSubscriptionRun.mockImplementation(async (id, from) => run(id, 'a', { Status: 'Running', New: decided, Log: all.slice(from, decided) }))
        const wrapper = await open([run('1', 'a', { Status: 'Running' })], { open: 'a' })

        // Act
        decided = 3
        await vi.advanceTimersByTimeAsync(3000)
        await vi.advanceTimersByTimeAsync(3000)

        // Assert
        expect(ApiService.getSubscriptionRun.mock.calls).toEqual([['1', 0], ['1', 1], ['1', 3]])
        expect(wrapper.findAll('.log-title').map(title => title.text())).toEqual(['Eins', 'Zwei', 'Drei'])
        wrapper.unmount()
    })

    it.each([
        [{ Status: 'Finished', ErrorMessage: 'Die Suche ist fehlgeschlagen' }, 'Mit Hinweis', 'status-hint'],
        [{ Status: 'Finished' }, 'Fertig', 'status-finished'],
        [{ Status: 'Failed', ErrorMessage: 'kaputt' }, 'Fehlgeschlagen', 'status-failed']
    ])('Status_ShouldNotLookGood_WhenSomethingIsMissing %o', async (latest, label, className) => {
        const wrapper = await open([run('1', 'a', latest)])

        const badge = wrapper.find('.status-badge')
        expect([badge.text(), badge.classes().includes(className)]).toEqual([label, true])
        wrapper.unmount()
    })

    it.each([
        [{ Total: 500, New: 3 }, '3 von 500 Sendungen geprüft'],
        [{ Total: 1, New: 0 }, '0 von 1 Sendung geprüft'],
        [{ Total: 1, New: 1 }, '1 Sendung geprüft'],
        [{ Total: 5, New: 1, Existing: 4 }, '5 Sendungen geprüft']
    ])('Facts_ShouldTellHowFarItGot %o', async (numbers, expected) => {
        ApiService.getSubscriptionRun.mockResolvedValue(run('1', 'a', { ...numbers, EndedAt: null, Log: [] }))

        const wrapper = await open([run('1', 'a')], { open: 'a' })

        expect(wrapper.find('.run-facts').text()).toBe(expected)
        wrapper.unmount()
    })

    it('Log_ShouldNotBeLoadedAgain_ForAnOlderRun', async () => {
        // Arrange
        const wrapper = await open([run('2', 'a'), run('1', 'a')], { open: 'a' })
        await wrapper.find('.run-choice select').setValue('1')
        await flushPromises()
        ApiService.getSubscriptionRun.mockClear()

        // Act
        await vi.advanceTimersByTimeAsync(9000)

        // Assert
        expect(ApiService.getSubscriptionRun).not.toHaveBeenCalled()
        expect(wrapper.find('.run-choice select').element.value).toBe('1')
        wrapper.unmount()
    })

    it('Refresh_ShouldIgnoreAnAnswer_ThatWasOvertaken', async () => {
        // Arrange: a refresh is on its way when the user ends the run
        const wrapper = await open([run('1', 'a', { Status: 'Running' })])
        let answerLate
        ApiService.getSubscriptionRuns.mockImplementationOnce(() => new Promise(resolve => { answerLate = resolve }))
        await vi.advanceTimersByTimeAsync(3000)
        ApiService.getSubscriptionRuns.mockResolvedValue([run('1', 'a', { Status: 'Cancelled' })])

        // Act
        await wrapper.find('.btn-cancel').trigger('click')
        await flushPromises()
        answerLate([run('1', 'a', { Status: 'Running' })])
        await flushPromises()

        // Assert
        expect(wrapper.find('.status-badge').text()).toBe('Abgebrochen')
        wrapper.unmount()
    })

    it('Refresh_ShouldStop_WhenTheTabIsClosed', async () => {
        const wrapper = await open([])
        await vi.advanceTimersByTimeAsync(3000)

        wrapper.unmount()
        await vi.advanceTimersByTimeAsync(30000)

        expect(ApiService.getSubscriptionRuns).toHaveBeenCalledTimes(2)
    })

    it('Refresh_ShouldGoOn_AfterAnError', async () => {
        // Arrange
        ApiService.getSubscriptionRuns.mockRejectedValueOnce(new Error('offline'))
        const wrapper = mount(RunsTab)
        await flushPromises()
        const before = wrapper.text()
        ApiService.getSubscriptionRuns.mockResolvedValue([run('1', 'a')])

        // Act
        await vi.advanceTimersByTimeAsync(3000)

        // Assert
        expect(before).toContain('Fehler beim Laden')
        expect(wrapper.text()).not.toContain('Fehler beim Laden')
        expect(cards(wrapper).length).toBe(1)
        wrapper.unmount()
    })

    it('Cancel_ShouldOnlyBeOffered_ForWhatIsNotOver', async () => {
        // Arrange
        const wrapper = await open([run('2', 'a', { Status: 'Queued' }), run('1', 'b')])

        // Act
        const buttons = wrapper.findAll('.btn-cancel')
        await buttons[0].trigger('click')
        await flushPromises()

        // Assert
        expect(buttons.length).toBe(1)
        expect(confirm).toHaveBeenCalledOnce()
        expect(ApiService.cancelSubscriptionRun).toHaveBeenCalledWith('2')
        wrapper.unmount()
    })
})
