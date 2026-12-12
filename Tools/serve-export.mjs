#!/usr/bin/env node
/**
 * Small static server for a Unity WebGL build (the Unity WebGL game platform).
 *
 *   node UnityToolkit/Tools/serve-export.mjs [--root <folder>] [--port <number>] [--allow-origin <origin|pattern>]...
 *
 * Defaults: root `UnityToolkit/Export`, port 8960, on the loopback addresses only (127.0.0.1 and ::1).
 *
 * - CORS follows one trust rule (D3): loopback origins (`http(s)://localhost`, `127.0.0.1`, `[::1]`, any port) are
 *   always allowed, plus each `--allow-origin` (repeatable) — an exact origin (`https://play.example.com`) or a
 *   subdomain pattern (`https://*.webcontainer-api.io`: any host below the domain, same scheme, no explicit port).
 *   Only an allowed origin gets `Access-Control-Allow-Origin` (its own origin, never `*`), and on a preflight
 *   `Access-Control-Allow-Private-Network: true`; any other origin gets neither. Every response carries
 *   `Vary: Origin`. Framing the player needs no CORS, so a page that only embeds it works from any origin.
 *
 * - Compressed build files (`*.gz`, `*.br`) are sent with the MIME type of the file they hold and the matching
 *   `Content-Encoding`, so the browser decompresses them and Unity needs no decompression fallback.
 * - `Cross-Origin-Resource-Policy: cross-origin` and `Cross-Origin-Embedder-Policy: credentialless` let a
 *   cross-origin-isolated parent (UnityTemplate's `/play`, COEP `credentialless`) frame the player and load its files.
 *   `Cross-Origin-Opener-Policy: same-origin` keeps the build isolated when it is opened on its own.
 * - Nothing is cached while iterating (`Cache-Control: no-store`).
 */
import { createReadStream } from "node:fs";
import { stat } from "node:fs/promises";
import { createServer } from "node:http";
import { extname, join, normalize, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

/** Folder of this script. */
const TOOLS_FOLDER = fileURLToPath(new URL(".", import.meta.url));

/** Build folder served when `--root` is not given. */
const DEFAULT_ROOT = resolve(TOOLS_FOLDER, "..", "Export");

/** Port used when `--port` is not given. */
const DEFAULT_PORT = 8960;

/** Loopback addresses the server listens on: both, so `localhost` works whichever one it resolves to. */
const LISTEN_ADDRESSES = ["127.0.0.1", "::1"];

/** File served for a folder request. */
const INDEX_FILE = "index.html";

/** HTTP status codes the server answers with. */
const HttpStatus = { Ok: 200, NoContent: 204, Forbidden: 403, NotFound: 404, MethodNotAllowed: 405 };

/** Exit code for a bad command line. */
const USAGE_EXIT_CODE = 2;

/** Command-line help, printed for `--help` and for a bad flag. */
const USAGE = `Usage: node UnityToolkit/Tools/serve-export.mjs [--root <folder>] [--port <number>] [--allow-origin <origin|pattern>]...

  --root <folder>          Build folder to serve (default: UnityToolkit/Export).
  --port <number>          Port on 127.0.0.1 and ::1 (default: ${DEFAULT_PORT}).
  --allow-origin <value>   Origin allowed to fetch the build with CORS, besides loopback origins, which are always
                           allowed. Repeatable. An exact origin (https://play.example.com) or a subdomain pattern
                           (https://*.webcontainer-api.io — any host below the domain, same scheme, no port), for
                           example the App Builder's WebContainer preview. Others get no CORS and no PNA headers.`;

/** An exact origin as browsers send it: lower-case scheme and host, optional port, no path. */
const EXACT_ORIGIN_FORMAT = /^[a-z][a-z0-9+.-]*:\/\/(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*|\[[0-9a-f:.]+\])(?::[0-9]{1,5})?$/;

/** A subdomain pattern `scheme://*.domain`: `*` is the whole first label, at least one dot in the domain, no port or path. */
const SUBDOMAIN_PATTERN_FORMAT = /^([a-z][a-z0-9+.-]*):\/\/\*((?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?){2,})$/;

/** Host names of a loopback origin, which is always allowed. */
const LOOPBACK_HOSTS = ["localhost", "127.0.0.1", "[::1]"];

/** Methods a preflight may ask for. */
const ALLOWED_METHODS = "GET, HEAD";

/** MIME types by file extension; anything else is served as bytes. */
const CONTENT_TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "application/javascript; charset=utf-8",
    ".mjs": "application/javascript; charset=utf-8",
    ".css": "text/css; charset=utf-8",
    ".json": "application/json; charset=utf-8",
    ".wasm": "application/wasm",
    ".data": "application/octet-stream",
    ".symbols.json": "application/json; charset=utf-8",
    ".png": "image/png",
    ".jpg": "image/jpeg",
    ".ico": "image/x-icon",
    ".svg": "image/svg+xml",
    ".txt": "text/plain; charset=utf-8",
};

/** `Content-Encoding` values by compressed-file extension. */
const CONTENT_ENCODINGS = { ".gz": "gzip", ".br": "br" };

/** Headers every response carries. */
const COMMON_HEADERS = {
    "Cache-Control": "no-store",
    "Cross-Origin-Resource-Policy": "cross-origin",
    "Cross-Origin-Embedder-Policy": "credentialless",
    "Cross-Origin-Opener-Policy": "same-origin",
    Vary: "Origin",
};

/**
 * Reads `--name value` from the command line.
 * @param {string} name - The flag without dashes.
 * @returns {string|undefined} The value, or undefined when absent.
 */
function readFlag(name) {
    const index = process.argv.indexOf(`--${name}`);
    return index >= 0 ? process.argv[index + 1] : undefined;
}

/**
 * Reads every value of a repeatable `--name value` flag.
 * @param {string} name - The flag without dashes.
 * @returns {string[]} The values, in command-line order.
 */
function readRepeatedFlag(name) {
    const values = [];
    process.argv.forEach((argument, index) => {
        if (argument === `--${name}` && index + 1 < process.argv.length) values.push(process.argv[index + 1]);
    });
    return values;
}

/**
 * Whether an `--allow-origin` value is an exact origin or a subdomain pattern.
 * @param {string} entry - The value.
 * @returns {boolean} True when the server can use it.
 */
export function isValidAllowEntry(entry) {
    return EXACT_ORIGIN_FORMAT.test(entry) || SUBDOMAIN_PATTERN_FORMAT.test(entry);
}

/**
 * Whether an origin is a loopback origin (`localhost`, `127.0.0.1` or `[::1]` over http or https, any port).
 * @param {URL} originUrl - The parsed origin.
 * @returns {boolean} True for loopback.
 */
function isLoopbackOrigin(originUrl) {
    const isWebScheme = originUrl.protocol === "http:" || originUrl.protocol === "https:";
    return isWebScheme && LOOPBACK_HOSTS.includes(originUrl.hostname);
}

/**
 * Whether an origin matches one allow entry: equal to an exact origin, or below a subdomain pattern's domain with the
 * same scheme and no explicit port.
 * @param {string} origin - The request's `Origin`.
 * @param {URL} originUrl - The same origin, parsed.
 * @param {string} entry - The allow entry.
 * @returns {boolean} True when the entry covers the origin.
 */
function matchesAllowEntry(origin, originUrl, entry) {
    const pattern = SUBDOMAIN_PATTERN_FORMAT.exec(entry);
    if (!pattern) return origin === entry;
    const [, scheme, domainSuffix] = pattern;
    const hasSameScheme = originUrl.protocol === `${scheme}:`;
    const isBelowDomain = originUrl.hostname.endsWith(domainSuffix) && originUrl.hostname.length > domainSuffix.length;
    return hasSameScheme && isBelowDomain && originUrl.port === "";
}

/**
 * The trust rule: whether a request origin may use the build with CORS.
 * @param {string|undefined} origin - The request's `Origin` header.
 * @param {string[]} allowEntries - The `--allow-origin` values.
 * @returns {boolean} True for loopback and for an origin an allow entry covers.
 */
export function isTrustedOrigin(origin, allowEntries) {
    if (!origin || !EXACT_ORIGIN_FORMAT.test(origin)) return false;
    const originUrl = new URL(origin);
    if (isLoopbackOrigin(originUrl)) return true;
    return allowEntries.some((entry) => matchesAllowEntry(origin, originUrl, entry));
}

/**
 * The CORS headers for one request: the origin echoed for a trusted origin, nothing for any other.
 * @param {string|undefined} origin - The request's `Origin` header.
 * @param {string[]} allowEntries - The `--allow-origin` values.
 * @returns {Record<string, string>} The headers to add.
 */
function corsHeaders(origin, allowEntries) {
    return isTrustedOrigin(origin, allowEntries) ? { "Access-Control-Allow-Origin": origin } : {};
}

/**
 * Answers a CORS preflight: a trusted origin gets the methods, the requested headers and Private Network Access;
 * any other origin is refused with no CORS or PNA headers.
 * @param {import("node:http").IncomingMessage} request - The `OPTIONS` request.
 * @param {import("node:http").ServerResponse} response - The response.
 * @param {string[]} allowEntries - The `--allow-origin` values.
 */
function answerPreflight(request, response, allowEntries) {
    const origin = request.headers.origin;
    if (!isTrustedOrigin(origin, allowEntries)) {
        response.writeHead(HttpStatus.Forbidden, COMMON_HEADERS).end();
        return;
    }
    const headers = {
        ...COMMON_HEADERS,
        "Access-Control-Allow-Origin": origin,
        "Access-Control-Allow-Methods": ALLOWED_METHODS,
        "Access-Control-Allow-Private-Network": "true",
    };
    const requestedHeaders = request.headers["access-control-request-headers"];
    if (requestedHeaders) headers["Access-Control-Allow-Headers"] = requestedHeaders;
    response.writeHead(HttpStatus.NoContent, headers).end();
}

/**
 * Describes how a file is sent: its MIME type and, for a compressed build file, its `Content-Encoding`.
 * @param {string} filePath - The file on disk.
 * @returns {{ contentType: string, contentEncoding: string|undefined }} The headers to send.
 */
export function describeFile(filePath) {
    const compressedExtension = extname(filePath);
    const contentEncoding = CONTENT_ENCODINGS[compressedExtension];
    const servedPath = contentEncoding ? filePath.slice(0, -compressedExtension.length) : filePath;
    const isSymbols = servedPath.endsWith(".symbols.json");
    const contentType = CONTENT_TYPES[isSymbols ? ".symbols.json" : extname(servedPath)] ?? "application/octet-stream";
    return { contentType, contentEncoding };
}

/**
 * Maps a request path to a file inside the root, refusing anything that escapes it.
 * @param {string} rootFolder - The served folder.
 * @param {string} requestUrl - The request URL.
 * @returns {string|null} The file path, or null when the path leaves the root.
 */
function resolveRequestPath(rootFolder, requestUrl) {
    const pathname = decodeURIComponent(new URL(requestUrl, "http://localhost").pathname);
    const filePath = normalize(join(rootFolder, pathname));
    if (filePath !== rootFolder && !filePath.startsWith(rootFolder + sep)) return null;
    return pathname.endsWith("/") ? join(filePath, INDEX_FILE) : filePath;
}

/**
 * Answers one request from the build folder.
 * @param {string} rootFolder - The served folder.
 * @param {string[]} allowEntries - The `--allow-origin` values.
 * @param {import("node:http").IncomingMessage} request - The request.
 * @param {import("node:http").ServerResponse} response - The response.
 * @returns {Promise<void>} Resolves when the response has started.
 */
async function serveRequest(rootFolder, allowEntries, request, response) {
    if (request.method === "OPTIONS") {
        answerPreflight(request, response, allowEntries);
        return;
    }
    const responseHeaders = { ...COMMON_HEADERS, ...corsHeaders(request.headers.origin, allowEntries) };
    if (request.method !== "GET" && request.method !== "HEAD") {
        response.writeHead(HttpStatus.MethodNotAllowed, responseHeaders).end();
        return;
    }
    const filePath = resolveRequestPath(rootFolder, request.url ?? "/");
    const fileStats = filePath ? await stat(filePath).catch(() => null) : null;
    if (!filePath || !fileStats || !fileStats.isFile()) {
        response.writeHead(HttpStatus.NotFound, { ...responseHeaders, "Content-Type": "text/plain; charset=utf-8" }).end("Not found");
        return;
    }
    const { contentType, contentEncoding } = describeFile(filePath);
    const headers = { ...responseHeaders, "Content-Type": contentType, "Content-Length": String(fileStats.size) };
    if (contentEncoding) headers["Content-Encoding"] = contentEncoding;
    response.writeHead(HttpStatus.Ok, headers);
    if (request.method === "HEAD") {
        response.end();
        return;
    }
    createReadStream(filePath).pipe(response);
}

/**
 * Starts the server on every loopback address, and prints the `Serving …` ready line once all of them listen.
 * @param {string} rootFolder - The build folder to serve.
 * @param {number} port - The port to listen on.
 * @param {string[]} [allowEntries] - Origins and subdomain patterns allowed CORS besides loopback (`--allow-origin`).
 * @returns {import("node:http").Server[]} The listening servers, one per loopback address.
 */
export function startExportServer(rootFolder, port, allowEntries = []) {
    const absoluteRoot = resolve(rootFolder);
    const handleRequest = (request, response) => {
        serveRequest(absoluteRoot, allowEntries, request, response).catch((error) => {
            console.error(`[serve-export] ${request.url}: ${error.message}`);
            if (!response.headersSent) response.writeHead(HttpStatus.NotFound, COMMON_HEADERS);
            response.end();
        });
    };
    let listeningCount = 0;
    const announceWhenListening = () => {
        listeningCount += 1;
        if (listeningCount < LISTEN_ADDRESSES.length) return;
        // The ready line is printed only once every address accepts connections, so scripts can wait on it.
        console.log(`[serve-export] Serving ${absoluteRoot} at http://localhost:${port}/`);
        if (allowEntries.length > 0) console.log(`[serve-export] CORS allowed for loopback and ${allowEntries.join(", ")}`);
    };
    return LISTEN_ADDRESSES.map((address) => createServer(handleRequest).listen(port, address, announceWhenListening));
}

const isMainModule = process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMainModule) {
    if (process.argv.includes("--help")) {
        console.log(USAGE);
        process.exit(0);
    }
    const allowEntries = readRepeatedFlag("allow-origin");
    const invalidEntries = allowEntries.filter((entry) => !isValidAllowEntry(entry));
    if (invalidEntries.length > 0) {
        console.error(`[serve-export] Not an origin or a subdomain pattern: ${invalidEntries.join(", ")}\n\n${USAGE}`);
        process.exit(USAGE_EXIT_CODE);
    }
    const rootFolder = readFlag("root") ?? DEFAULT_ROOT;
    const port = Number(readFlag("port") ?? DEFAULT_PORT);
    startExportServer(rootFolder, port, allowEntries);
}
