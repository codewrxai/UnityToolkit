using System.Collections.Generic;
using Codewrx.Messaging;
using UnityEngine;

namespace Codewrx.TestProject
{
    /// <summary>
    /// The test project's game side of the bridge, placed in every test scene. It echoes <c>test:echo</c> with the same
    /// data and bytes, answers <c>demo:ping</c> with <c>{ pong: true }</c>, and on <c>test:burst</c> posts the requested
    /// number of messages in one frame. A request is answered with a reply; a plain message is answered with a message of
    /// the same name.
    /// </summary>
    public sealed class WebMessageEchoBehaviour : MonoBehaviour
    {
        /// <summary>Echo request: answered with the same data and bytes.</summary>
        public const string EchoMessage = "test:echo";

        /// <summary>Ping request: answered with <c>{ pong: true }</c>.</summary>
        public const string PingMessage = "demo:ping";

        /// <summary>Burst request, data <c>{ count }</c>: answered with <c>count</c> messages named <c>test:burst</c>, data <c>{ index, count }</c>.</summary>
        public const string BurstMessage = "test:burst";

        /// <summary>Upper bound of one burst, so a bad request cannot stall the frame.</summary>
        private const int MaximumBurstCount = 100000;

        /// <summary>The subscriptions made in <see cref="OnEnable"/>.</summary>
        private readonly List<WebMessageSubscription> subscriptions = new List<WebMessageSubscription>();

        /// <summary>Subscribes to the three test messages.</summary>
        private void OnEnable()
        {
            subscriptions.Add(WebMessageBus.Subscribe(EchoMessage, Echo));
            subscriptions.Add(WebMessageBus.Subscribe(PingMessage, AnswerPing));
            subscriptions.Add(WebMessageBus.Subscribe(BurstMessage, PostBurst));
        }

        /// <summary>Unsubscribes, so a scene change leaves no handler behind.</summary>
        private void OnDisable()
        {
            foreach (WebMessageSubscription subscription in subscriptions)
            {
                WebMessageBus.Unsubscribe(subscription);
            }
            subscriptions.Clear();
        }

        /// <summary>Sends the message's data and bytes back unchanged.</summary>
        /// <param name="message">The <c>test:echo</c> message.</param>
        private static void Echo(WebMessage message)
        {
            if (message.IsRequest)
            {
                WebMessageBus.Reply(message, message.Data, message.Bytes);
                return;
            }
            WebMessageBus.PostBytes(EchoMessage, message.Data, message.Bytes);
        }

        /// <summary>Answers with <c>{ pong: true }</c>.</summary>
        /// <param name="message">The <c>demo:ping</c> message.</param>
        private static void AnswerPing(WebMessage message)
        {
            WebMessageValue pong = WebMessageValue.FromFields(new[]
            {
                new KeyValuePair<string, WebMessageValue>("pong", WebMessageValue.FromBoolean(true)),
            });
            if (message.IsRequest)
            {
                WebMessageBus.Reply(message, pong);
                return;
            }
            WebMessageBus.PostMessage(PingMessage, pong);
        }

        /// <summary>Posts the requested number of messages, all in this frame, so they leave in one flush.</summary>
        /// <param name="message">The <c>test:burst</c> message, data <c>{ count }</c>.</param>
        private static void PostBurst(WebMessage message)
        {
            int count = Mathf.Clamp((int)message.Data.GetField("count").AsNumber(), 0, MaximumBurstCount);
            WebMessageValue countValue = WebMessageValue.FromNumber(count);
            for (int i = 0; i < count; i++)
            {
                WebMessageBus.PostMessage(BurstMessage, WebMessageValue.FromFields(new[]
                {
                    new KeyValuePair<string, WebMessageValue>("index", WebMessageValue.FromNumber(i)),
                    new KeyValuePair<string, WebMessageValue>("count", countValue),
                }));
            }
        }
    }
}
