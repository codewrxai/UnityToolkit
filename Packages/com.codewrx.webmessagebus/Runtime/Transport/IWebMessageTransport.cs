using System;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Moves encoded message batches between the bus and the page. <see cref="WebGLTransport"/> talks to the browser
    /// in WebGL players; <see cref="LoopbackTransport"/> stands in for the page everywhere else.
    /// </summary>
    public interface IWebMessageTransport : IDisposable
    {
        /// <summary>
        /// Starts listening for the host and announces the game with <c>bridge:ready</c>.
        /// </summary>
        /// <param name="allowedOrigins">Origins the host page may have; empty means the game page's own origin.</param>
        /// <param name="receiveInbound">Called with each inbound message. It only queues, so it may run outside the player loop.</param>
        void Install(string[] allowedOrigins, Action<WebMessage> receiveInbound);

        /// <summary>
        /// Sends one frame's outbound messages, encoded by the bus into one buffer. Called at most once per frame.
        /// </summary>
        /// <param name="batch">The encoded batch. The transport must not keep it after the call returns.</param>
        void Flush(byte[] batch);

        /// <summary>
        /// The scene the page asked the player to start in (<c>?scene=</c>), or an empty string when it named none.
        /// </summary>
        string StartSceneName { get; }
    }
}
