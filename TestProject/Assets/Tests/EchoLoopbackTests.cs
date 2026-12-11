using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Codewrx.Messaging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Codewrx.TestProject.Tests
{
    /// <summary>
    /// Editor loopback proof: in Scene01, a <c>test:echo</c> injected as the host page would send it is answered by
    /// <see cref="WebMessageEchoBehaviour"/> with the same data and bytes.
    /// </summary>
    public sealed class EchoLoopbackTests
    {
        /// <summary>Request id of the injected echo; any non-zero id the game never issues itself.</summary>
        private const int InjectedRequestId = 501;

        /// <summary>Frames waited for the reply: one to dispatch, one to flush, plus slack.</summary>
        private const int ReplyFrameBudget = 5;

        /// <summary>Loads Scene01, injects <c>test:echo</c> and checks the reply.</summary>
        /// <returns>The test coroutine.</returns>
        [UnityTest]
        public IEnumerator InjectedEchoIsAnswered()
        {
            AsyncOperation sceneLoad = SceneManager.LoadSceneAsync("Scene01");
            while (!sceneLoad.isDone) yield return null;
            Assert.That(Object.FindAnyObjectByType<WebMessageEchoBehaviour>(), Is.Not.Null, "Scene01 holds the echo behaviour.");
            var loopback = WebMessageBus.ActiveTransport as LoopbackTransport;
            Assert.That(loopback, Is.Not.Null, "The Editor uses the loopback transport.");

            WebMessageValue data = WebMessageValue.Decode("{\"value\":1,\"text\":\"héllo 世界\"}");
            byte[] bytes = { 1, 2, 3, 250 };
            var echoRequest = new WebMessage(WebMessageEchoBehaviour.EchoMessage, data, bytes, InjectedRequestId);
            Debug.Log($"[EchoLoopback] injected: {echoRequest} requestId={InjectedRequestId}");
            WebMessageBus.Inject(echoRequest);

            WebMessage reply = null;
            for (int frame = 0; frame < ReplyFrameBudget && reply == null; frame++)
            {
                yield return null;
                reply = FindReply(loopback.RecentOutbound);
            }

            Assert.That(reply, Is.Not.Null, "test:echo was answered.");
            Debug.Log($"[EchoLoopback] answered: {reply} replyTo={reply.ReplyTo}");
            Assert.That(reply.MessageName, Is.EqualTo(WebMessageEchoBehaviour.EchoMessage));
            Assert.That(reply.Data.JsonEquals(data), Is.True);
            Assert.That(reply.Bytes, Is.EqualTo(bytes));
        }

        /// <summary>The reply to the injected echo among the recent outbound messages.</summary>
        /// <param name="recentOutbound">The loopback's recent outbound messages.</param>
        /// <returns>The reply, or null.</returns>
        private static WebMessage FindReply(IReadOnlyList<WebMessage> recentOutbound)
        {
            return recentOutbound.LastOrDefault(message => message.ReplyTo == InjectedRequestId);
        }
    }
}
