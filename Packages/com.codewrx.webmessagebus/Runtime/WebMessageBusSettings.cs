using System.Collections.Generic;
using UnityEngine;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Project settings of the web message bus. Create one with Assets ▸ Create ▸ Codewrx ▸ Web Message Bus Settings and
    /// keep it at <c>Resources/WebMessageBusSettings</c>; without one the defaults below apply.
    /// </summary>
    [CreateAssetMenu(fileName = ResourceName, menuName = "Codewrx/Web Message Bus Settings")]
    public sealed class WebMessageBusSettings : ScriptableObject
    {
        /// <summary>Name the settings asset must have inside a <c>Resources</c> folder.</summary>
        public const string ResourceName = "WebMessageBusSettings";

        /// <summary>The origin wildcard, accepted only in development players.</summary>
        public const string AnyOrigin = "*";

        /// <summary>
        /// Origins of host pages allowed to talk to the game, for example <c>https://play.example.com</c>.
        /// Empty means the game page's own origin only. <c>*</c> is refused in release players.
        /// </summary>
        [Tooltip("Host page origins allowed to talk to the game. Empty = the game page's own origin. '*' is refused in release players.")]
        public string[] AllowedOrigins = new string[0];

        /// <summary>Seconds a <see cref="WebMessageBus.Request"/> waits for its reply before it fails with a timeout.</summary>
        [Tooltip("Seconds a request waits for its reply.")]
        [Min(0.01f)]
        public float RequestTimeoutSeconds = 5f;

        /// <summary>When on, the bus posts <c>OnLoadComplete</c> once the host has answered the handshake.</summary>
        [Tooltip("Post OnLoadComplete once the host has answered the handshake.")]
        public bool ForwardLoadEvents = true;

        /// <summary>When on, the bus opens scenes the host asks for with <c>bridge:open-level</c> (build-list scenes only).</summary>
        [Tooltip("Open scenes the host asks for with bridge:open-level (scenes in the build list only).")]
        public bool HandleOpenLevelRequests = true;

        /// <summary>When on, the Editor and desktop loopback logs every message the game posts.</summary>
        [Tooltip("Log every message the game posts while the loopback transport is in use (Editor, desktop).")]
        public bool LogLoopbackTraffic = true;

        /// <summary>
        /// Loads the project's settings asset, or default settings when the project has none.
        /// </summary>
        /// <returns>The settings. Never null.</returns>
        public static WebMessageBusSettings Load()
        {
            WebMessageBusSettings settings = Resources.Load<WebMessageBusSettings>(ResourceName);
            return settings != null ? settings : CreateInstance<WebMessageBusSettings>();
        }

        /// <summary>
        /// The allowed origins this player may use: blank entries dropped, and <c>*</c> dropped with a warning in
        /// release players (D9).
        /// </summary>
        /// <param name="isDevelopmentBuild">Whether the running player is a development build (always true in the Editor).</param>
        /// <returns>The effective origins; empty means the game page's own origin.</returns>
        public string[] GetEffectiveAllowedOrigins(bool isDevelopmentBuild)
        {
            var origins = new List<string>();
            foreach (string origin in AllowedOrigins ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(origin)) continue;
                string trimmedOrigin = origin.Trim();
                if (trimmedOrigin == AnyOrigin && !isDevelopmentBuild)
                {
                    Debug.LogWarning("[WebMessageBus] The '*' allowed origin is refused in release players; it was ignored.");
                    continue;
                }
                origins.Add(trimmedOrigin);
            }
            return origins.ToArray();
        }
    }
}
