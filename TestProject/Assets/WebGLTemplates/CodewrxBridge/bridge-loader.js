/**
 * Start-up script of the CodewrxBridge WebGL template.
 *
 * It creates the Unity instance on the full-window canvas, posts `OnLoadProgress` to the host page from the loader's
 * progress callback (before the player and its message bus exist), reads `?scene=` and hands it to the player through
 * `window.codewrxBridge.startScene` (read by the bus's page-side script), and draws nothing of its own.
 *
 * Progress is posted to the host's origin: `?hostOrigin=` when the host passes it, otherwise the origin of the page
 * that embedded the frame (`document.referrer`), otherwise this page's own origin. A post whose target origin does not
 * match the parent is dropped by the browser, so nothing leaks to an unexpected page.
 */
(function () {
    /** Tag every bridge envelope carries. Matches the Babylon Toolkit EventBus. */
    const MESSAGE_SOURCE_TAG = "eventbus";

    /** Game-to-host loading progress, data `{ progress }` from 0 to 100. */
    const LOAD_PROGRESS_MESSAGE = "OnLoadProgress";

    /** Game-to-host exit notice, data `{ code, message }`. */
    const EXIT_MESSAGE = "bridge:exit";

    /** Loader progress is a fraction; the host expects a percentage. */
    const PERCENT_SCALE = 100;

    /** Exit code posted when the Unity instance fails to start. */
    const START_FAILURE_CODE = 1;

    /**
     * The origin progress and start-up errors are posted to.
     * @param {URLSearchParams} query - This page's query parameters.
     * @returns {string} The target origin.
     */
    function resolveHostOrigin(query) {
        const requestedOrigin = query.get("hostOrigin");
        if (requestedOrigin) return requestedOrigin;
        if (document.referrer) return new URL(document.referrer).origin;
        return window.location.origin;
    }

    /**
     * Posts one envelope to the host page, when there is one.
     * @param {string} hostOrigin - The target origin.
     * @param {string} messageName - The message name.
     * @param {object} data - The payload.
     */
    function postToHost(hostOrigin, messageName, data) {
        if (window.parent === window) return;
        window.parent.postMessage({ source: MESSAGE_SOURCE_TAG, message: messageName, data: data }, hostOrigin);
    }

    /**
     * Returns a progress callback that posts whole-percent changes only.
     * @param {string} hostOrigin - The target origin.
     * @returns {(fraction: number) => void} The callback for `createUnityInstance`.
     */
    function createProgressReporter(hostOrigin) {
        let lastPercent = -1;
        return function (fraction) {
            const percent = Math.round(fraction * PERCENT_SCALE);
            if (percent === lastPercent) return;
            lastPercent = percent;
            postToHost(hostOrigin, LOAD_PROGRESS_MESSAGE, { progress: percent });
        };
    }

    /**
     * Loads Unity's loader script.
     * @param {string} loaderUrl - URL of `<build>.loader.js`.
     * @returns {Promise<void>} Resolves when `createUnityInstance` is defined.
     */
    function loadLoaderScript(loaderUrl) {
        return new Promise(function (resolve, reject) {
            const script = document.createElement("script");
            script.src = loaderUrl;
            script.onload = function () { resolve(); };
            script.onerror = function () { reject(new Error("Could not load " + loaderUrl)); };
            document.body.appendChild(script);
        });
    }

    /**
     * Starts the Unity player.
     * @param {HTMLCanvasElement} canvas - The full-window canvas.
     * @param {string} loaderUrl - URL of `<build>.loader.js`.
     * @param {object} config - The `createUnityInstance` configuration the template filled in.
     * @returns {Promise<object|null>} The Unity instance, or null when it failed to start.
     */
    async function start(canvas, loaderUrl, config) {
        const query = new URLSearchParams(window.location.search);
        const hostOrigin = resolveHostOrigin(query);
        window.codewrxBridge = { startScene: query.get("scene") || "", hostOrigin: hostOrigin, unityInstance: null };
        config.showBanner = function (message, type) {
            if (type === "error") console.error(message);
            else console.warn(message);
        };
        try {
            await loadLoaderScript(loaderUrl);
            const unityInstance = await createUnityInstance(canvas, config, createProgressReporter(hostOrigin));
            window.codewrxBridge.unityInstance = unityInstance;
            return unityInstance;
        } catch (error) {
            const message = error instanceof Error ? error.message : String(error);
            console.error("[CodewrxBridge] The Unity player failed to start: " + message);
            postToHost(hostOrigin, EXIT_MESSAGE, { code: START_FAILURE_CODE, message: message });
            return null;
        }
    }

    window.CodewrxBridgeLoader = { start: start };
})();
