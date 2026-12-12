# UnityToolkit

Unity side of the **Unity WebGL game platform** of the codewrx multi-platform stack. Here Unity is a game platform of
its own (a WebGL player build), not the asset editor of the BabylonJS game platform.

| Folder | What it holds |
|---|---|
| `Packages/com.codewrx.webmessagebus` | The UPM package: the C# web message bus, its WebGL page script, the `CodewrxBridge` WebGL template and Play Mode tests. See its `README.md`. |
| `TestProject` | A Unity 6 (6000.6.6f1, URP) project that references the package by path and has three test scenes. |
| `Tools` | `build-webgl.sh` (development WebGL player build) and `serve-export.mjs` (static server for the build). |
| `Export` | The WebGL build output (`index.html`, `Build/`). Generated; never inside a starter template. |

## Test project

Created with `unity projects create TestProject --output-dir UnityToolkit --editor-version 6000.6.6f1 --template
com.unity.template.urp-blank`. It needs the editor's Web Build Support module for player builds
(`unity install-modules --editor-version 6000.6.6f1 -m webgl`).

- `Assets/Scripts/WebMessageEchoBehaviour.cs` — in every test scene: echoes `test:echo` with the same data and bytes,
  answers `demo:ping` with `{ pong: true }`, and on `test:burst { count }` posts `count` messages named `test:burst`
  (`{ index, count }`) in one frame. Requests get replies; plain messages get a message of the same name.
- `Assets/Editor/BuildTestScenes.cs` — creates `Scene01` (start-up: floor, light, echo behaviour, one cube mesh placed
  225 times), `Scene02` and `Scene03`, and sets all three as the build's scene list. `CaptureSnapshots` renders each
  scene's camera to a PNG.
- `Assets/Tests/EchoLoopbackTests.cs` — the Editor loopback proof: an injected `test:echo` is answered in Scene01.

## Commands

```bash
# Build the three scenes and the build list
unity run UnityToolkit/TestProject -- -executeMethod Codewrx.TestProject.Editor.BuildTestScenes.Build

# Copy the CodewrxBridge template into the project and select it
unity run UnityToolkit/TestProject -- -executeMethod Codewrx.Messaging.Editor.WebGLTemplateInstaller.Install

# Render each scene from its camera to PNG
unity run UnityToolkit/TestProject -- -executeMethod Codewrx.TestProject.Editor.BuildTestScenes.CaptureSnapshots -snapshotFolder <folder>

# Run the Play Mode tests (package tests + the loopback echo test)
unity test UnityToolkit/TestProject --mode PlayMode --output <results>.xml

# Build the development WebGL player into UnityToolkit/Export (creates the WebGL build profile once; ~2.5 min cold, ~40 s warm)
UnityToolkit/Tools/build-webgl.sh

# Serve it on http://localhost:8960 (Content-Encoding for .gz/.br, CORP cross-origin, COEP credentialless, no caching).
# CORS and Private Network Access go to loopback origins only, plus each --allow-origin (exact or scheme://*.domain);
# add the App Builder's WebContainer preview with --allow-origin 'https://*.webcontainer-api.io'
node UnityToolkit/Tools/serve-export.mjs

# Play it in UnityTemplate (Home lists Scene01-03 when VITE_SCENE_LIST is unset)
cd StarterProjects/UnityTemplate && VITE_SCENE_BASE_URL=http://localhost:8960/index.html npx vite --port 5314 --strictPort
```

`Codewrx.TestProject.Editor.WebGLPlayerBuild.Build` (called by `build-webgl.sh`) writes
`Assets/Resources/WebMessageBusSettings.asset` with the UnityTemplate dev-server origins (`http://localhost:5314`,
`http://localhost:5324`) and, for this development player only, the WebContainer preview pattern
`https://*.webcontainer-api.io` (release players drop it), selects the CodewrxBridge template, sets gzip without the decompression fallback, and builds
the `Assets/Settings/Build Profiles/WebGL` profile as a development player. Unity applies Compression Format only to
release builds, so the development build in `Export/` is uncompressed and is served without `Content-Encoding`.
