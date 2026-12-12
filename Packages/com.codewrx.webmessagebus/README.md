# Codewrx Web Message Bus (`com.codewrx.webmessagebus`)

The game side of the codewrx bridge for the **Unity WebGL game platform**: a two-way message bus between a Unity
WebGL player and the page that embeds it (the UnityTemplate starter's `/play` route). It speaks the same envelope as
every codewrx game platform — `{ source: "eventbus", message, data?, binary?, requestId?, replyTo? }` — and mirrors the
Unreal plugin's `UWebMessageBus` node for node.

Requires Unity 6 (`6000.0` or newer) and the Web Build Support module for player builds. Depends on
`com.unity.nuget.newtonsoft-json`.

## Install

Reference the package by its git URL in `Packages/manifest.json` (add `#<tag or commit>` to pin a version):

```json
"com.codewrx.webmessagebus": "https://github.com/codewrxai/UnityToolkit.git?path=Packages/com.codewrx.webmessagebus"
```

Or clone https://github.com/codewrxai/UnityToolkit and reference it by path, as `TestProject` does:

```json
"com.codewrx.webmessagebus": "file:../../Packages/com.codewrx.webmessagebus"
```

Then install the page template: **Tools ▸ Codewrx ▸ Install WebGL Template**, or from the terminal:

```bash
unity run <project> -- -executeMethod Codewrx.Messaging.Editor.WebGLTemplateInstaller.Install
```

It copies `WebGLTemplates~/CodewrxBridge` into `Assets/WebGLTemplates/` and selects `PROJECT:CodewrxBridge` in Player
Settings.

## C# API (`Codewrx.Messaging`)

| Member | Purpose |
|---|---|
| `WebMessageBus.PostMessage(name, WebMessageValue data = null)` | Post any value |
| `PostText` / `PostNumber` / `PostBoolean` | Post one typed value |
| `PostObject(name, object)` | Post any serializable object or struct as JSON (Unreal's `PostStruct`) |
| `PostBytes(name, data, byte[] bytes)` | Post binary beside the data; the page receives a transferred `ArrayBuffer` |
| `Subscribe(name, handler)` → `WebMessageSubscription` / `Unsubscribe(subscription)` | Per-name subscription |
| `Reply(request, data, bytes = null)` | Answer a request from the host |
| `Request(name, data, timeoutSeconds)` → `Task<WebMessage>` | Ask the host; fails with `TimeoutException` |
| `IsHostConnected`, `HostConnected` event | Handshake state |
| `SetPointerLockWanted(bool)`, `PointerLockWanted` | Let the page take or release the pointer |
| `Inject(WebMessage)` | Deliver an inbound message through the loopback (Editor, desktop, tests) |
| `WebMessageListener` component | Message name + UnityEvent; receives only while enabled |
| `WebMessageBusSettings` asset (`Resources/WebMessageBusSettings`) | `AllowedOrigins`, `RequestTimeoutSeconds`, `ForwardLoadEvents`, `HandleOpenLevelRequests`, `LogLoopbackTraffic` |

`WebMessageValue` wraps one JSON value: `FromText`, `FromNumber`, `FromBoolean`, `FromArray`, `FromFields`,
`FromObject`, `Decode`; read with `AsText`, `AsNumber`, `AsBoolean`, `GetField`, `GetElement`, `ToObject<T>`.

```csharp
WebMessageBus.Subscribe("menu:start", message => StartRace(message.Data.GetField("track").AsText()));
WebMessageBus.PostNumber("race:lap", 2);
WebMessage profile = await WebMessageBus.Request("profile:get");
```

## How it moves data

- **Frame timing.** Inbound messages are queued as they arrive and dispatched on the main thread in a player-loop
  step at the end of `PreUpdate` (before `Update`). Everything posted during a frame is encoded once and leaves in one
  flush at the start of `PostLateUpdate` (after `LateUpdate`).
- **One buffer per crossing.** Both directions use one buffer: a 4-byte little-endian UTF-8 byte length, a JSON array of
  envelopes, then every message's bytes back to back (`binaryOffset` / `binaryLength`). Lengths are real UTF-8 byte
  counts, so non-ASCII text is safe.
- **Security (D9).** `Plugins/WebGL/WebMessageBus.jslib` drops any window message whose `event.source` is not
  `window.parent` or whose origin is not allowed, before anything is copied into WebAssembly memory. Allowed origins
  come from the settings; empty means the game page's own origin, and `*` is refused in release players. An entry may
  also be a subdomain pattern `scheme://*.domain` (at least one dot in the domain, no port, no path), such as
  `https://*.webcontainer-api.io` for the App Builder's WebContainer preview, whose host changes between sessions.
  Patterns are development-only: `GetEffectiveAllowedOrigins` drops them with a warning in release players, exactly
  like `*`, and drops malformed entries in every build. In a development player the page script resolves each pattern
  once, at install, against `location.ancestorOrigins[0]`: only that exact parent origin joins the list, so the
  per-message check stays exact and `bridge:ready` is never posted to a pattern. A parent message dropped for its
  origin logs one `console.error`. Outbound posts go only to the parent, at the origin that answered `bridge:hello`. The page can never call C# by name: inbound
  messages reach C# through one registered callback (`[MonoPInvokeCallback]`), never `SendMessage`.
- **Handshake.** The page script posts `bridge:ready { protocol: 1 }`; the host answers `bridge:hello`. Posts made
  before the answer are held and sent in the first flush after it. With `ForwardLoadEvents` on, the bus posts
  `OnLoadComplete` once connected. The `CodewrxBridge` page posts `OnLoadProgress { progress }` (0–100) from Unity's
  loader before the player starts, and draws no splash of its own.
- **Scenes (D16).** A scene URL is the build's `index.html?scene=<SceneName>`; the page hands the name to the player,
  which opens it at start-up. `bridge:open-level { level }` opens a scene of the build's scene list with
  `SceneManager.LoadSceneAsync` (a request gets the reply `{ level, accepted }`); a scene outside the list is refused.
  `bridge:level-changed { level }` follows every single-mode scene load, and reports the scene the player
  starts in once on its first frame (the first scene raises no `sceneLoaded`). The bus and its subscriptions survive scene
  loads.
- **Pointer lock.** `bridge:pointer-lock { wanted }` from the host sets `PointerLockWanted` and releases a locked cursor
  when not wanted.
- **Development players only.** The request `debug:stats` is answered with `frameTimeMilliseconds`,
  `mainThreadMilliseconds`, `drawCalls`, `batches`, `setPassCalls`, `triangles` (from `ProfilerRecorder` counters) and
  `graphicsApi` (`SystemInfo.graphicsDeviceType`), for `bt-optimize`. The code is compiled only where
  `ENABLE_PROFILER` or `UNITY_INCLUDE_INSTRUMENTATION` is defined — development players (Unity 6000.6 defines
  `ENABLE_PROFILER` there, and the `ProfilerRecorder` counters need it) and the Instrumented / Checked / Debug managed
  code variants (Unity 6.6 deprecates `DEVELOPMENT_BUILD`; see the manual's *Managed code variants*) — so a default
  release player leaves it out, and a runtime `Debug.isDebugBuild` check keeps it off in an instrumented release player.
- **Editor and desktop.** `LoopbackTransport` plays the host: it answers the handshake at once, records and logs what
  the game posts, and delivers injected messages. **Window ▸ Codewrx ▸ Web Message Bus** injects messages in Play Mode
  and lists recent posts.

## Tests

Play Mode tests live in `Tests/Runtime`. Add the package to `testables` in the project manifest, then:

```bash
unity test <project> --mode PlayMode --output <results>.xml
```
