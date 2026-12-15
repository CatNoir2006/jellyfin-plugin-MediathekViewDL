import { createApp } from 'vue'
import './style.css'
import App from './App.vue'

let appInstance = null;

function mountApp(container) {
    if (!appInstance) {
        appInstance = createApp(App);
        appInstance.mount(container);
    }
}

function unmountApp() {
    if (appInstance) {
        appInstance.unmount();
        appInstance = null;
    }
}

const pageElementId = 'configPageVueJSPage';
const isStandalone = import.meta.env.DEV || !window.Dashboard;

// Jellyfin loads this module once per session but builds the page anew when it is navigated to
// again: handlers attached only to the element found at load time are lost with it, and the page
// stays empty until the browser is reloaded. Jellyfin calls the default export (the page's
// data-controller) with every page it builds - each one gets its handlers there.
function attach(page) {
    if (!page || page.__mvdlAttached) {
        return;
    }

    page.__mvdlAttached = true;

    // Remount on every pageshow so the configuration is fetched fresh.
    page.addEventListener('pageshow', () => {
        const container = page.querySelector('#app');
        if (container) {
            unmountApp();
            mountApp(container);
        }
    });

    page.addEventListener('pagehide', () => {
        unmountApp();
    });
}

export default function MediathekViewDLPage(view) {
    attach(view);
}

if (isStandalone) {
    // Standalone / dev-preview: mount immediately
    const container = document.getElementById(pageElementId)?.querySelector('#app');
    if (container) {
        mountApp(container);
    }
} else {
    attach(document.getElementById(pageElementId));
}
