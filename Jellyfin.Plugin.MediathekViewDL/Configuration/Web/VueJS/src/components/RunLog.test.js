import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import RunLog from './RunLog.vue'

const entry = (Outcome, Title, extra = {}) => ({ Outcome, Title, Text: `Grund für ${Title}`, Channel: 'ARTE.DE', BroadcastAt: '2026-12-18T19:15:00Z', WebsiteUrl: null, ...extra })
const titles = wrapper => wrapper.findAll('.log-title').map(title => title.text())
const filter = (wrapper, name) => wrapper.findAll('.filter').find(button => button.text().startsWith(name))

describe('RunLog', () => {
    const entries = [entry('New', 'Das Brot'), entry('Skipped', 'Das Rad'), entry('Existing', 'Der Hut'), entry('Failed', 'Die Ente')]

    it('Log_ShouldHideWhatIsAlreadyThere_UntilTheUserWantsIt', async () => {
        // Arrange
        const wrapper = mount(RunLog, { props: { entries } })
        const before = titles(wrapper)

        // Act
        await filter(wrapper, 'Schon vorhanden').trigger('click')
        await filter(wrapper, 'Übersprungen').trigger('click')

        // Assert
        expect(before).toEqual(['Das Brot', 'Die Ente', 'Das Rad'])
        expect(titles(wrapper)).toEqual(['Das Brot', 'Die Ente', 'Der Hut'])
        expect(filter(wrapper, 'Übersprungen').attributes('aria-pressed')).toBe('false')
    })

    it('Log_ShouldHaveOneLineForEachEpisode_WithItsVersionsBelow', async () => {
        // Arrange: arte's own versions, what MediathekView had before, and a film that is there already
        const version = (Outcome, Version, Text) => entry(Outcome, 'S01E02 - Mörderische Zeiten', { Episode: '129848-002-A', Version, Text })
        const wrapper = mount(RunLog, {
            props: {
                entries: [
                    entry('Skipped', 'Beforeigners - Saison 1 (2/6)', { Episode: '129848-002-A', Text: 'Stattdessen zählen die Fassungen, die arte selbst nennt' }),
                    version('New', 'Deutsch', 'a.mkv'),
                    version('New', 'Norwegisch', 'a.nor.mka'),
                    entry('Skipped', 'Das Brot (Französisch)', { Episode: 'Das Brot', Text: 'Sprache ist im Abo nicht ausgewählt: Französisch' }),
                    entry('Existing', 'Das Brot', { Episode: 'Das Brot', Version: 'Deutsch', Text: 'Steht schon im Download-Verlauf' })
                ]
            }
        })
        await filter(wrapper, 'Schon vorhanden').trigger('click')
        const reasons = () => wrapper.findAll('.log-reason').map(reason => reason.text())
        const closed = reasons()

        // Act
        await wrapper.find('.log-more').trigger('click')

        // Assert: the languages that are not wanted do not matter if the film is there
        expect(titles(wrapper)).toEqual(['S01E02 - Mörderische Zeiten', 'Das Brot'])
        expect(wrapper.findAll('.filter').map(button => button.text())).toEqual(['Neu 1', 'Schon vorhanden 1'])
        expect(closed).toEqual(['Deutsch, Norwegisch', 'Steht schon im Download-Verlauf'])
        expect(wrapper.findAll('.log-version').map(line => ['strong', '.log-meta', '.log-reason'].map(part => line.find(part).text()))).toEqual([
            ['Deutsch', 'Neu', 'a.mkv'],
            ['Norwegisch', 'Neu', 'a.nor.mka'],
            ['Beforeigners - Saison 1 (2/6)', 'Übersprungen', 'Stattdessen zählen die Fassungen, die arte selbst nennt']
        ])
    })

    it('Log_ShouldShowAFailure_AlsoIfTheRestOfTheEpisodeIsNew', () => {
        const wrapper = mount(RunLog, {
            props: { entries: [entry('New', 'Das Brot', { Episode: '1', Version: 'Deutsch' }), entry('Failed', 'Das Brot', { Episode: '1', Version: 'Französisch', Text: 'Keine Videoadresse' })] }
        })

        expect(wrapper.find('.log-entry .outcome').text()).toBe('Fehlgeschlagen')
        expect(wrapper.find('.log-reason').text()).toBe('Keine Videoadresse')
    })

    it('Log_ShouldNameTheVersion_IfItIsTheOnlyEntry', () => {
        const wrapper = mount(RunLog, { props: { entries: [entry('Skipped', 'Das Brot', { Episode: '1', Version: 'Französisch' })] } })

        expect(wrapper.find('.log-meta').text()).toContain('Französisch, ARTE.DE')
    })

    it('Log_ShouldStartWithWhatIsNew_AfterHundredsThatWereLeftOut', () => {
        // Arrange: with the versions of arte, the replaced entries are decided first
        const replaced = Array.from({ length: 294 }, (_, i) => entry('Skipped', `Alt ${i}`))

        // Act
        const wrapper = mount(RunLog, { props: { entries: [...replaced, entry('Waiting', 'Später'), entry('New', 'Neu 1'), entry('Failed', 'Kaputt'), entry('New', 'Neu 2')] } })

        // Assert
        expect(titles(wrapper).slice(0, 5)).toEqual(['Neu 1', 'Neu 2', 'Kaputt', 'Später', 'Alt 0'])
    })

    it('Log_ShouldShowWhatIsAlreadyThere_AsLongAsThereIsNothingElse', async () => {
        // Arrange: it was opened before the run found anything
        const wrapper = mount(RunLog, { props: { entries: [] } })

        // Act
        await wrapper.setProps({ entries: [entry('Existing', 'Der Hut')] })
        const alone = titles(wrapper)
        await wrapper.setProps({ entries: [entry('Existing', 'Der Hut'), entry('New', 'Das Brot')] })
        const withOthers = titles(wrapper)
        await filter(wrapper, 'Neu').trigger('click')

        // Assert: what the user chooses stays
        expect([alone, withOthers, titles(wrapper)]).toEqual([['Der Hut'], ['Das Brot'], []])
    })

    it('Log_ShouldOnlyOfferFilters_ForWhatThereIs', () => {
        const wrapper = mount(RunLog, { props: { entries: entries.slice(0, 2) } })

        expect(wrapper.findAll('.filter').map(button => button.text())).toEqual(['Neu 1', 'Übersprungen 1'])
    })

    it.each([
        ['rad', ['Das Rad']],
        ['GRUND FÜR DIE', ['Die Ente']],
        ['arte', ['Das Brot', 'Die Ente', 'Das Rad']],
        ['Hut', []] // hidden by the filter
    ])('Search_ShouldLookEverywhere_For %s', async (query, expected) => {
        const wrapper = mount(RunLog, { props: { entries } })

        await wrapper.find('input').setValue(query)

        expect(titles(wrapper)).toEqual(expected)
        expect(wrapper.text().includes('Nichts davon passt')).toBe(expected.length === 0)
    })

    it.each([
        ['https://www.arte.tv/de/videos/1/', 'https://www.arte.tv/de/videos/1/'],
        ['javascript:alert(1)', undefined],
        [null, undefined]
    ])('Title_ShouldOnlyLinkToWebPages_For %s', (WebsiteUrl, expected) => {
        const wrapper = mount(RunLog, { props: { entries: [entry('New', 'Das Brot', { WebsiteUrl })] } })

        expect(wrapper.find('.log-title').attributes('href')).toBe(expected)
    })

    it('Log_ShouldTell_WhenItIsNotComplete', async () => {
        // Arrange: of an older run, only the numbers are left
        const wrapper = mount(RunLog, { props: { entries: entries.slice(0, 1), counts: { New: 1, Existing: 412, Skipped: 0 } } })

        // Act
        const before = wrapper.text()
        await filter(wrapper, 'Schon vorhanden').trigger('click')

        // Assert
        expect(filter(wrapper, 'Schon vorhanden').text()).toBe('Schon vorhanden 412')
        expect(before).not.toContain('nicht jeder Eintrag')
        expect(wrapper.text()).toContain('nicht jeder Eintrag')
    })

    it('Log_ShouldShowLongListsInParts', async () => {
        // Arrange
        const wrapper = mount(RunLog, { props: { entries: Array.from({ length: 450 }, (_, i) => entry('Skipped', `Folge ${i}`)) } })
        const before = titles(wrapper).length

        // Act
        await wrapper.find('.btn').trigger('click')

        // Assert
        expect([before, titles(wrapper).length, wrapper.find('.btn').text()]).toEqual([200, 400, 'Weitere anzeigen (50)'])
        await wrapper.find('input').setValue('Folge')
        expect(titles(wrapper).length).toBe(200)
    })
})
