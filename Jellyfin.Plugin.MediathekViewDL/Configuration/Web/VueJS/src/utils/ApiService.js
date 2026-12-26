/**
 * API Service for communicating with the MediathekViewDL API
 * Provides helper functions for API communication
 */
class ApiService {
    constructor() {
        this.apiClient = window.ApiClient ?? null
    }

    /**
     * Build query string from object
     * @private
     */
    buildQueryParams(params = {}) {
        if (!params || Object.keys(params).length === 0) {
            return ''
        }

        const searchParams = new URLSearchParams()
        Object.entries(params).forEach(([key, value]) => {
            if (value !== null && value !== undefined && value !== '') {
                searchParams.append(key, value)
            }
        })

        const queryString = searchParams.toString()
        return queryString ? '?' + queryString : ''
    }

    /**
     * Search for media items
     * @param {Object} filters - Search filters
     * @returns {Promise<Array>} - List of items
     */
    async search(filters = {}) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const queryString = this.buildQueryParams(filters)
        const url = this.apiClient.getUrl('MediathekViewDL/Search' + queryString)
        console.log(`📥 GET MediathekViewDL/Search`, filters)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ Search success`)
            return response
        } catch (error) {
            console.error(`❌ Search failed:`, error)
            throw error
        }
    }

    /**
     * Get all available channels
     * @returns {Promise<Array<string>>} - List of channel names
     */
    async getChannels() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Search/Channels')
        console.log(`📥 GET Search/Channels`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetChannels success`)
            return response
        } catch (error) {
            console.error(`❌ GetChannels failed:`, error)
            throw error
        }
    }

    /**
     * Get all available topics
     * @returns {Promise<Array<string>>} - List of topic names
     */
    async getTopics() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Search/Topics')
        console.log(`📥 GET Search/Topics`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetTopics success`)
            return response
        } catch (error) {
            console.error(`❌ GetTopics failed:`, error)
            throw error
        }
    }

    /**
     * Get search criteria
     * @param {Object} params - Search parameters
     * @returns {Promise<Array>} - Criteria objects
     */
    async getSearchCriteria(params = {}) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const queryString = this.buildQueryParams(params)
        const url = this.apiClient.getUrl('MediathekViewDL/Search/Criteria' + queryString)
        console.log(`📥 GET MediathekViewDL/Search/Criteria`, params)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetSearchCriteria success`)
            return response
        } catch (error) {
            console.error(`❌ GetSearchCriteria failed:`, error)
            throw error
        }
    }

    /**
     * Parse search item into video information
     * @param {Object} item - Result item
     * @returns {Promise<Object>} - Parsed video info
     */
    async parseItem(item) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Items/Parse')
        console.log(`📤 POST Items/Parse`, item)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url,
                data: JSON.stringify(item),
                contentType: 'application/json',
                processData: false
            })
            console.log(`✅ ParseItem success:`, response)
            
            if (response && typeof response.json === 'function') {
                return await response.json()
            }
            return response
        } catch (error) {
            console.error(`❌ ParseItem failed:`, error)
            throw error
        }
    }

    /**
     * Get recommended download path for item
     * @param {Object} videoInfo - Video information (Topic, Title)
     * @returns {Promise<Object>} - Recommended path object
     */
    async getRecommendedPath(videoInfo) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Items/RecommendedPath')
        console.log(`📤 POST Items/RecommendedPath`, videoInfo)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url,
                data: JSON.stringify(videoInfo),
                contentType: 'application/json',
                processData: false
            })
            console.log(`✅ GetRecommendedPath success:`, response)
            
            if (response && typeof response.json === 'function') {
                return await response.json()
            }
            return response
        } catch (error) {
            console.error(`❌ GetRecommendedPath failed:`, error)
            throw error
        }
    }

    /**
     * Start simple download for item
     * @param {Object} item - Item to download
     * @returns {Promise<string>} - Response message
     */
    async downloadItem(item) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads')
        console.log(`📤 POST Downloads`, item.Title)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url,
                data: JSON.stringify(item),
                contentType: 'application/json',
                processData: false
            })
            console.log(`✅ DownloadItem success`)
            return response
        } catch (error) {
            console.error(`❌ DownloadItem failed:`, error)
            throw error
        }
    }

    /**
     * Start advanced download with custom options
     * @param {Object} options - Download options
     * @returns {Promise<string>} - Response message
     */
    async advancedDownload(options) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads/Advanced')
        console.log(`📤 POST Downloads/Advanced`, options.FileName)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url,
                data: JSON.stringify(options),
                contentType: 'application/json',
                processData: false
            })
            console.log(`✅ AdvancedDownload success`)
            return response
        } catch (error) {
            console.error(`❌ AdvancedDownload failed:`, error)
            throw error
        }
    }

    /**
     * Get active downloads
     * @returns {Promise<Array>} - List of active downloads
     */
    async getActiveDownloads() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads/Active')
        console.log(`📥 GET Downloads/Active`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetActiveDownloads success`)
            return response
        } catch (error) {
            console.error(`❌ GetActiveDownloads failed:`, error)
            throw error
        }
    }

    /**
     * Get grouped download history
     * @returns {Promise<Array>} - Grouped download history
     */
    async getDownloadHistory() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads/History/Grouped')
        console.log(`📥 GET Downloads/History/Grouped`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetDownloadHistory success`)
            return response
        } catch (error) {
            console.error(`❌ GetDownloadHistory failed:`, error)
            throw error
        }
    }

    /**
     * Cancel a specific download
     * @param {string} id - Download ID
     * @returns {Promise<any>} - Response
     */
    async cancelDownload(id) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads/' + id)
        console.log(`🗑️ DELETE Downloads/${id}`)

        try {
            const response = await this.apiClient.ajax({
                type: 'DELETE',
                url: url
            })
            console.log(`✅ CancelDownload success`)
            return response
        } catch (error) {
            console.error(`❌ CancelDownload failed:`, error)
            throw error
        }
    }

    /**
     * Cancel all downloads
     * @returns {Promise<any>} - Response
     */
    async cancelAllDownloads() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads')
        console.log(`🗑️ DELETE Downloads (all)`)

        try {
            const response = await this.apiClient.ajax({
                type: 'DELETE',
                url: url
            })
            console.log(`✅ CancelAllDownloads success`)
            return response
        } catch (error) {
            console.error(`❌ CancelAllDownloads failed:`, error)
            throw error
        }
    }

    /**
     * Clear inactive downloads
     * @returns {Promise<any>} - Response
     */
    async clearInactiveDownloads() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Downloads/ClearInactive')
        console.log(`📤 POST Downloads/ClearInactive`)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url
            })
            console.log(`✅ ClearInactiveDownloads success`)
            return response
        } catch (error) {
            console.error(`❌ ClearInactiveDownloads failed:`, error)
            throw error
        }
    }

    /**
     * Get all subscriptions
     * @returns {Promise<Array>} - List of subscriptions
     */
    async getSubscriptions() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Subscriptions')
        console.log(`📥 GET Subscriptions`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetSubscriptions success`)
            return response
        } catch (error) {
            console.error(`❌ GetSubscriptions failed:`, error)
            throw error
        }
    }

    /**
     * Delete a subscription
     * @param {string} id - Subscription ID
     * @returns {Promise<any>} - Response
     */
    async deleteSubscription(id) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Subscriptions/' + id)
        console.log(`🗑️ DELETE Subscriptions/${id}`)

        try {
            const response = await this.apiClient.ajax({
                type: 'DELETE',
                url: url
            })
            console.log(`✅ DeleteSubscription success`)
            return response
        } catch (error) {
            console.error(`❌ DeleteSubscription failed:`, error)
            throw error
        }
    }

    /**
     * Save/Update a subscription
     * @param {Object} sub - Subscription object
     * @returns {Promise<any>} - Response
     */
    async saveSubscription(sub) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        const isNew = !sub.Id
        const url = this.apiClient.getUrl('MediathekViewDL/Subscriptions' + (isNew ? '' : '/' + sub.Id))
        console.log(`📤 ${isNew ? 'POST' : 'PUT'} Subscriptions`, sub)
        try {
            const response = await this.apiClient.ajax({
                type: isNew ? 'POST' : 'PUT',
                url: url,
                data: JSON.stringify(sub),
                contentType: 'application/json'
            })
            return response
        } catch (error) {
            console.error(`❌ SaveSubscription failed:`, error)
            throw error
        }
    }

    /**
     * Test a subscription
     * @param {Object} sub - Subscription object
     * @returns {Promise<any>} - Test results
     */
    async testSubscription(sub) {
        return this.sendJson('POST', 'MediathekViewDL/Subscriptions/Test/Run', sub)
    }

    /**
     * Reset subscription history
     * @param {string} id - Subscription ID
     * @returns {Promise<any>} - Response
     */
    async resetSubscriptionHistory(id) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Subscriptions/' + id + '/ResetHistory')
        console.log(`📤 POST Subscriptions/${id}/ResetHistory`)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url
            })
            console.log(`✅ ResetSubscriptionHistory success`, response)
            return response
        } catch (error) {
            console.error(`❌ ResetSubscriptionHistory failed:`, error)
            throw error
        }
    }

    /**
     * Run a subscription in the background
     * @param {string} id - Subscription ID
     * @returns {Promise<Object>} - The new run, or the one that has not ended yet
     */
    async startSubscriptionRun(id) {
        return this.sendJson('POST', 'MediathekViewDL/Subscriptions/' + id + '/Runs')
    }

    /**
     * Get the last run of each subscription and those that have not ended yet, newest first
     * @returns {Promise<Array>} - The runs without their log
     */
    async getSubscriptionRuns() {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return this.apiClient.getJSON(this.apiClient.getUrl('MediathekViewDL/Subscriptions/Runs'))
    }

    /**
     * Get the runs of a subscription that have ended, newest first
     * @param {string} id - ID of the subscription
     * @returns {Promise<Array>} - The runs of the last 90 days without their log
     */
    async getRunsOfSubscription(id) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return this.apiClient.getJSON(this.apiClient.getUrl('MediathekViewDL/Subscriptions/' + id + '/Runs'))
    }

    /**
     * Get a run with its log
     * @param {string} runId - ID of the run
     * @param {number} from - How many entries of the log to leave out, because they are known already
     * @returns {Promise<Object>} - The run
     */
    async getSubscriptionRun(runId, from = 0) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return this.apiClient.getJSON(this.apiClient.getUrl('MediathekViewDL/Subscriptions/Runs/' + runId, { from }))
    }

    /**
     * End a run. What it already put into the download queue stays there
     * @param {string} runId - ID of the run
     * @returns {Promise<any>} - Response
     */
    async cancelSubscriptionRun(runId) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return this.apiClient.ajax({ type: 'DELETE', url: this.apiClient.getUrl('MediathekViewDL/Subscriptions/Runs/' + runId) })
    }

    /**
     * Send a request that is answered with JSON
     * @private
     */
    async sendJson(type, path, data) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const response = await this.apiClient.ajax({
            type,
            url: this.apiClient.getUrl(path),
            dataType: 'json',
            ...(data === undefined ? {} : { data: JSON.stringify(data), contentType: 'application/json' })
        })

        // Depending on the version of Jellyfin, it is already read or not.
        return response && typeof response.json === 'function' ? response.json() : response
    }

    /**
     * Set subscription active state
     * @param {string} id - Subscription ID
     * @param {boolean} active - Active state
     * @returns {Promise<boolean>} - New active state
     */
    async setSubscriptionActive(id, active) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Subscriptions/' + id + '/Active?active=' + active)
        console.log(`📤 POST Subscriptions/${id}/Active?active=${active}`)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url
            })
            console.log(`✅ SetSubscriptionActive success, response:`, response)

            // Return the boolean state - response should be a boolean or string 'true'/'false'
            if (typeof response === 'boolean') {
                return response
            }
            if (typeof response === 'string') {
                return response.toLowerCase() === 'true'
            }
            if (typeof response === 'number') {
                return response === 1
            }
            return active
        } catch (error) {
            console.error(`❌ SetSubscriptionActive failed:`, error)
            throw error
        }
    }

    /**
     * Get plugin configuration
     * @param {string} pluginId - Plugin ID
     * @returns {Promise<Object>} - Plugin configuration
     */
    async getPluginConfig(pluginId) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return await this.apiClient.getPluginConfiguration(pluginId)
    }

    /**
     * Update plugin configuration
     * @param {string} pluginId - Plugin ID
     * @param {Object} config - Configuration object
     * @returns {Promise<any>} - Response
     */
    async updatePluginConfig(pluginId, config) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return await this.apiClient.updatePluginConfiguration(pluginId, config)
    }

    /**
     * Notify the plugin that the configuration changed, so live settings
     * (e.g. the parallel download limit) apply without a restart.
     * @returns {Promise<any>} - Response
     */
    async notifyConfigChanged() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('MediathekViewDL/Plugin/ConfigurationChanged')
        console.log(`🔔 POST Plugin/ConfigurationChanged`)

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: url
            })
            return response
        } catch (error) {
            console.error(`❌ NotifyConfigChanged failed:`, error)
            throw error
        }
    }

    /**
     * Test the connection to the MediathekViewWeb server via its stats health endpoint.
     * @param {string|null} baseUrl - Optional base URL to test. When empty, the configured base URL is used.
     * @returns {Promise<Object>} - { Success, Message }
     */
    async testApiConnection(baseUrl) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        let url = 'MediathekViewDL/Plugin/TestApiConnection'
        if (baseUrl) {
            url += '?baseUrl=' + encodeURIComponent(baseUrl)
        }

        console.log(`🔌 POST Plugin/TestApiConnection`, baseUrl ? `baseUrl=${baseUrl}` : '(configured)')

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: this.apiClient.getUrl(url),
                dataType: 'json'
            })
            console.log(`✅ TestApiConnection response:`, response)
            return response
        } catch (error) {
            console.error(`❌ TestApiConnection failed:`, error)
            throw error
        }
    }

    /**
     * Test the connection to the Zapp API server via its channelInfoList endpoint.
     * @param {string|null} baseUrl - Optional base URL to test. When empty, the configured base URL is used.
     * @returns {Promise<Object>} - { Success, Message }
     */
    async testZappConnection(baseUrl) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        let url = 'MediathekViewDL/Plugin/TestZappConnection'
        if (baseUrl) {
            url += '?baseUrl=' + encodeURIComponent(baseUrl)
        }

        console.log(`🔌 POST Plugin/TestZappConnection`, baseUrl ? `baseUrl=${baseUrl}` : '(configured)')

        try {
            const response = await this.apiClient.ajax({
                type: 'POST',
                url: this.apiClient.getUrl(url),
                dataType: 'json'
            })
            console.log(`✅ TestZappConnection response:`, response)
            return response
        } catch (error) {
            console.error(`❌ TestZappConnection failed:`, error)
            throw error
        }
    }

    /**
     * Get all scheduled tasks
     * @returns {Promise<Array>} - List of tasks
     */
    async getScheduledTasks() {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return await this.apiClient.getScheduledTasks()
    }

    /**
     * Start a scheduled task
     * @param {string} id - Task ID
     * @returns {Promise<any>} - Response
     */
    async startScheduledTask(id) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        return await this.apiClient.startScheduledTask(id)
    }

    /**
     * Add Live TV Tuner Host
     * @param {Object} tunerHost
     */
    async addTunerHost(tunerHost) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        const url = this.apiClient.getUrl('LiveTv/TunerHosts')
        return await this.apiClient.ajax({
            type: 'POST',
            url: url,
            data: JSON.stringify(tunerHost),
            contentType: 'application/json'
        })
    }

    /**
     * Get the current Live TV configuration (includes TunerHosts + ListingProviders).
     * @returns {Promise<Object|null>} Live TV configuration object or null on failure
     */
    async getLiveTvConfig() {
        if (!this.apiClient) throw new Error('ApiClient not available')
        const url = this.apiClient.getUrl('System/Configuration/livetv')
        try {
            const response = await this.apiClient.getJSON(url)
            return response || null
        } catch (error) {
            console.error(`❌ GetLiveTvConfig failed:`, error)
            return null
        }
    }

    /**
     * Get available server log files
     * @returns {Promise<Array>} - List of log file info objects
     */
    async getServerLogs() {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('System/Logs')
        console.log(`📥 GET System/Logs`)

        try {
            const response = await this.apiClient.getJSON(url)
            console.log(`✅ GetServerLogs success`)
            return response
        } catch (error) {
            console.error(`❌ GetServerLogs failed:`, error)
            throw error
        }
    }

    /**
     * Get log file content as plain text
     * @param {string} name - Log file name
     * @returns {Promise<string>} - Log file content
     */
    async getLogFileContent(name) {
        if (!this.apiClient) throw new Error('ApiClient not available')

        const url = this.apiClient.getUrl('System/Logs/Log?name=' + encodeURIComponent(name))
        console.log(`📥 GET System/Logs/Log?name=${name}`)

        try {
            const response = await this.apiClient.ajax({
                type: 'GET',
                url: url,
                dataType: 'text'
            })
            console.log(`✅ GetLogFileContent success`)

            if (response && typeof response.text === 'function') {
                return await response.text()
            }
            return response
        } catch (error) {
            console.error(`❌ GetLogFileContent failed:`, error)
            throw error
        }
    }

    /**
     * Add Live TV Listing Provider
     * @param {Object} provider
     */
    async addListingProvider(provider) {
        if (!this.apiClient) throw new Error('ApiClient not available')
        const url = this.apiClient.getUrl('LiveTv/ListingProviders')
        return await this.apiClient.ajax({
            type: 'POST',
            url: url,
            data: JSON.stringify(provider),
            contentType: 'application/json'
        })
    }
}

// Export singleton instance
export default new ApiService()
