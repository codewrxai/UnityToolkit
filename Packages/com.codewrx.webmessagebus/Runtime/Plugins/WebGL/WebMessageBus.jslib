/**
 * Page side of the codewrx web message bus for Unity WebGL players (single-threaded builds, so nothing is proxied).
 *
 * Inbound: every window `message` event is checked first — its source must be the parent window and its origin must be
 * one of the exact allowed origins (a development player's `scheme://*.domain` pattern is resolved once, at install,
 * against `location.ancestorOrigins[0]`) — and only then is the envelope encoded and copied into one WebAssembly
 * buffer handed to the one registered C# callback. Outbound: C# hands over one encoded batch per frame; each envelope is posted to the parent with the
 * origin pinned by the handshake, and its bytes travel as a transferred ArrayBuffer.
 *
 * Buffer layout in both directions: a 4-byte little-endian UTF-8 byte length of a JSON array of envelopes, the JSON,
 * then every envelope's bytes back to back (named by `binaryOffset` / `binaryLength`).
 */
const WebMessageBusLibrary = {
    /** State shared by the exported functions. */
    $WebMessageBusState: {
        /** Tag every bridge envelope carries. Matches the Babylon Toolkit EventBus. */
        sourceTag: "eventbus",
        /** Size of the JSON length header, in bytes. */
        headerByteLength: 4,
        /** Calls the C# inbound callback with (pointer, length), or null when not installed. */
        invokeCallback: null,
        /** Origin wildcard: any parent origin (development players only; C# drops it in release). */
        anyOrigin: "*",
        /** Exact origins the host page may have. Never holds a subdomain pattern: those are resolved at install. */
        allowedOrigins: [],
        /** Whether a parent message dropped for its origin has been reported, so the console gets one error, not a flood. */
        hasReportedRefusedOrigin: false,
        /** Origin of the host that answered `bridge:hello`; outbound posts go only there. Null before the handshake. */
        hostOrigin: null,
        /** The installed window listener, kept so it can be removed. */
        listener: null,

        /**
         * Whether an event origin is one the settings allow.
         * @param {string} origin - The event's origin.
         * @returns {boolean} True when the origin is allowed.
         */
        isAllowedOrigin: function (origin) {
            const allowedOrigins = WebMessageBusState.allowedOrigins;
            return allowedOrigins.indexOf(WebMessageBusState.anyOrigin) !== -1 || allowedOrigins.indexOf(origin) !== -1;
        },

        /**
         * The embedding page's real origin, from `location.ancestorOrigins`, or null when the browser does not report it
         * or the player is not framed.
         * @returns {string|null} The parent origin.
         */
        knownParentOrigin: function () {
            const ancestors = window.location.ancestorOrigins;
            return ancestors && ancestors.length > 0 ? ancestors[0] : null;
        },

        /**
         * Whether an allow-list entry is a subdomain pattern `scheme://*.domain`. C# has already dropped malformed
         * entries, and patterns in release players (D1).
         * @param {string} entry - The allow-list entry.
         * @returns {boolean} True for a pattern.
         */
        isSubdomainPattern: function (entry) {
            return entry.indexOf("://*.") !== -1;
        },

        /**
         * Whether an origin matches a subdomain pattern: same scheme, a host ending in `.domain` below it, and no
         * explicit port.
         * @param {string} pattern - The pattern, for example `https://*.webcontainer-api.io`.
         * @param {string} origin - The origin to test, for example `https://abc.local-credentialless.webcontainer-api.io`.
         * @returns {boolean} True when the origin matches.
         */
        matchesSubdomainPattern: function (pattern, origin) {
            const separator = "://*";
            const separatorIndex = pattern.indexOf(separator);
            const schemePrefix = pattern.slice(0, separatorIndex) + "://";
            const domainSuffix = pattern.slice(separatorIndex + separator.length);
            if (origin.indexOf(schemePrefix) !== 0) return false;
            const host = origin.slice(schemePrefix.length);
            const subdomain = host.slice(0, host.length - domainSuffix.length);
            const endsInDomain = host.length > domainSuffix.length && host.slice(-domainSuffix.length) === domainSuffix;
            return endsInDomain && /^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$/.test(subdomain);
        },

        /**
         * Turns the configured entries into exact origins, once, at install: every subdomain pattern is replaced by the
         * real parent origin when that origin matches it, and dropped otherwise, so the per-message check stays exact
         * and `bridge:ready` never targets a pattern.
         * @param {string[]} configuredOrigins - The entries C# passed (exact origins, `*`, subdomain patterns).
         * @returns {string[]} The exact origins (and `*` when configured), without duplicates.
         */
        resolveAllowedOrigins: function (configuredOrigins) {
            const state = WebMessageBusState;
            const parentOrigin = state.knownParentOrigin();
            const resolvedOrigins = [];
            for (let i = 0; i < configuredOrigins.length; i++) {
                const entry = configuredOrigins[i];
                let origin = entry;
                if (state.isSubdomainPattern(entry)) {
                    const parentMatches = parentOrigin !== null && state.matchesSubdomainPattern(entry, parentOrigin);
                    origin = parentMatches ? parentOrigin : null;
                }
                if (origin !== null && resolvedOrigins.indexOf(origin) === -1) resolvedOrigins.push(origin);
            }
            return resolvedOrigins;
        },

        /**
         * Reports, once per install, a message from the parent page that was dropped because its origin is not allowed.
         * @param {string} origin - The refused origin.
         */
        reportRefusedOrigin: function (origin) {
            if (WebMessageBusState.hasReportedRefusedOrigin) return;
            WebMessageBusState.hasReportedRefusedOrigin = true;
            console.error("[WebMessageBus] Dropped a message from the embedding page " + origin + ": it is not an allowed origin. Add it to WebMessageBusSettings.AllowedOrigins.");
        },

        /**
         * The target origins `bridge:ready` is posted to before the host is known: each allowed origin, exact by then —
         * subdomain patterns were resolved to the real parent origin (or dropped) at install, so none is ever a target.
         * A post whose target origin does not match the parent is dropped by the browser, so nothing leaks.
         * @returns {string[]} The target origins.
         */
        readyTargetOrigins: function () {
            return WebMessageBusState.allowedOrigins.slice();
        },

        /**
         * Posts one envelope to the parent page.
         * @param {object} envelope - The envelope.
         * @param {string} targetOrigin - The origin the parent must have.
         * @param {ArrayBuffer|null} binary - Bytes to transfer with it, or null.
         */
        postToParent: function (envelope, targetOrigin, binary) {
            if (window.parent === window) return;
            if (binary) {
                envelope.binary = binary;
                window.parent.postMessage(envelope, targetOrigin, [binary]);
                return;
            }
            window.parent.postMessage(envelope, targetOrigin);
        },

        /**
         * Reads the 4-byte little-endian length header at a WebAssembly address.
         * @param {number} pointer - Address of the header.
         * @returns {number} The JSON byte length.
         */
        readLength: function (pointer) {
            const heap = HEAPU8;
            return (heap[pointer] | (heap[pointer + 1] << 8) | (heap[pointer + 2] << 16) | (heap[pointer + 3] << 24)) >>> 0;
        },

        /**
         * Writes the 4-byte little-endian length header at a WebAssembly address.
         * @param {number} pointer - Address of the header.
         * @param {number} jsonLength - The JSON byte length.
         */
        writeLength: function (pointer, jsonLength) {
            const heap = HEAPU8;
            heap[pointer] = jsonLength & 0xff;
            heap[pointer + 1] = (jsonLength >>> 8) & 0xff;
            heap[pointer + 2] = (jsonLength >>> 16) & 0xff;
            heap[pointer + 3] = (jsonLength >>> 24) & 0xff;
        },

        /**
         * Builds the envelope C# receives: the page's envelope without its bytes, plus where the bytes sit.
         * @param {object} envelope - The page's envelope.
         * @param {number} binaryLength - Byte length of its bytes, or 0.
         * @returns {object} The envelope to encode.
         */
        inboundEnvelope: function (envelope, binaryLength) {
            const encoded = { source: envelope.source, message: envelope.message };
            if (envelope.data !== undefined) encoded.data = envelope.data;
            if (typeof envelope.requestId === "number") encoded.requestId = envelope.requestId;
            if (typeof envelope.replyTo === "number") encoded.replyTo = envelope.replyTo;
            if (binaryLength > 0) {
                encoded.binaryOffset = 0;
                encoded.binaryLength = binaryLength;
            }
            return encoded;
        },

        /**
         * Copies one accepted envelope into a fresh WebAssembly buffer, calls C#, then frees the buffer.
         * @param {object} envelope - The accepted envelope.
         */
        deliverToGame: function (envelope) {
            const binaryBytes = envelope.binary instanceof ArrayBuffer ? new Uint8Array(envelope.binary) : null;
            const binaryLength = binaryBytes ? binaryBytes.length : 0;
            const json = JSON.stringify([WebMessageBusState.inboundEnvelope(envelope, binaryLength)]);
            const jsonLength = lengthBytesUTF8(json);
            const headerByteLength = WebMessageBusState.headerByteLength;
            const meaningfulLength = headerByteLength + jsonLength + binaryLength;
            // One extra byte for the terminator stringToUTF8 always writes; the bytes section then overwrites it.
            const buffer = _malloc(meaningfulLength + 1);
            WebMessageBusState.writeLength(buffer, jsonLength);
            stringToUTF8(json, buffer + headerByteLength, jsonLength + 1);
            if (binaryBytes) HEAPU8.set(binaryBytes, buffer + headerByteLength + jsonLength);
            try {
                WebMessageBusState.invokeCallback(buffer, meaningfulLength);
            } finally {
                _free(buffer);
            }
        },

        /**
         * The window `message` listener. Source and origin are checked before anything is copied.
         * @param {MessageEvent} event - The window message.
         */
        onWindowMessage: function (event) {
            if (event.source !== window.parent || window.parent === window) return;
            if (!WebMessageBusState.isAllowedOrigin(event.origin)) {
                WebMessageBusState.reportRefusedOrigin(event.origin);
                return;
            }
            const envelope = event.data;
            if (!envelope || envelope.source !== WebMessageBusState.sourceTag || typeof envelope.message !== "string") return;
            if (envelope.message === "bridge:hello") WebMessageBusState.hostOrigin = event.origin;
            if (!WebMessageBusState.invokeCallback) return;
            WebMessageBusState.deliverToGame(envelope);
        },

        /**
         * Posts every envelope of one decoded batch to the host.
         * @param {object[]} envelopes - The envelopes, in posting order.
         * @param {number} bytesSectionStart - Address of the batch's bytes section.
         */
        postBatch: function (envelopes, bytesSectionStart) {
            const targetOrigin = WebMessageBusState.hostOrigin;
            for (let i = 0; i < envelopes.length; i++) {
                const envelope = envelopes[i];
                let binary = null;
                if (typeof envelope.binaryLength === "number" && envelope.binaryLength > 0) {
                    const start = bytesSectionStart + envelope.binaryOffset;
                    // slice() copies out of WebAssembly memory into a buffer the page can own and transfer.
                    binary = HEAPU8.slice(start, start + envelope.binaryLength).buffer;
                }
                delete envelope.binaryOffset;
                delete envelope.binaryLength;
                WebMessageBusState.postToParent(envelope, targetOrigin, binary);
            }
        },
    },

    /**
     * Installs the window listener and posts `bridge:ready` to the parent page.
     * @param {number} callback - Pointer to the C# inbound callback, signature (pointer, length).
     * @param {number} allowedOriginsJsonPointer - UTF-8 JSON array of allowed origins (exact, `*`, or `scheme://*.domain`
     *     patterns resolved here against the real parent origin); empty means the page's own origin.
     * @param {number} protocolVersion - The bridge protocol version.
     */
    WebMessageBus_Install: function (callback, allowedOriginsJsonPointer, protocolVersion) {
        const state = WebMessageBusState;
        if (state.listener) window.removeEventListener("message", state.listener);
        const configuredOrigins = JSON.parse(UTF8ToString(allowedOriginsJsonPointer));
        state.allowedOrigins = configuredOrigins.length > 0 ? state.resolveAllowedOrigins(configuredOrigins) : [window.location.origin];
        state.hasReportedRefusedOrigin = false;
        state.invokeCallback = function (buffer, length) {
            {{{ makeDynCall('vii', 'callback') }}}(buffer, length);
        };
        state.hostOrigin = null;
        state.listener = state.onWindowMessage;
        window.addEventListener("message", state.listener);
        const readyTargets = state.readyTargetOrigins();
        for (let i = 0; i < readyTargets.length; i++) {
            state.postToParent({ source: state.sourceTag, message: "bridge:ready", data: { protocol: protocolVersion } }, readyTargets[i], null);
        }
    },

    /**
     * Posts one frame's batch to the host. Called at most once per frame, and only after the handshake.
     * @param {number} pointer - Address of the encoded batch.
     * @param {number} length - Length of the batch, in bytes.
     */
    WebMessageBus_Flush: function (pointer, length) {
        const state = WebMessageBusState;
        if (!state.hostOrigin || length < state.headerByteLength) return;
        const jsonLength = state.readLength(pointer);
        if (state.headerByteLength + jsonLength > length) return;
        const envelopes = JSON.parse(UTF8ToString(pointer + state.headerByteLength, jsonLength));
        state.postBatch(envelopes, pointer + state.headerByteLength + jsonLength);
    },

    /** Removes the window listener and forgets the callback and host. */
    WebMessageBus_Release: function () {
        const state = WebMessageBusState;
        if (state.listener) window.removeEventListener("message", state.listener);
        state.listener = null;
        state.invokeCallback = null;
        state.hostOrigin = null;
    },

    /**
     * Returns the scene the CodewrxBridge page template read from `?scene=`, as a string C# owns and frees.
     * @returns {number} Address of a UTF-8 string, empty when the page named no scene.
     */
    WebMessageBus_GetStartScene: function () {
        const bridge = window.codewrxBridge;
        const sceneName = bridge && typeof bridge.startScene === "string" ? bridge.startScene : "";
        const byteLength = lengthBytesUTF8(sceneName) + 1;
        const buffer = _malloc(byteLength);
        stringToUTF8(sceneName, buffer, byteLength);
        return buffer;
    },
};

autoAddDeps(WebMessageBusLibrary, "$WebMessageBusState");
mergeInto(LibraryManager.library, WebMessageBusLibrary);
