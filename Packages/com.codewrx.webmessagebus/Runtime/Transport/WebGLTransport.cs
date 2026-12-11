#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;
using Newtonsoft.Json;
using UnityEngine;

namespace Codewrx.Messaging
{
    /// <summary>
    /// The transport of WebGL players. It talks to <c>Plugins/WebGL/WebMessageBus.jslib</c>: the script checks each
    /// window message's source and origin before anything reaches WebAssembly memory, writes accepted envelopes into one
    /// buffer and calls <see cref="ReceiveFromPage"/>; outbound, the bus hands it one encoded batch per frame.
    /// </summary>
    public sealed class WebGLTransport : IWebMessageTransport
    {
        /// <summary>Signature of the one callback the page-side script calls with each inbound buffer.</summary>
        /// <param name="buffer">Start of the buffer in WebAssembly memory. Valid only during the call.</param>
        /// <param name="length">Meaningful length of the buffer, in bytes.</param>
        private delegate void InboundCallback(IntPtr buffer, int length);

        /// <summary>
        /// The installed transport. The page-side callback must be a static method, so it reaches the instance here.
        /// </summary>
        private static WebGLTransport installedTransport;

        /// <summary>The bus's inbound queue; null when not installed.</summary>
        private Action<WebMessage> receiveInbound;

        /// <summary>
        /// The scene named by the page's <c>?scene=</c>, read once from the page template.
        /// </summary>
        public string StartSceneName { get; private set; } = string.Empty;

        /// <summary>
        /// Installs the page listener and posts <c>bridge:ready</c> to the parent page.
        /// </summary>
        /// <param name="allowedOrigins">Origins the host page may have; empty means the game page's own origin.</param>
        /// <param name="receiveInbound">The bus's inbound queue.</param>
        public void Install(string[] allowedOrigins, Action<WebMessage> receiveInbound)
        {
            this.receiveInbound = receiveInbound;
            installedTransport = this;
            StartSceneName = WebMessageBus_GetStartScene() ?? string.Empty;
            string allowedOriginsJson = JsonConvert.SerializeObject(allowedOrigins);
            WebMessageBus_Install(ReceiveFromPage, allowedOriginsJson, BridgeMessage.ProtocolVersion);
        }

        /// <summary>
        /// Hands one batch to the page-side script, which copies what it needs before returning.
        /// </summary>
        /// <param name="batch">The encoded batch.</param>
        public void Flush(byte[] batch)
        {
            GCHandle pinnedBatch = GCHandle.Alloc(batch, GCHandleType.Pinned);
            try
            {
                WebMessageBus_Flush(pinnedBatch.AddrOfPinnedObject(), batch.Length);
            }
            finally
            {
                pinnedBatch.Free();
            }
        }

        /// <summary>Removes the page listener.</summary>
        public void Dispose()
        {
            WebMessageBus_Release();
            receiveInbound = null;
            if (installedTransport == this) installedTransport = null;
        }

        /// <summary>
        /// The callback the page-side script calls for each accepted inbound message. It copies the buffer out of
        /// WebAssembly memory, decodes it and queues the messages; dispatch happens later on the player loop.
        /// </summary>
        /// <param name="buffer">Start of the buffer. Freed by the script after this returns.</param>
        /// <param name="length">Meaningful length of the buffer, in bytes.</param>
        [MonoPInvokeCallback(typeof(InboundCallback))]
        private static void ReceiveFromPage(IntPtr buffer, int length)
        {
            Action<WebMessage> receiver = installedTransport?.receiveInbound;
            if (receiver == null || buffer == IntPtr.Zero || length <= 0) return;
            var managedBuffer = new byte[length];
            Marshal.Copy(buffer, managedBuffer, 0, length);
            try
            {
                List<WebMessage> messages = WebMessageEnvelopeCodec.DecodeBatch(managedBuffer, length);
                foreach (WebMessage message in messages) receiver(message);
            }
            catch (FormatException exception)
            {
                Debug.LogWarning($"[WebMessageBus] Dropped a malformed inbound message: {exception.Message}");
            }
        }

        /// <summary>Installs the window <c>message</c> listener and posts <c>bridge:ready</c>.</summary>
        /// <param name="callback">The inbound callback.</param>
        /// <param name="allowedOriginsJson">JSON array of allowed origins.</param>
        /// <param name="protocolVersion">The bridge protocol version announced in <c>bridge:ready</c>.</param>
        [DllImport("__Internal")]
        private static extern void WebMessageBus_Install(InboundCallback callback, string allowedOriginsJson, int protocolVersion);

        /// <summary>Posts one encoded batch to the parent page, one <c>postMessage</c> per envelope.</summary>
        /// <param name="batch">Start of the encoded batch.</param>
        /// <param name="length">Length of the batch, in bytes.</param>
        [DllImport("__Internal")]
        private static extern void WebMessageBus_Flush(IntPtr batch, int length);

        /// <summary>Removes the window <c>message</c> listener.</summary>
        [DllImport("__Internal")]
        private static extern void WebMessageBus_Release();

        /// <summary>Returns the scene the page template read from <c>?scene=</c>, or an empty string.</summary>
        /// <returns>The scene name.</returns>
        [DllImport("__Internal")]
        private static extern string WebMessageBus_GetStartScene();
    }
}
#endif
