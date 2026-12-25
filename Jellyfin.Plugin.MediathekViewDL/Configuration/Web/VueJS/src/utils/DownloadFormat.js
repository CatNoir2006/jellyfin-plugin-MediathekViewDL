/**
 * How the download queue is shown: one entry for each episode or film, with all its versions.
 */

const ACTIVE = ['Queued', 'Downloading', 'Processing']

// What the user has to know first. The status of an episode is the first one that any of its versions has.
const BY_IMPORTANCE = ['Downloading', 'Processing', 'Queued', 'Failed', 'Cancelled', 'Finished']

const languageNames = new Intl.DisplayNames(['de'], { type: 'language' })

export const isCancellable = status => ACTIVE.includes(status)

/** "Beforeigners - S01E02 - Mörderische Zeiten". All episodes of a series can have the same title. */
export function getEpisodeTitle(job) {
    const info = job.ItemInfo
    if (!info) return job.Title
    const pad = number => String(number).padStart(2, '0')
    const number = info.SeasonNumber != null && info.EpisodeNumber != null ? `S${pad(info.SeasonNumber)}E${pad(info.EpisodeNumber)}`
        : info.AbsoluteEpisodeNumber != null ? `Folge ${info.AbsoluteEpisodeNumber}`
            : null
    // The user can keep the title of the broadcaster, "Das Brot (S01/E02)".
    if (!number || /S\d+\s*\/?\s*E\d+/i.test(job.Title)) return job.Title
    return [info.Topic, info.PartNumber != null ? `${number} Teil ${info.PartNumber}` : number, job.Title].filter(Boolean).join(' - ')
}

/** "Französisch", "Deutsch, Audiodeskription". */
export function getVersionName(job) {
    const info = job.ItemInfo ?? {}
    return [
        getLanguageName(info.Language),
        info.HasAudiodescription && 'Audiodeskription',
        info.HasClearLanguage && 'Klare Sprache',
        info.HasSignLanguage && 'Gebärdensprache'
    ].filter(Boolean).join(', ')
}

function getLanguageName(code) {
    if (!code) return 'Deutsch'
    if (code === 'und') return 'Originalversion'
    try {
        return languageNames.of(code)
    } catch {
        return code
    }
}

/**
 * Puts the versions of an episode together. If one was tried again, only the last attempt counts.
 * @param {Array} downloads - The queue, newest first
 * @returns {Array} - The episodes, newest first
 */
export function groupDownloads(downloads) {
    const groups = new Map()
    for (const download of downloads) {
        const key = JSON.stringify([download.SubscriptionId, download.Job.Group ?? download.Job.ItemId])
        if (!groups.has(key)) groups.set(key, [])
        const versions = groups.get(key)

        // Not by the ID, that can be another one in the next run. By hand, the user can load the same one into two folders.
        const isOutdated = download.SubscriptionId && !isCancellable(download.Status)
            && versions.some(newer => getVersionName(newer.Job) === getVersionName(download.Job))
        if (!isOutdated) versions.push(download)
    }

    return [...groups].map(([key, versions]) => ({
        key,
        versions,
        title: getEpisodeTitle(versions[0].Job),
        status: BY_IMPORTANCE.find(status => versions.some(version => version.Status === status)) ?? versions[0].Status,
        progress: versions.reduce((sum, version) => sum + (isCancellable(version.Status) ? version.Progress ?? 0 : 100), 0) / versions.length,
        errors: [...new Set(versions.map(version => version.ErrorMessage).filter(Boolean))]
    }))
}
