using System.Collections.Generic;
using System.Text.RegularExpressions;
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
        /// An exact origin as browsers report it: lower-case scheme, a host name, IPv4 or bracketed IPv6 address, an
        /// optional port, and no path.
        /// </summary>
        private static readonly Regex ExactOriginFormat = new Regex(
            @"^[a-z][a-z0-9+.-]*://(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*|\[[0-9a-f:.]+\])(?::[0-9]{1,5})?$",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// A subdomain pattern <c>scheme://*.domain</c>: <c>*</c> is the whole first label, the domain has at least one
        /// dot, and there is no port and no path. It matches any origin of that scheme whose host ends in <c>.domain</c>
        /// and that has no explicit port.
        /// </summary>
        private static readonly Regex SubdomainPatternFormat = new Regex(
            @"^[a-z][a-z0-9+.-]*://\*(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?){2,}$",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// Origins of host pages allowed to talk to the game, for example <c>https://play.example.com</c>, or a
        /// subdomain pattern such as <c>https://*.webcontainer-api.io</c>. Empty means the game page's own origin only.
        /// <c>*</c> and subdomain patterns are refused in release players; malformed entries are refused in every build.
        /// </summary>
        [Tooltip("Host page origins allowed to talk to the game, or a subdomain pattern like 'https://*.example.com'. Empty = the game page's own origin. '*' and patterns are refused in release players.")]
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
        /// The allowed origins this player may use: blank entries dropped, malformed entries dropped with a warning,
        /// and <c>*</c> and subdomain patterns (<c>scheme://*.domain</c>) dropped with a warning in release players
        /// (D9, D1). The page script resolves a kept pattern against the real parent origin once, at install.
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
                bool isDevelopmentOnly = trimmedOrigin == AnyOrigin || IsSubdomainPattern(trimmedOrigin);
                if (!isDevelopmentOnly && !IsExactOrigin(trimmedOrigin))
                {
                    Debug.LogWarning($"[WebMessageBus] The allowed origin '{trimmedOrigin}' is neither an origin (scheme://host[:port]) nor a subdomain pattern (scheme://*.domain); it was ignored.");
                    continue;
                }
                if (isDevelopmentOnly && !isDevelopmentBuild)
                {
                    Debug.LogWarning($"[WebMessageBus] The '{trimmedOrigin}' allowed origin is refused in release players; it was ignored.");
                    continue;
                }
                origins.Add(trimmedOrigin);
            }
            return origins.ToArray();
        }

        /// <summary>
        /// Whether an allow-list entry is a subdomain pattern <c>scheme://*.domain</c> (at least one dot in the domain,
        /// no port, no path).
        /// </summary>
        /// <param name="origin">The trimmed entry.</param>
        /// <returns>True for a well-formed subdomain pattern.</returns>
        public static bool IsSubdomainPattern(string origin)
        {
            return origin != null && SubdomainPatternFormat.IsMatch(origin);
        }

        /// <summary>
        /// Whether an allow-list entry is an exact origin as a browser reports it (<c>scheme://host[:port]</c>, lower case,
        /// no path or trailing slash).
        /// </summary>
        /// <param name="origin">The trimmed entry.</param>
        /// <returns>True for a well-formed exact origin.</returns>
        public static bool IsExactOrigin(string origin)
        {
            return origin != null && ExactOriginFormat.IsMatch(origin);
        }
    }
}
