using System;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Called for every inbound message of the name it was subscribed to.
    /// </summary>
    /// <param name="message">The message. Its data and bytes stay valid after the call returns.</param>
    public delegate void WebMessageHandler(WebMessage message);

    /// <summary>
    /// One message on the bridge, in either direction — the C# side of the contract's <c>MessageEnvelope</c>.
    /// </summary>
    public sealed class WebMessage
    {
        /// <summary>Request id meaning "this message is not a request" (and, in <see cref="ReplyTo"/>, "not a reply").</summary>
        public const int NoRequestId = 0;

        /// <summary>
        /// Builds a message.
        /// </summary>
        /// <param name="messageName">The message name, for example <c>"game:paused"</c>. Must not be empty.</param>
        /// <param name="data">The structured payload. Null means no data.</param>
        /// <param name="bytes">Raw bytes sent beside the data. Null or empty means none.</param>
        /// <param name="requestId">Set on a request; the reply repeats it in <see cref="ReplyTo"/>.</param>
        /// <param name="replyTo">Set on a reply: the request id it answers.</param>
        /// <exception cref="ArgumentException"><paramref name="messageName"/> is null or empty.</exception>
        public WebMessage(string messageName, WebMessageValue data = null, byte[] bytes = null, int requestId = NoRequestId, int replyTo = NoRequestId)
        {
            if (string.IsNullOrEmpty(messageName)) throw new ArgumentException("A web message needs a name.", nameof(messageName));
            MessageName = messageName;
            Data = data ?? WebMessageValue.Null;
            Bytes = bytes != null && bytes.Length > 0 ? bytes : Array.Empty<byte>();
            RequestId = requestId;
            ReplyTo = replyTo;
        }

        /// <summary>The message name.</summary>
        public string MessageName { get; }

        /// <summary>The structured payload; <see cref="WebMessageValue.Null"/> when the message carries none.</summary>
        public WebMessageValue Data { get; }

        /// <summary>Raw bytes sent beside the data; empty when there are none. Never null.</summary>
        public byte[] Bytes { get; }

        /// <summary>The request id when this message is a request, otherwise <see cref="NoRequestId"/>.</summary>
        public int RequestId { get; }

        /// <summary>The request id this message answers when it is a reply, otherwise <see cref="NoRequestId"/>.</summary>
        public int ReplyTo { get; }

        /// <summary>True when the sender waits for a reply (answer it with <see cref="WebMessageBus.Reply"/>).</summary>
        public bool IsRequest => RequestId != NoRequestId;

        /// <summary>True when this message answers an earlier request.</summary>
        public bool IsReply => ReplyTo != NoRequestId;

        /// <summary>The message as <c>name data (n bytes)</c>, for logs.</summary>
        /// <returns>A one-line description.</returns>
        public override string ToString()
        {
            string bytesSuffix = Bytes.Length > 0 ? $" (+{Bytes.Length} bytes)" : string.Empty;
            return $"{MessageName} {Data.Encode()}{bytesSuffix}";
        }
    }

    /// <summary>
    /// The handle <see cref="WebMessageBus.Subscribe"/> returns; pass it to <see cref="WebMessageBus.Unsubscribe"/>.
    /// </summary>
    public readonly struct WebMessageSubscription : IEquatable<WebMessageSubscription>
    {
        /// <summary>
        /// Builds a handle. Only the bus creates them.
        /// </summary>
        /// <param name="messageName">The subscribed message name.</param>
        /// <param name="handler">The subscribed handler.</param>
        internal WebMessageSubscription(string messageName, WebMessageHandler handler)
        {
            MessageName = messageName;
            Handler = handler;
        }

        /// <summary>The subscribed message name.</summary>
        public string MessageName { get; }

        /// <summary>The subscribed handler.</summary>
        public WebMessageHandler Handler { get; }

        /// <summary>True when the handle refers to a subscription (the default handle does not).</summary>
        public bool IsValid => MessageName != null && Handler != null;

        /// <summary>Whether two handles name the same subscription.</summary>
        /// <param name="other">The other handle.</param>
        /// <returns>True when name and handler match.</returns>
        public bool Equals(WebMessageSubscription other) => MessageName == other.MessageName && Handler == other.Handler;

        /// <summary>Whether <paramref name="other"/> is a handle to the same subscription.</summary>
        /// <param name="other">The object to compare with.</param>
        /// <returns>True when it is an equal handle.</returns>
        public override bool Equals(object other) => other is WebMessageSubscription subscription && Equals(subscription);

        /// <summary>Hash of the name and handler.</summary>
        /// <returns>The hash code.</returns>
        public override int GetHashCode() => HashCode.Combine(MessageName, Handler);
    }

    /// <summary>
    /// Message names the bridge itself uses — the same strings as <c>BridgeMessage</c> in the templates'
    /// <c>src/messaging/protocol.ts</c>. Game code never posts these.
    /// </summary>
    public static class BridgeMessage
    {
        /// <summary>Tag every bridge envelope carries, so unrelated window messages are ignored.</summary>
        public const string SourceTag = "eventbus";

        /// <summary>Version of the bridge handshake. Raised only when the envelope changes incompatibly.</summary>
        public const int ProtocolVersion = 1;

        /// <summary>Game to host: the game side is listening. Data: <c>{ protocol }</c>. Posted by the transport.</summary>
        public const string Ready = "bridge:ready";

        /// <summary>Host to game: the host accepts the game. Data: <c>{ protocol }</c>.</summary>
        public const string Hello = "bridge:hello";

        /// <summary>Game to host: loading progress. Data: <c>{ progress }</c> from 0 to 100. Posted by the page template.</summary>
        public const string LoadProgress = "OnLoadProgress";

        /// <summary>Game to host: the game is ready to be shown.</summary>
        public const string LoadComplete = "OnLoadComplete";

        /// <summary>Game to host: the game ended. Data: <c>{ code, message }</c>.</summary>
        public const string Exit = "bridge:exit";

        /// <summary>Host to game: whether the game may hold the pointer. Data: <c>{ wanted }</c>.</summary>
        public const string PointerLock = "bridge:pointer-lock";

        /// <summary>Host to game: open another scene of the running game. Data: <c>{ level }</c>, a scene name.</summary>
        public const string OpenLevel = "bridge:open-level";

        /// <summary>Game to host: a scene finished loading. Data: <c>{ level }</c>, the scene name.</summary>
        public const string LevelChanged = "bridge:level-changed";

        /// <summary>Host to game, development players only: a request answered with frame and render statistics.</summary>
        public const string DebugStats = "debug:stats";
    }
}
