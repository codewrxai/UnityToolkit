using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace Codewrx.Messaging.Editor
{
    /// <summary>
    /// Editor window for the loopback: shows whether the bus is connected, injects inbound messages as the host page
    /// would, and lists what the game posted. Open it from Window ▸ Codewrx ▸ Web Message Bus.
    /// </summary>
    public sealed class WebMessageBusWindow : EditorWindow
    {
        /// <summary>How many recent outbound messages the window lists.</summary>
        private const int ShownOutboundCount = 50;

        /// <summary>Height of the JSON data field, in pixels.</summary>
        private const float DataFieldHeight = 60f;

        /// <summary>The message name to inject.</summary>
        private string injectMessageName = "test:echo";

        /// <summary>The JSON data to inject; blank means no data.</summary>
        private string injectDataJson = "{ \"text\": \"hello\" }";

        /// <summary>Whether to inject as a request (with a request id).</summary>
        private bool injectAsRequest;

        /// <summary>The id given to the next injected request; counts down from -1 so it never meets the game's ids.</summary>
        private int nextInjectedRequestId = -1;

        /// <summary>The last parse error of the data field, shown under it.</summary>
        private string dataError = string.Empty;

        /// <summary>Scroll position of the outbound list.</summary>
        private Vector2 outboundScroll;

        /// <summary>Opens the window.</summary>
        [MenuItem("Window/Codewrx/Web Message Bus")]
        public static void Open()
        {
            GetWindow<WebMessageBusWindow>("Web Message Bus");
        }

        /// <summary>Repaints while playing, so the outbound list stays current.</summary>
        private void OnInspectorUpdate()
        {
            if (Application.isPlaying) Repaint();
        }

        /// <summary>Draws the status, the inject form and the outbound list.</summary>
        private void OnGUI()
        {
            DrawStatus();
            EditorGUILayout.Space();
            DrawInjectForm();
            EditorGUILayout.Space();
            DrawOutboundList();
        }

        /// <summary>Draws the connection state.</summary>
        private void DrawStatus()
        {
            string transportName = WebMessageBus.ActiveTransport?.GetType().Name ?? "not installed";
            EditorGUILayout.LabelField("Transport", transportName);
            EditorGUILayout.LabelField("Host connected", WebMessageBus.IsHostConnected ? "yes" : "no");
            EditorGUILayout.LabelField("Pointer lock wanted", WebMessageBus.PointerLockWanted ? "yes" : "no");
        }

        /// <summary>Draws the form that injects one inbound message.</summary>
        private void DrawInjectForm()
        {
            EditorGUILayout.LabelField("Inject inbound message", EditorStyles.boldLabel);
            injectMessageName = EditorGUILayout.TextField("Message name", injectMessageName);
            EditorGUILayout.LabelField("Data (JSON)");
            injectDataJson = EditorGUILayout.TextArea(injectDataJson, GUILayout.Height(DataFieldHeight));
            injectAsRequest = EditorGUILayout.Toggle("As request", injectAsRequest);
            if (!string.IsNullOrEmpty(dataError)) EditorGUILayout.HelpBox(dataError, MessageType.Error);
            using (new EditorGUI.DisabledScope(!CanInject()))
            {
                if (GUILayout.Button("Inject")) InjectFromForm();
            }
            if (!Application.isPlaying) EditorGUILayout.HelpBox("Enter Play Mode to inject messages.", MessageType.Info);
        }

        /// <summary>Lists the most recent messages the game posted.</summary>
        private void DrawOutboundList()
        {
            EditorGUILayout.LabelField("Posted by the game (newest first)", EditorStyles.boldLabel);
            if (!(WebMessageBus.ActiveTransport is LoopbackTransport loopback)) return;
            IReadOnlyList<WebMessage> recent = loopback.RecentOutbound;
            outboundScroll = EditorGUILayout.BeginScrollView(outboundScroll);
            int oldestShown = Math.Max(0, recent.Count - ShownOutboundCount);
            for (int i = recent.Count - 1; i >= oldestShown; i--)
            {
                EditorGUILayout.SelectableLabel(recent[i].ToString(), GUILayout.Height(EditorGUIUtility.singleLineHeight));
            }
            EditorGUILayout.EndScrollView();
        }

        /// <summary>Whether an inject can happen now.</summary>
        /// <returns>True while playing with the loopback transport and a message name set.</returns>
        private bool CanInject()
        {
            return Application.isPlaying && WebMessageBus.ActiveTransport is LoopbackTransport && !string.IsNullOrWhiteSpace(injectMessageName);
        }

        /// <summary>Parses the form and injects the message.</summary>
        private void InjectFromForm()
        {
            if (!TryParseData(out WebMessageValue data)) return;
            int requestId = injectAsRequest ? nextInjectedRequestId-- : WebMessage.NoRequestId;
            WebMessageBus.Inject(new WebMessage(injectMessageName.Trim(), data, null, requestId));
        }

        /// <summary>Parses the data field.</summary>
        /// <param name="data">The parsed value, or <see cref="WebMessageValue.Null"/> when the field is blank.</param>
        /// <returns>False when the field holds invalid JSON.</returns>
        private bool TryParseData(out WebMessageValue data)
        {
            data = WebMessageValue.Null;
            dataError = string.Empty;
            if (string.IsNullOrWhiteSpace(injectDataJson)) return true;
            try
            {
                data = WebMessageValue.Decode(injectDataJson);
                return true;
            }
            catch (JsonReaderException exception)
            {
                dataError = exception.Message;
                return false;
            }
        }
    }
}
