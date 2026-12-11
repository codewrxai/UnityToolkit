#!/usr/bin/env node
/**
 * Small static server for a Unity WebGL build (the Unity WebGL game platform).
 *
 *   node UnityToolkit/Tools/serve-export.mjs [--root <folder>] [--port <number>]
 *
 * Defaults: root `UnityToolkit/Export`, port 8960, on the loopback addresses only (127.0.0.1 and ::1).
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
const HttpStatus = { Ok: 200, NotFound: 404, MethodNotAllowed: 405 };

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
    "Access-Control-Allow-Origin": "*",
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
 * @param {import("node:http").IncomingMessage} request - The request.
 * @param {import("node:http").ServerResponse} response - The response.
 * @returns {Promise<void>} Resolves when the response has started.
 */
async function serveRequest(rootFolder, request, response) {
    if (request.method !== "GET" && request.method !== "HEAD") {
        response.writeHead(HttpStatus.MethodNotAllowed, COMMON_HEADERS).end();
        return;
    }
    const filePath = resolveRequestPath(rootFolder, request.url ?? "/");
    const fileStats = filePath ? await stat(filePath).catch(() => null) : null;
    if (!filePath || !fileStats || !fileStats.isFile()) {
        response.writeHead(HttpStatus.NotFound, { ...COMMON_HEADERS, "Content-Type": "text/plain; charset=utf-8" }).end("Not found");
        return;
    }
    const { contentType, contentEncoding } = describeFile(filePath);
    const headers = { ...COMMON_HEADERS, "Content-Type": contentType, "Content-Length": String(fileStats.size) };
    if (contentEncoding) headers["Content-Encoding"] = contentEncoding;
    response.writeHead(HttpStatus.Ok, headers);
    if (request.method === "HEAD") {
        response.end();
        return;
    }
    createReadStream(filePath).pipe(response);
}

/**
 * Starts the server on every loopback address.
 * @param {string} rootFolder - The build folder to serve.
 * @param {number} port - The port to listen on.
 * @returns {import("node:http").Server[]} The listening servers, one per loopback address.
 */
export function startExportServer(rootFolder, port) {
    const absoluteRoot = resolve(rootFolder);
    const handleRequest = (request, response) => {
        serveRequest(absoluteRoot, request, response).catch((error) => {
            console.error(`[serve-export] ${request.url}: ${error.message}`);
            if (!response.headersSent) response.writeHead(HttpStatus.NotFound, COMMON_HEADERS);
            response.end();
        });
    };
    const servers = LISTEN_ADDRESSES.map((address) => createServer(handleRequest).listen(port, address));
    console.log(`[serve-export] Serving ${absoluteRoot} at http://localhost:${port}/`);
    return servers;
}

const isMainModule = process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMainModule) {
    const rootFolder = readFlag("root") ?? DEFAULT_ROOT;
    const port = Number(readFlag("port") ?? DEFAULT_PORT);
    startExportServer(rootFolder, port);
}
