import { describe, it, expect, vi, beforeEach } from 'vitest'

const mounted = []
vi.mock('vue', async (importOriginal) => {
    const actual = await importOriginal()
    return {
        ...actual,
        createApp: () => ({
            mount: (container) => mounted.push(container),
            unmount: () => {}
        })
    }
})
vi.mock('./App.vue', () => ({ default: {} }))

function page() {
    const el = document.createElement('div')
    el.id = 'configPageVueJSPage'
    el.innerHTML = '<div id="app"></div>'
    return el
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0))

describe('main.js', () => {
    beforeEach(() => {
        mounted.length = 0
        document.body.innerHTML = ''
        window.Dashboard = {}
    })

    it('mounts the app on a page Jellyfin rebuilt after the module was loaded', async () => {
        // Arrange: the first page, present when the module runs once per browser session
        const first = page()
        document.body.appendChild(first)
        const { default: controller } = await import('./main.js')
        await flush()
        mounted.length = 0 // in the test run the module also takes the dev-preview path

        // Jellyfin evicts the page and builds a new element for the next visit
        first.remove()
        const rebuilt = page()
        document.body.appendChild(rebuilt)

        // Act
        controller(rebuilt)
        rebuilt.dispatchEvent(new Event('pageshow'))
        await flush()

        // Assert
        expect(mounted).toEqual([rebuilt.querySelector('#app')])
    })

    it('hooks a page only once when the controller is called for an already hooked page', async () => {
        // Arrange
        const { default: controller } = await import('./main.js')
        await flush()
        mounted.length = 0
        const view = page()
        document.body.appendChild(view)

        // Act
        controller(view)
        controller(view)
        view.dispatchEvent(new Event('pageshow'))
        await flush()

        // Assert
        expect(mounted.length).toBe(1)
    })
})
