using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.SceneManagement;

namespace Codewrx.Messaging
{
    /// <summary>
    /// The game side of the codewrx bridge: a two-way message bus between the Unity player and the page that embeds it.
    /// It mirrors the Unreal plugin's <c>UWebMessageBus</c> node for node. Inbound messages are queued as they arrive and
    /// dispatched on the main thread at the start of each frame (a player-loop step before <c>Update</c>); everything
    /// posted during a frame leaves in one flush after <c>LateUpdate</c>. The bus and its subscriptions survive scene loads.
    /// </summary>
    /// <example>
    /// <code>
    /// WebMessageBus.Subscribe("menu:start", message => StartRace());
    /// WebMessageBus.PostNumber("race:lap", 2);
    /// WebMessage answer = await WebMessageBus.Request("profile:get");
    /// </code>
    /// </example>
    public static class WebMessageBus
    {
        /// <summary>Marker type of the player-loop step that dispatches inbound messages.</summary>
        private struct WebMessageBusDrain { }

        /// <summary>Marker type of the player-loop step that flushes outbound messages.</summary>
        private struct WebMessageBusFlush { }

        /// <summary>A request waiting for its reply.</summary>
        private sealed class PendingRequest
        {
            /// <summary>Completed with the reply, or failed with a <see cref="TimeoutException"/>.</summary>
            public readonly TaskCompletionSource<WebMessage> Completion = new TaskCompletionSource<WebMessage>();

            /// <summary>The <see cref="Time.realtimeSinceStartup"/> after which the request times out, in seconds.</summary>
            public float DeadlineSeconds;
        }

        /// <summary>Game subscriptions by message name.</summary>
        private static readonly Dictionary<string, List<WebMessageHandler>> subscriptions = new Dictionary<string, List<WebMessageHandler>>();

        /// <summary>The bus's own handlers by message name (handshake, pointer lock, scenes, statistics). Never reset by game code.</summary>
        private static readonly Dictionary<string, WebMessageHandler> builtInHandlers = new Dictionary<string, WebMessageHandler>();

        /// <summary>Inbound messages waiting for the next drain. Concurrent, so a transport may queue from any context.</summary>
        private static readonly ConcurrentQueue<WebMessage> inboundQueue = new ConcurrentQueue<WebMessage>();

        /// <summary>Messages posted since the last flush, in posting order.</summary>
        private static readonly List<WebMessage> outboundBatch = new List<WebMessage>();

        /// <summary>Requests waiting for replies, by request id.</summary>
        private static readonly Dictionary<int, PendingRequest> pendingRequests = new Dictionary<int, PendingRequest>();

        /// <summary>Reused list of timed-out request ids, so the per-frame check allocates nothing.</summary>
        private static readonly List<int> expiredRequestIds = new List<int>();

        /// <summary>Reused copy of a handler list, so handlers may subscribe or unsubscribe while being called.</summary>
        private static readonly List<WebMessageHandler> dispatchScratch = new List<WebMessageHandler>();

        /// <summary>The settings in use; null before the bus is installed.</summary>
        private static WebMessageBusSettings settings;

        /// <summary>The id the next request gets. Ids start at 1; 0 means "not a request".</summary>
        private static int nextRequestId = 1;

        /// <summary>Whether <c>OnLoadComplete</c> has been posted since install.</summary>
        private static bool loadCompletePosted;

        /// <summary>
        /// True from start-up until the scene the player starts in has been reported with <c>bridge:level-changed</c>.
        /// The first scene is already in memory when the bus installs (<c>BeforeSceneLoad</c>) and WebGL players raise
        /// no <c>sceneLoaded</c> for it, so the bus reports it on its first frame unless a scene load reports first.
        /// </summary>
        private static bool startSceneReportPending;

#if ENABLE_PROFILER || UNITY_INCLUDE_INSTRUMENTATION || UNITY_EDITOR
        /// <summary>Answers <c>debug:stats</c> in development players; null in release mode.</summary>
        private static DebugStatsResponder debugStatsResponder;
#endif

        /// <summary>Raised once the host has answered the handshake with <c>bridge:hello</c>.</summary>
        public static event Action HostConnected;

        /// <summary>True once the host page has answered the handshake. Posts made earlier are held and sent then.</summary>
        public static bool IsHostConnected { get; private set; }

        /// <summary>
        /// Whether the game may hold the mouse pointer. The host turns it off while a page menu is open; the game can
        /// too, with <see cref="SetPointerLockWanted"/>. Game code should not lock the cursor while it is false.
        /// </summary>
        public static bool PointerLockWanted { get; private set; } = true;

        /// <summary>The transport in use: <see cref="LoopbackTransport"/> in the Editor and desktop players.</summary>
        public static IWebMessageTransport ActiveTransport { get; private set; }

        /// <summary>
        /// Posts a message to the host. It leaves with the rest of this frame's posts, after <c>LateUpdate</c>.
        /// </summary>
        /// <param name="messageName">The message name, for example <c>"game:paused"</c>.</param>
        /// <param name="data">The payload, or null for none.</param>
        public static void PostMessage(string messageName, WebMessageValue data = null)
        {
            Enqueue(new WebMessage(messageName, data));
        }

        /// <summary>Posts one text value without building a <see cref="WebMessageValue"/>.</summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="text">The text.</param>
        public static void PostText(string messageName, string text) => PostMessage(messageName, WebMessageValue.FromText(text));

        /// <summary>Posts one number without building a <see cref="WebMessageValue"/>.</summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="number">The number.</param>
        public static void PostNumber(string messageName, double number) => PostMessage(messageName, WebMessageValue.FromNumber(number));

        /// <summary>Posts one boolean without building a <see cref="WebMessageValue"/>.</summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="value">The boolean.</param>
        public static void PostBoolean(string messageName, bool value) => PostMessage(messageName, WebMessageValue.FromBoolean(value));

        /// <summary>Posts any serializable object or struct as a JSON object (the Unreal plugin's <c>PostStruct</c>).</summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="source">The object to serialize with Newtonsoft.Json.</param>
        public static void PostObject(string messageName, object source) => PostMessage(messageName, WebMessageValue.FromObject(source));

        /// <summary>
        /// Posts raw bytes beside the data. On the page they arrive as a transferred <c>ArrayBuffer</c>, never as text.
        /// </summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="data">The payload, or null for none.</param>
        /// <param name="bytes">The bytes. The bus keeps the array until the flush, so do not change it this frame.</param>
        public static void PostBytes(string messageName, WebMessageValue data, byte[] bytes)
        {
            Enqueue(new WebMessage(messageName, data, bytes));
        }

        /// <summary>
        /// Answers a request from the host. The reply keeps the request's name and carries its id in <c>replyTo</c>.
        /// </summary>
        /// <param name="request">The request being answered.</param>
        /// <param name="data">The answer, or null for none.</param>
        /// <param name="bytes">Bytes sent with the answer, or null for none.</param>
        /// <exception cref="ArgumentException"><paramref name="request"/> is not a request.</exception>
        public static void Reply(WebMessage request, WebMessageValue data = null, byte[] bytes = null)
        {
            if (request == null || !request.IsRequest) throw new ArgumentException("Only a request can be answered.", nameof(request));
            Enqueue(new WebMessage(request.MessageName, data, bytes, WebMessage.NoRequestId, request.RequestId));
        }

        /// <summary>
        /// Asks the host and waits for its answer.
        /// </summary>
        /// <param name="messageName">The request name.</param>
        /// <param name="data">The request payload, or null for none.</param>
        /// <param name="timeoutSeconds">Seconds to wait; null uses the settings' <c>RequestTimeoutSeconds</c>.</param>
        /// <returns>A task completed with the reply, or failed with <see cref="TimeoutException"/> when none arrives in time.</returns>
        public static Task<WebMessage> Request(string messageName, WebMessageValue data = null, float? timeoutSeconds = null)
        {
            int requestId = nextRequestId++;
            float timeout = timeoutSeconds ?? CurrentSettings.RequestTimeoutSeconds;
            var pending = new PendingRequest { DeadlineSeconds = Time.realtimeSinceStartup + timeout };
            pendingRequests.Add(requestId, pending);
            Enqueue(new WebMessage(messageName, data, null, requestId));
            return pending.Completion.Task;
        }

        /// <summary>
        /// Calls <paramref name="handler"/> for every inbound message named <paramref name="messageName"/>.
        /// Replies to <see cref="Request"/> never reach subscribers.
        /// </summary>
        /// <param name="messageName">The message name.</param>
        /// <param name="handler">The handler.</param>
        /// <returns>The handle to pass to <see cref="Unsubscribe"/>.</returns>
        /// <exception cref="ArgumentException">The name is empty or the handler is null.</exception>
        public static WebMessageSubscription Subscribe(string messageName, WebMessageHandler handler)
        {
            if (string.IsNullOrEmpty(messageName)) throw new ArgumentException("A subscription needs a message name.", nameof(messageName));
            if (handler == null) throw new ArgumentException("A subscription needs a handler.", nameof(handler));
            if (!subscriptions.TryGetValue(messageName, out List<WebMessageHandler> handlers))
            {
                handlers = new List<WebMessageHandler>();
                subscriptions.Add(messageName, handlers);
            }
            handlers.Add(handler);
            return new WebMessageSubscription(messageName, handler);
        }

        /// <summary>Stops one subscription.</summary>
        /// <param name="subscription">The handle <see cref="Subscribe"/> returned.</param>
        /// <returns>True when the subscription existed.</returns>
        public static bool Unsubscribe(WebMessageSubscription subscription)
        {
            if (!subscription.IsValid) return false;
            if (!subscriptions.TryGetValue(subscription.MessageName, out List<WebMessageHandler> handlers)) return false;
            bool removed = handlers.Remove(subscription.Handler);
            if (handlers.Count == 0) subscriptions.Remove(subscription.MessageName);
            return removed;
        }

        /// <summary>Removes every game subscription. The bus's own handlers stay.</summary>
        public static void ResetHandlers() => subscriptions.Clear();

        /// <summary>Whether anything — a game subscription or the bus itself — handles <paramref name="messageName"/>.</summary>
        /// <param name="messageName">The message name.</param>
        /// <returns>True when a handler is registered.</returns>
        public static bool HasHandler(string messageName)
        {
            return builtInHandlers.ContainsKey(messageName) || subscriptions.ContainsKey(messageName);
        }

        /// <summary>
        /// Lets the page take or release the pointer, for in-game menus. When not wanted, a locked cursor is released.
        /// </summary>
        /// <param name="wanted">Whether the game may hold the pointer.</param>
        public static void SetPointerLockWanted(bool wanted)
        {
            PointerLockWanted = wanted;
            if (!wanted && Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
        }

        /// <summary>
        /// Delivers a message as if the host page had posted it — for the Editor window, tests and desktop debugging.
        /// It is dispatched at the start of the next frame.
        /// </summary>
        /// <param name="message">The inbound message.</param>
        /// <exception cref="InvalidOperationException">The bus is not using the loopback transport (a WebGL player).</exception>
        public static void Inject(WebMessage message)
        {
            if (!(ActiveTransport is LoopbackTransport loopback))
            {
                throw new InvalidOperationException("Messages can be injected only while the loopback transport is in use.");
            }
            loopback.Inject(message);
        }

        /// <summary>
        /// Replaces the transport and starts again — for tests. Subscriptions, queues and pending requests are cleared.
        /// </summary>
        /// <param name="transport">The transport to use.</param>
        /// <param name="isDevelopmentBuild">Whether to behave as a development player (registers <c>debug:stats</c>).</param>
        /// <param name="testSettings">Settings to use; null loads the project's settings.</param>
        internal static void InitializeForTests(IWebMessageTransport transport, bool isDevelopmentBuild, WebMessageBusSettings testSettings = null)
        {
            Shutdown();
            subscriptions.Clear();
            Install(transport, testSettings != null ? testSettings : WebMessageBusSettings.Load(), isDevelopmentBuild);
        }

        /// <summary>The settings in use, loaded on first need.</summary>
        private static WebMessageBusSettings CurrentSettings => settings != null ? settings : settings = WebMessageBusSettings.Load();

        /// <summary>Clears static state when entering Play Mode with domain reload turned off.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Shutdown();
            subscriptions.Clear();
            HostConnected = null;
            PointerLockWanted = true;
        }

        /// <summary>Installs the bus with the platform's transport before the first scene loads.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InstallOnLoad()
        {
            WebMessageBusSettings loadedSettings = WebMessageBusSettings.Load();
            bool startSceneLoading = Install(CreatePlatformTransport(loadedSettings), loadedSettings, Debug.isDebugBuild);
            startSceneReportPending = !startSceneLoading;
        }

        /// <summary>Picks the transport for this platform: the browser in WebGL players, the loopback everywhere else.</summary>
        /// <param name="loadedSettings">The settings.</param>
        /// <returns>The transport.</returns>
        private static IWebMessageTransport CreatePlatformTransport(WebMessageBusSettings loadedSettings)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return new WebGLTransport();
#else
            return new LoopbackTransport(loadedSettings.LogLoopbackTraffic);
#endif
        }

        /// <summary>
        /// Wires the bus up: built-in handlers, player-loop steps, scene events, then the transport (which announces
        /// <c>bridge:ready</c>), and finally the start scene the page asked for.
        /// </summary>
        /// <param name="transport">The transport.</param>
        /// <param name="installSettings">The settings.</param>
        /// <param name="isDevelopmentBuild">Whether this is a development player.</param>
        /// <returns>True when a start scene began loading (its load reports <c>bridge:level-changed</c>).</returns>
        private static bool Install(IWebMessageTransport transport, WebMessageBusSettings installSettings, bool isDevelopmentBuild)
        {
            settings = installSettings;
            RegisterBuiltInHandlers(isDevelopmentBuild);
            InstallPlayerLoopSteps();
            SceneManager.sceneLoaded += OnSceneLoaded;
            Application.quitting += Shutdown;
            ActiveTransport = transport;
            transport.Install(installSettings.GetEffectiveAllowedOrigins(isDevelopmentBuild), inboundQueue.Enqueue);
            return OpenStartScene(transport.StartSceneName);
        }

        /// <summary>Undoes <see cref="Install"/>: the transport, player-loop steps, events, queues and pending requests.</summary>
        private static void Shutdown()
        {
            Application.quitting -= Shutdown;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            RemovePlayerLoopSteps();
            ActiveTransport?.Dispose();
            ActiveTransport = null;
            IsHostConnected = false;
            loadCompletePosted = false;
            startSceneReportPending = false;
            while (inboundQueue.TryDequeue(out _)) { }
            outboundBatch.Clear();
            CancelPendingRequests();
            builtInHandlers.Clear();
            DisposeDevelopmentHandlers();
        }

        /// <summary>Registers the bus's own handlers.</summary>
        /// <param name="isDevelopmentBuild">Whether to register the development-only <c>debug:stats</c> answer.</param>
        private static void RegisterBuiltInHandlers(bool isDevelopmentBuild)
        {
            builtInHandlers[BridgeMessage.Hello] = HandleHello;
            builtInHandlers[BridgeMessage.PointerLock] = HandlePointerLock;
            builtInHandlers[BridgeMessage.OpenLevel] = HandleOpenLevel;
            RegisterDevelopmentHandlers(isDevelopmentBuild);
        }

        /// <summary>
        /// Registers <c>debug:stats</c> in development players (D17). The code compiles only where <c>ENABLE_PROFILER</c>
        /// or <c>UNITY_INCLUDE_INSTRUMENTATION</c> is defined — development players (6000.6 defines <c>ENABLE_PROFILER</c>
        /// there; the <c>ProfilerRecorder</c> counters need the profiler anyway) and the Instrumented, Checked and Debug
        /// managed code variants. Unity 6.6 deprecates <c>DEVELOPMENT_BUILD</c>. A default release player has none of it;
        /// the runtime flag (<c>Debug.isDebugBuild</c>) keeps it off in an instrumented release player (and lets tests
        /// prove both paths).
        /// </summary>
        /// <param name="isDevelopmentBuild">Whether this is a development player.</param>
        private static void RegisterDevelopmentHandlers(bool isDevelopmentBuild)
        {
#if ENABLE_PROFILER || UNITY_INCLUDE_INSTRUMENTATION || UNITY_EDITOR
            if (!isDevelopmentBuild) return;
            debugStatsResponder = new DebugStatsResponder();
            builtInHandlers[BridgeMessage.DebugStats] = HandleDebugStats;
#endif
        }

        /// <summary>Stops the development-only statistics recorders.</summary>
        private static void DisposeDevelopmentHandlers()
        {
#if ENABLE_PROFILER || UNITY_INCLUDE_INSTRUMENTATION || UNITY_EDITOR
            debugStatsResponder?.Dispose();
            debugStatsResponder = null;
#endif
        }

#if ENABLE_PROFILER || UNITY_INCLUDE_INSTRUMENTATION || UNITY_EDITOR
        /// <summary>Answers <c>debug:stats</c> with this frame's statistics.</summary>
        /// <param name="message">The request.</param>
        private static void HandleDebugStats(WebMessage message)
        {
            if (!message.IsRequest || debugStatsResponder == null) return;
            Reply(message, debugStatsResponder.CaptureStats());
        }
#endif

        /// <summary>Marks the host connected, raises <see cref="HostConnected"/> and posts <c>OnLoadComplete</c> once.</summary>
        /// <param name="message">The <c>bridge:hello</c> message.</param>
        private static void HandleHello(WebMessage message)
        {
            bool wasConnected = IsHostConnected;
            IsHostConnected = true;
            if (CurrentSettings.ForwardLoadEvents && !loadCompletePosted)
            {
                loadCompletePosted = true;
                PostMessage(BridgeMessage.LoadComplete);
            }
            if (!wasConnected) HostConnected?.Invoke();
        }

        /// <summary>Applies the host's <c>bridge:pointer-lock</c> choice.</summary>
        /// <param name="message">The message, data <c>{ wanted }</c>.</param>
        private static void HandlePointerLock(WebMessage message)
        {
            SetPointerLockWanted(message.Data.GetField("wanted").AsBoolean(true));
        }

        /// <summary>
        /// Opens the scene the host asked for, when it is in the build's scene list (D16); otherwise refuses it.
        /// A request gets a reply <c>{ level, accepted }</c>. <c>bridge:level-changed</c> follows when the scene has loaded.
        /// </summary>
        /// <param name="message">The message, data <c>{ level }</c> — a scene name or build-list path.</param>
        private static void HandleOpenLevel(WebMessage message)
        {
            if (!CurrentSettings.HandleOpenLevelRequests) return;
            string sceneName = message.Data.GetField("level").AsText();
            bool accepted = TryFindBuildScene(sceneName, out int buildIndex);
            if (message.IsRequest) Reply(message, OpenLevelAnswer(sceneName, accepted));
            if (!accepted)
            {
                Debug.LogWarning($"[WebMessageBus] Refused bridge:open-level for '{sceneName}': it is not in the build's scene list.");
                return;
            }
            SceneManager.LoadSceneAsync(buildIndex);
        }

        /// <summary>Loads the scene the page named with <c>?scene=</c>, when it is in the build list and not already open.</summary>
        /// <param name="sceneName">The scene name, or an empty string.</param>
        /// <returns>True when the scene began loading.</returns>
        private static bool OpenStartScene(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName) || !CurrentSettings.HandleOpenLevelRequests) return false;
            if (!TryFindBuildScene(sceneName, out int buildIndex))
            {
                Debug.LogWarning($"[WebMessageBus] The page asked to start in '{sceneName}', which is not in the build's scene list.");
                return false;
            }
            if (SceneManager.GetActiveScene().buildIndex == buildIndex) return false;
            SceneManager.LoadSceneAsync(buildIndex);
            return true;
        }

        /// <summary>
        /// Reports the scene the player started in with <c>bridge:level-changed</c>, once, so the host always knows the
        /// running scene. The post is held until the handshake like any other.
        /// </summary>
        private static void ReportStartScene()
        {
            startSceneReportPending = false;
            Scene activeScene = SceneManager.GetActiveScene();
            if (activeScene.IsValid()) PostMessage(BridgeMessage.LevelChanged, LevelData(activeScene.name));
        }

        /// <summary>Posts <c>bridge:level-changed</c> after every single-mode scene load.</summary>
        /// <param name="scene">The loaded scene.</param>
        /// <param name="mode">How it was loaded.</param>
        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            startSceneReportPending = false;
            PostMessage(BridgeMessage.LevelChanged, LevelData(scene.name));
        }

        /// <summary>Finds a scene in the build's scene list by name or path.</summary>
        /// <param name="sceneName">A scene name (<c>Scene02</c>) or path (<c>Assets/Scenes/Scene02.unity</c>).</param>
        /// <param name="buildIndex">The scene's build index when found.</param>
        /// <returns>True when the scene is in the build list.</returns>
        private static bool TryFindBuildScene(string sceneName, out int buildIndex)
        {
            buildIndex = -1;
            if (string.IsNullOrEmpty(sceneName)) return false;
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            {
                string scenePath = SceneUtility.GetScenePathByBuildIndex(i);
                if (scenePath != sceneName && Path.GetFileNameWithoutExtension(scenePath) != sceneName) continue;
                buildIndex = i;
                return true;
            }
            return false;
        }

        /// <summary>The <c>{ level }</c> payload of scene messages.</summary>
        /// <param name="sceneName">The scene name.</param>
        /// <returns>The payload.</returns>
        private static WebMessageValue LevelData(string sceneName)
        {
            return WebMessageValue.FromFields(new[]
            {
                new KeyValuePair<string, WebMessageValue>("level", WebMessageValue.FromText(sceneName)),
            });
        }

        /// <summary>The <c>{ level, accepted }</c> reply to an open-level request.</summary>
        /// <param name="sceneName">The requested scene.</param>
        /// <param name="accepted">Whether the scene will be opened.</param>
        /// <returns>The payload.</returns>
        private static WebMessageValue OpenLevelAnswer(string sceneName, bool accepted)
        {
            return WebMessageValue.FromFields(new[]
            {
                new KeyValuePair<string, WebMessageValue>("level", WebMessageValue.FromText(sceneName)),
                new KeyValuePair<string, WebMessageValue>("accepted", WebMessageValue.FromBoolean(accepted)),
            });
        }

        /// <summary>Adds a message to this frame's outbound batch.</summary>
        /// <param name="message">The message.</param>
        private static void Enqueue(WebMessage message)
        {
            outboundBatch.Add(message);
        }

        /// <summary>
        /// Player-loop step before <c>Update</c>: reports the start scene on the first frame, dispatches every queued
        /// inbound message, then times out late requests.
        /// </summary>
        private static void DrainInbound()
        {
            if (startSceneReportPending) ReportStartScene();
            while (inboundQueue.TryDequeue(out WebMessage message))
            {
                Dispatch(message);
            }
            ExpireRequests();
        }

        /// <summary>
        /// Player-loop step after <c>LateUpdate</c>: sends this frame's posts as one batch, once the host is connected.
        /// </summary>
        private static void FlushOutbound()
        {
            if (outboundBatch.Count == 0 || !IsHostConnected || ActiveTransport == null) return;
            byte[] batch = WebMessageEnvelopeCodec.EncodeBatch(outboundBatch);
            outboundBatch.Clear();
            ActiveTransport.Flush(batch);
        }

        /// <summary>Routes one inbound message: replies complete their request; everything else goes to its handlers.</summary>
        /// <param name="message">The message.</param>
        private static void Dispatch(WebMessage message)
        {
            if (message.IsReply)
            {
                CompleteRequest(message);
                return;
            }
            if (builtInHandlers.TryGetValue(message.MessageName, out WebMessageHandler builtInHandler))
            {
                InvokeSafely(builtInHandler, message);
            }
            if (!subscriptions.TryGetValue(message.MessageName, out List<WebMessageHandler> handlers)) return;
            dispatchScratch.Clear();
            dispatchScratch.AddRange(handlers);
            foreach (WebMessageHandler handler in dispatchScratch)
            {
                InvokeSafely(handler, message);
            }
            dispatchScratch.Clear();
        }

        /// <summary>Calls one handler, logging its exception instead of stopping the other handlers.</summary>
        /// <param name="handler">The handler.</param>
        /// <param name="message">The message.</param>
        private static void InvokeSafely(WebMessageHandler handler, WebMessage message)
        {
            try
            {
                handler(message);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        /// <summary>Completes the request a reply answers. A reply nobody waits for (late or unknown) is dropped.</summary>
        /// <param name="reply">The reply.</param>
        private static void CompleteRequest(WebMessage reply)
        {
            if (!pendingRequests.TryGetValue(reply.ReplyTo, out PendingRequest pending)) return;
            pendingRequests.Remove(reply.ReplyTo);
            pending.Completion.TrySetResult(reply);
        }

        /// <summary>Fails every request whose deadline has passed with a <see cref="TimeoutException"/>.</summary>
        private static void ExpireRequests()
        {
            if (pendingRequests.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            expiredRequestIds.Clear();
            foreach (KeyValuePair<int, PendingRequest> entry in pendingRequests)
            {
                if (now >= entry.Value.DeadlineSeconds) expiredRequestIds.Add(entry.Key);
            }
            foreach (int requestId in expiredRequestIds)
            {
                PendingRequest pending = pendingRequests[requestId];
                pendingRequests.Remove(requestId);
                pending.Completion.TrySetException(new TimeoutException($"Web message request {requestId} got no reply in time."));
            }
        }

        /// <summary>Cancels every pending request, when the bus shuts down.</summary>
        private static void CancelPendingRequests()
        {
            foreach (PendingRequest pending in pendingRequests.Values)
            {
                pending.Completion.TrySetCanceled();
            }
            pendingRequests.Clear();
        }

        /// <summary>Adds the drain step at the end of <c>PreUpdate</c> and the flush step at the start of <c>PostLateUpdate</c>.</summary>
        private static void InstallPlayerLoopSteps()
        {
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            RemoveSteps(ref root);
            InsertStep(ref root, typeof(PreUpdate), new PlayerLoopSystem { type = typeof(WebMessageBusDrain), updateDelegate = DrainInbound }, true);
            InsertStep(ref root, typeof(PostLateUpdate), new PlayerLoopSystem { type = typeof(WebMessageBusFlush), updateDelegate = FlushOutbound }, false);
            PlayerLoop.SetPlayerLoop(root);
        }

        /// <summary>Removes the bus's player-loop steps.</summary>
        private static void RemovePlayerLoopSteps()
        {
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            if (RemoveSteps(ref root)) PlayerLoop.SetPlayerLoop(root);
        }

        /// <summary>Inserts one step into a top-level player-loop phase.</summary>
        /// <param name="root">The player loop.</param>
        /// <param name="phaseType">The phase, for example <see cref="PreUpdate"/>.</param>
        /// <param name="step">The step.</param>
        /// <param name="atEnd">True to run it last in the phase, false to run it first.</param>
        private static void InsertStep(ref PlayerLoopSystem root, Type phaseType, PlayerLoopSystem step, bool atEnd)
        {
            PlayerLoopSystem[] phases = root.subSystemList;
            for (int i = 0; i < phases.Length; i++)
            {
                if (phases[i].type != phaseType) continue;
                var steps = new List<PlayerLoopSystem>(phases[i].subSystemList ?? Array.Empty<PlayerLoopSystem>());
                steps.Insert(atEnd ? steps.Count : 0, step);
                phases[i].subSystemList = steps.ToArray();
                return;
            }
        }

        /// <summary>Removes the bus's steps from every top-level phase.</summary>
        /// <param name="root">The player loop.</param>
        /// <returns>True when a step was removed.</returns>
        private static bool RemoveSteps(ref PlayerLoopSystem root)
        {
            bool removedAny = false;
            PlayerLoopSystem[] phases = root.subSystemList ?? Array.Empty<PlayerLoopSystem>();
            for (int i = 0; i < phases.Length; i++)
            {
                if (phases[i].subSystemList == null) continue;
                var keptSteps = new List<PlayerLoopSystem>(phases[i].subSystemList.Length);
                foreach (PlayerLoopSystem step in phases[i].subSystemList)
                {
                    bool isBusStep = step.type == typeof(WebMessageBusDrain) || step.type == typeof(WebMessageBusFlush);
                    if (isBusStep) removedAny = true;
                    else keptSteps.Add(step);
                }
                phases[i].subSystemList = keptSteps.ToArray();
            }
            return removedAny;
        }
    }
}
