using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Codewrx.Messaging.Tests
{
    /// <summary>
    /// Play Mode tests of the web message bus over the loopback transport, which records every flushed batch after
    /// decoding it from the same bytes the WebGL transport hands to the page.
    /// </summary>
    public sealed class WebMessageBusTests
    {
        /// <summary>Seconds a test waits for a scene load before it fails.</summary>
        private const float SceneLoadTimeoutSeconds = 15f;

        /// <summary>Request timeout of the request that is never answered, in seconds.</summary>
        private const float ShortRequestTimeoutSeconds = 0.1f;

        /// <summary>Seconds waited for the short request to time out — comfortably past its timeout.</summary>
        private const float TimeoutWaitSeconds = 0.4f;

        /// <summary>
        /// Name prefix of the scene the test runner adds to the build list while Play Mode tests run. Loading it would
        /// restart the run, so the scene tests never pick it.
        /// </summary>
        private const string TestRunnerScenePrefix = "InitTestScene";

        /// <summary>Messages posted in one frame by <see cref="OneFlushPerFrame"/>.</summary>
        private const int BurstMessageCount = 100;

        /// <summary>Fields every <c>debug:stats</c> answer carries.</summary>
        private static readonly string[] DebugStatsFields =
        {
            "frameTimeMilliseconds", "mainThreadMilliseconds", "drawCalls", "batches", "setPassCalls", "triangles", "graphicsApi",
        };

        /// <summary>The transport of the current test.</summary>
        private LoopbackTransport transport;

        /// <summary>Quiet settings for the current test: no load events and no traffic logging.</summary>
        private WebMessageBusSettings testSettings;

        /// <summary>Starts every test on a fresh, connected bus with an empty record.</summary>
        /// <returns>The set-up coroutine.</returns>
        [UnitySetUp]
        public IEnumerator SetUp()
        {
            testSettings = ScriptableObject.CreateInstance<WebMessageBusSettings>();
            testSettings.ForwardLoadEvents = false;
            testSettings.LogLoopbackTraffic = false;
            yield return StartBus(true);
        }

        /// <summary>Leaves a plain loopback bus behind and frees the test settings.</summary>
        [TearDown]
        public void TearDown()
        {
            WebMessageBus.InitializeForTests(new LoopbackTransport(false), true, testSettings);
            Object.Destroy(testSettings);
        }

        /// <summary>Text (including non-ASCII), number, boolean, array and object survive encode and decode.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator ValueRoundTrip()
        {
            const string nonAsciiText = "héllo wörld — 世界 🎮";
            WebMessageValue arrayValue = WebMessageValue.Decode("[1, \"two\", false, null, [3.5]]");
            WebMessageValue objectValue = WebMessageValue.Decode("{\"name\":\"ünïcode ✓\",\"nested\":{\"count\":2,\"list\":[1.5,true]}}");
            byte[] bytes = { 0, 1, 127, 128, 255 };

            WebMessageBus.PostText("test:text", nonAsciiText);
            WebMessageBus.PostNumber("test:number", 3.25);
            WebMessageBus.PostBoolean("test:boolean", true);
            WebMessageBus.PostMessage("test:array", arrayValue);
            WebMessageBus.PostBytes("test:object", objectValue, bytes);
            yield return null;

            Assert.That(transport.Flushes.Count, Is.EqualTo(1));
            IReadOnlyList<WebMessage> received = transport.Flushes[0];
            Assert.That(received[0].Data.AsText(), Is.EqualTo(nonAsciiText));
            Assert.That(received[1].Data.AsNumber(), Is.EqualTo(3.25));
            Assert.That(received[2].Data.AsBoolean(), Is.True);
            Assert.That(received[3].Data.JsonEquals(arrayValue), Is.True, received[3].Data.Encode());
            Assert.That(received[4].Data.JsonEquals(objectValue), Is.True, received[4].Data.Encode());
            Assert.That(received[4].Data.GetField("name").AsText(), Is.EqualTo("ünïcode ✓"));
            Assert.That(received[4].Bytes, Is.EqualTo(bytes));
            Assert.That(WebMessageValue.Decode(objectValue.Encode()).JsonEquals(objectValue), Is.True);
        }

        /// <summary>100 posts in one frame reach the transport as one flush, in order.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator OneFlushPerFrame()
        {
            for (int i = 0; i < BurstMessageCount; i++)
            {
                WebMessageBus.PostNumber("test:item", i);
            }
            yield return null;

            Assert.That(transport.Flushes.Count, Is.EqualTo(1));
            IReadOnlyList<WebMessage> batch = transport.Flushes[0];
            Assert.That(batch.Count, Is.EqualTo(BurstMessageCount));
            for (int i = 0; i < BurstMessageCount; i++)
            {
                Assert.That(batch[i].Data.AsNumber(-1), Is.EqualTo(i));
            }
        }

        /// <summary>Only the subscriber of the posted name is called, once.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator PerNameDispatch()
        {
            int alphaCalls = 0;
            int betaCalls = 0;
            WebMessageBus.Subscribe("test:alpha", message => alphaCalls++);
            WebMessageBus.Subscribe("test:beta", message => betaCalls++);

            WebMessageBus.Inject(new WebMessage("test:alpha", WebMessageValue.FromNumber(1)));
            yield return null;

            Assert.That(alphaCalls, Is.EqualTo(1));
            Assert.That(betaCalls, Is.EqualTo(0));
        }

        /// <summary>The reply completes the request; a request with no reply times out.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator RequestReplyAndTimeout()
        {
            Task<WebMessage> answered = WebMessageBus.Request("test:question", WebMessageValue.FromText("how many?"));
            yield return null;
            WebMessage request = FindOutbound(message => message.MessageName == "test:question");
            Assert.That(request, Is.Not.Null);
            Assert.That(request.IsRequest, Is.True);

            WebMessageBus.Inject(new WebMessage("test:question", WebMessageValue.FromNumber(42), null, WebMessage.NoRequestId, request.RequestId));
            yield return null;
            Assert.That(answered.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(answered.Result.Data.AsNumber(), Is.EqualTo(42));

            Task<WebMessage> unanswered = WebMessageBus.Request("test:silence", null, ShortRequestTimeoutSeconds);
            yield return new WaitForSecondsRealtime(TimeoutWaitSeconds);
            yield return null;
            Assert.That(unanswered.IsFaulted, Is.True);
            Assert.That(unanswered.Exception?.InnerException, Is.InstanceOf<TimeoutException>());
        }

        /// <summary>
        /// <c>bridge:open-level</c> for a build-list scene loads it and posts <c>bridge:level-changed</c>; a scene outside
        /// the list is refused.
        /// </summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator OpenLevelRequest()
        {
            string targetScene = BuildSceneName(FindProjectBuildScene());

            WebMessageBus.Inject(new WebMessage(BridgeMessage.OpenLevel, LevelData(targetScene), null, 7));
            yield return WaitUntil(() => FindOutbound(message => IsLevelChanged(message, targetScene)) != null, SceneLoadTimeoutSeconds);

            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo(targetScene));
            WebMessage acceptance = FindOutbound(message => message.ReplyTo == 7);
            Assert.That(acceptance?.Data.GetField("accepted").AsBoolean(), Is.True);

            LogAssert.Expect(LogType.Warning, new Regex("Refused bridge:open-level for 'NotInTheBuildList'"));
            WebMessageBus.Inject(new WebMessage(BridgeMessage.OpenLevel, LevelData("NotInTheBuildList"), null, 8));
            yield return null;
            yield return null;
            WebMessage refusal = FindOutbound(message => message.ReplyTo == 8);
            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal.Data.GetField("accepted").AsBoolean(true), Is.False);
            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo(targetScene));
        }

        /// <summary>A subscription still receives after a scene change.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator SubscriptionsSurviveSceneLoad()
        {
            int buildIndex = FindProjectBuildScene();
            int calls = 0;
            WebMessageBus.Subscribe("test:after-load", message => calls++);

            AsyncOperation sceneLoad = SceneManager.LoadSceneAsync(buildIndex);
            yield return WaitUntil(() => sceneLoad.isDone, SceneLoadTimeoutSeconds);
            WebMessageBus.Inject(new WebMessage("test:after-load"));
            yield return null;

            Assert.That(calls, Is.EqualTo(1));
            Assert.That(WebMessageBus.IsHostConnected, Is.True);
        }

        /// <summary><see cref="WebMessageListener"/> receives only while enabled.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator ListenerLifecycle()
        {
            var listenerObject = new GameObject("Listener");
            listenerObject.SetActive(false);
            WebMessageListener listener = listenerObject.AddComponent<WebMessageListener>();
            listener.MessageName = "test:listen";
            int calls = 0;
            listener.OnMessage.AddListener(message => calls++);

            listenerObject.SetActive(true);
            WebMessageBus.Inject(new WebMessage("test:listen"));
            yield return null;
            Assert.That(calls, Is.EqualTo(1));

            listener.enabled = false;
            WebMessageBus.Inject(new WebMessage("test:listen"));
            yield return null;
            Assert.That(calls, Is.EqualTo(1));

            listener.enabled = true;
            WebMessageBus.Inject(new WebMessage("test:listen"));
            yield return null;
            Assert.That(calls, Is.EqualTo(2));
            Object.Destroy(listenerObject);
        }

        /// <summary>
        /// <c>debug:stats</c> is answered with every field in a development build and is not registered in a release
        /// build. Both paths run through the bus's registration with the development flag set and cleared; release players
        /// also compile the code out (it needs <c>ENABLE_PROFILER</c> or <c>UNITY_INCLUDE_INSTRUMENTATION</c>, which development players define).
        /// </summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator DebugStatsInDevelopmentOnly()
        {
            Assert.That(WebMessageBus.HasHandler(BridgeMessage.DebugStats), Is.True);
            WebMessageBus.Inject(new WebMessage(BridgeMessage.DebugStats, null, null, 11));
            yield return null;
            yield return null;
            WebMessage stats = FindOutbound(message => message.ReplyTo == 11);
            Assert.That(stats, Is.Not.Null, "A development build answers debug:stats.");
            foreach (string fieldName in DebugStatsFields)
            {
                Assert.That(stats.Data.GetField(fieldName).IsNull, Is.False, $"debug:stats lacks {fieldName}.");
            }
            Assert.That(stats.Data.GetField("graphicsApi").AsText(), Is.Not.Empty);

            yield return StartBus(false);
            Assert.That(WebMessageBus.HasHandler(BridgeMessage.DebugStats), Is.False);
            WebMessageBus.Inject(new WebMessage(BridgeMessage.DebugStats, null, null, 12));
            yield return null;
            yield return null;
            Assert.That(FindOutbound(message => message.ReplyTo == 12), Is.Null, "A release build does not answer debug:stats.");
        }

        /// <summary>Starts a fresh bus on a new loopback, waits for the handshake and clears the record.</summary>
        /// <param name="isDevelopmentBuild">Whether the bus behaves as a development player.</param>
        /// <returns>The coroutine.</returns>
        private IEnumerator StartBus(bool isDevelopmentBuild)
        {
            transport = new LoopbackTransport(false);
            WebMessageBus.InitializeForTests(transport, isDevelopmentBuild, testSettings);
            yield return null;
            Assert.That(WebMessageBus.IsHostConnected, Is.True, "The loopback answers the handshake.");
            transport.ClearRecorded();
        }

        /// <summary>The first recorded outbound message that matches.</summary>
        /// <param name="predicate">The match.</param>
        /// <returns>The message, or null.</returns>
        private WebMessage FindOutbound(Func<WebMessage, bool> predicate)
        {
            return transport.Flushes.SelectMany(batch => batch).FirstOrDefault(predicate);
        }

        /// <summary>Waits until a condition holds, failing the test after a timeout.</summary>
        /// <param name="condition">The condition.</param>
        /// <param name="timeoutSeconds">Real seconds to wait.</param>
        /// <returns>The coroutine.</returns>
        private static IEnumerator WaitUntil(Func<bool> condition, float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail($"Timed out after {timeoutSeconds} s.");
                yield return null;
            }
        }

        /// <summary>Whether a message is <c>bridge:level-changed</c> for a scene.</summary>
        /// <param name="message">The message.</param>
        /// <param name="sceneName">The scene name.</param>
        /// <returns>True when it matches.</returns>
        private static bool IsLevelChanged(WebMessage message, string sceneName)
        {
            return message.MessageName == BridgeMessage.LevelChanged && message.Data.GetField("level").AsText() == sceneName;
        }

        /// <summary>The last scene of the project's own build list, skipping the test runner's scene.</summary>
        /// <returns>The build index.</returns>
        private static int FindProjectBuildScene()
        {
            for (int i = SceneManager.sceneCountInBuildSettings - 1; i >= 0; i--)
            {
                if (!BuildSceneName(i).StartsWith(TestRunnerScenePrefix)) return i;
            }
            Assume.That(false, "The project's build list needs a scene.");
            return -1;
        }

        /// <summary>The name of a build-list scene.</summary>
        /// <param name="buildIndex">The build index.</param>
        /// <returns>The scene name.</returns>
        private static string BuildSceneName(int buildIndex)
        {
            return Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(buildIndex));
        }

        /// <summary>The <c>{ level }</c> payload.</summary>
        /// <param name="sceneName">The scene name.</param>
        /// <returns>The payload.</returns>
        private static WebMessageValue LevelData(string sceneName)
        {
            return WebMessageValue.FromFields(new[] { new KeyValuePair<string, WebMessageValue>("level", WebMessageValue.FromText(sceneName)) });
        }
    }

    /// <summary>
    /// Tests of the allowed-origin filter (D1, D9): plain tests with no bus, so they need no scene or player loop.
    /// </summary>
    public sealed class WebMessageBusSettingsTests
    {
        /// <summary>An exact host origin, kept in every build.</summary>
        private const string ExactOrigin = "http://localhost:5314";

        /// <summary>The WebContainer preview pattern, kept only in development builds.</summary>
        private const string PreviewPattern = "https://*.webcontainer-api.io";

        /// <summary>
        /// A release player keeps only exact origins: the subdomain pattern and <c>*</c> are dropped with a warning, and
        /// malformed entries are dropped in every build. A development player keeps the pattern for the page script.
        /// </summary>
        [Test]
        public void GetEffectiveAllowedOrigins_DropsSubdomainPatternInRelease()
        {
            WebMessageBusSettings settings = ScriptableObject.CreateInstance<WebMessageBusSettings>();
            try
            {
                settings.AllowedOrigins = new[]
                {
                    ExactOrigin, PreviewPattern, WebMessageBusSettings.AnyOrigin, " ", "https://*.io", "https://*.example.com:8443",
                    "https://*.example.com/path", "https://a*.example.com", "https://play.example.com/",
                };

                LogAssert.Expect(LogType.Warning, new Regex("'https://\\*\\.webcontainer-api\\.io' allowed origin is refused in release players"));
                string[] releaseOrigins = settings.GetEffectiveAllowedOrigins(false);
                CollectionAssert.AreEqual(new[] { ExactOrigin }, releaseOrigins);

                string[] developmentOrigins = settings.GetEffectiveAllowedOrigins(true);
                CollectionAssert.AreEqual(new[] { ExactOrigin, PreviewPattern, WebMessageBusSettings.AnyOrigin }, developmentOrigins);

                Assert.IsTrue(WebMessageBusSettings.IsSubdomainPattern(PreviewPattern));
                Assert.IsFalse(WebMessageBusSettings.IsSubdomainPattern("https://*.io"), "A pattern needs a dot in its domain.");
                Assert.IsFalse(WebMessageBusSettings.IsSubdomainPattern("https://*.example.com:8443"), "A pattern has no port.");
                Assert.IsTrue(WebMessageBusSettings.IsExactOrigin(ExactOrigin));
                Assert.IsFalse(WebMessageBusSettings.IsExactOrigin("https://play.example.com/"), "An origin has no path.");
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }
    }
}
