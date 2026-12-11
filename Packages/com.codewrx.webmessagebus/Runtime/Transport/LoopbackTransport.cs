using System;
using System.Collections.Generic;
using UnityEngine;

namespace Codewrx.Messaging
{
    /// <summary>
    /// The transport of the Editor and desktop players: it plays the host page. It answers <c>bridge:ready</c> with
    /// <c>bridge:hello</c> at once, keeps every flushed batch for inspection and tests, logs what the game posts, and
    /// delivers messages injected with <see cref="Inject"/> as if the page had sent them.
    /// </summary>
    public sealed class LoopbackTransport : IWebMessageTransport
    {
        /// <summary>How many recent outbound messages <see cref="RecentOutbound"/> keeps for the Editor window.</summary>
        public const int RecentOutboundCapacity = 200;

        /// <summary>Every batch flushed since the transport was installed, decoded, oldest first.</summary>
        private readonly List<IReadOnlyList<WebMessage>> flushes = new List<IReadOnlyList<WebMessage>>();

        /// <summary>The most recent outbound messages, oldest first, at most <see cref="RecentOutboundCapacity"/>.</summary>
        private readonly List<WebMessage> recentOutbound = new List<WebMessage>();

        /// <summary>Whether flushed messages are written to the Console.</summary>
        private readonly bool logTraffic;

        /// <summary>The bus's inbound queue; null before <see cref="Install"/> and after <see cref="Dispose"/>.</summary>
        private Action<WebMessage> receiveInbound;

        /// <summary>
        /// Builds a loopback transport.
        /// </summary>
        /// <param name="logTraffic">Whether to log every message the game posts.</param>
        public LoopbackTransport(bool logTraffic)
        {
            this.logTraffic = logTraffic;
        }

        /// <summary>Every batch flushed since install, decoded, oldest first. One entry per frame that posted anything.</summary>
        public IReadOnlyList<IReadOnlyList<WebMessage>> Flushes => flushes;

        /// <summary>The most recent outbound messages across batches, oldest first.</summary>
        public IReadOnlyList<WebMessage> RecentOutbound => recentOutbound;

        /// <summary>The loopback has no page, so no start scene.</summary>
        public string StartSceneName => string.Empty;

        /// <summary>
        /// Starts the loopback and answers the handshake as a host page would.
        /// </summary>
        /// <param name="allowedOrigins">Ignored: there is no page to check.</param>
        /// <param name="receiveInbound">The bus's inbound queue.</param>
        public void Install(string[] allowedOrigins, Action<WebMessage> receiveInbound)
        {
            this.receiveInbound = receiveInbound;
            Inject(new WebMessage(BridgeMessage.Hello, ProtocolData()));
        }

        /// <summary>
        /// Decodes and records one batch, and logs it when logging is on.
        /// </summary>
        /// <param name="batch">The encoded batch.</param>
        public void Flush(byte[] batch)
        {
            List<WebMessage> messages = WebMessageEnvelopeCodec.DecodeBatch(batch, batch.Length);
            flushes.Add(messages);
            foreach (WebMessage message in messages)
            {
                RememberOutbound(message);
                if (logTraffic) Debug.Log($"[WebMessageBus] loopback out: {message}");
            }
        }

        /// <summary>
        /// Delivers a message to the game as if the host page had posted it. It is dispatched at the start of the
        /// next frame, like a real inbound message.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <exception cref="InvalidOperationException">The transport is not installed.</exception>
        public void Inject(WebMessage message)
        {
            if (receiveInbound == null) throw new InvalidOperationException("The loopback transport is not installed.");
            receiveInbound(message);
        }

        /// <summary>Forgets the recorded batches, so a test can count from zero.</summary>
        public void ClearRecorded()
        {
            flushes.Clear();
            recentOutbound.Clear();
        }

        /// <summary>Stops delivering injected messages.</summary>
        public void Dispose()
        {
            receiveInbound = null;
        }

        /// <summary>Adds one message to the bounded recent list.</summary>
        /// <param name="message">The outbound message.</param>
        private void RememberOutbound(WebMessage message)
        {
            if (recentOutbound.Count == RecentOutboundCapacity) recentOutbound.RemoveAt(0);
            recentOutbound.Add(message);
        }

        /// <summary>The handshake payload, <c>{ protocol }</c>.</summary>
        /// <returns>The payload.</returns>
        private static WebMessageValue ProtocolData()
        {
            return WebMessageValue.FromFields(new[]
            {
                new KeyValuePair<string, WebMessageValue>("protocol", WebMessageValue.FromNumber(BridgeMessage.ProtocolVersion)),
            });
        }
    }
}
