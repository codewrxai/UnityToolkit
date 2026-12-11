using System;
using UnityEngine;
using UnityEngine.Events;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Inspector-friendly way to react to one inbound message name: set <see cref="MessageName"/> and wire
    /// <see cref="OnMessage"/>. It receives only while the component is enabled — it subscribes in <c>OnEnable</c> and
    /// unsubscribes in <c>OnDisable</c>, so it follows its GameObject through scene loads.
    /// </summary>
    [AddComponentMenu("Codewrx/Web Message Listener")]
    public sealed class WebMessageListener : MonoBehaviour
    {
        /// <summary>UnityEvent that carries the received message.</summary>
        [Serializable]
        public sealed class WebMessageEvent : UnityEvent<WebMessage> { }

        /// <summary>The inbound message name to listen for, for example <c>"menu:start"</c>.</summary>
        [Tooltip("The inbound message name to listen for, for example 'menu:start'.")]
        public string MessageName = string.Empty;

        /// <summary>Raised with each received message while the component is enabled.</summary>
        public WebMessageEvent OnMessage = new WebMessageEvent();

        /// <summary>The live subscription; invalid while disabled.</summary>
        private WebMessageSubscription subscription;

        /// <summary>Subscribes to <see cref="MessageName"/>.</summary>
        private void OnEnable()
        {
            if (string.IsNullOrEmpty(MessageName)) return;
            subscription = WebMessageBus.Subscribe(MessageName, RaiseOnMessage);
        }

        /// <summary>Unsubscribes, so nothing is received while disabled or destroyed.</summary>
        private void OnDisable()
        {
            WebMessageBus.Unsubscribe(subscription);
            subscription = default;
        }

        /// <summary>Forwards one message to <see cref="OnMessage"/>.</summary>
        /// <param name="message">The received message.</param>
        private void RaiseOnMessage(WebMessage message)
        {
            OnMessage.Invoke(message);
        }
    }
}
