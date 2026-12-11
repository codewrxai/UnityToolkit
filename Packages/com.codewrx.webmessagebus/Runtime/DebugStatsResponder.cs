#if ENABLE_PROFILER || UNITY_INCLUDE_INSTRUMENTATION || UNITY_EDITOR
using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Development players only (D17): reads frame and render statistics from <see cref="ProfilerRecorder"/> counters
    /// for the <c>debug:stats</c> answer that <c>bt-optimize</c> asks for. Compiled only where
    /// <c>ENABLE_PROFILER</c> or <c>UNITY_INCLUDE_INSTRUMENTATION</c> is defined (development players and the
    /// instrumented managed code variants), so release players built with the default Release variant leave it out.
    /// </summary>
    internal sealed class DebugStatsResponder : IDisposable
    {
        /// <summary>Nanoseconds in one millisecond, for the main-thread timer.</summary>
        private const double NanosecondsPerMillisecond = 1000000.0;

        /// <summary>Milliseconds in one second, for the frame time.</summary>
        private const double MillisecondsPerSecond = 1000.0;

        /// <summary>Main-thread time of the last frame, in nanoseconds.</summary>
        private ProfilerRecorder mainThreadRecorder;

        /// <summary>Draw calls of the last frame.</summary>
        private ProfilerRecorder drawCallsRecorder;

        /// <summary>Batches of the last frame.</summary>
        private ProfilerRecorder batchesRecorder;

        /// <summary>SetPass calls of the last frame.</summary>
        private ProfilerRecorder setPassCallsRecorder;

        /// <summary>Triangles drawn in the last frame.</summary>
        private ProfilerRecorder trianglesRecorder;

        /// <summary>Starts the recorders. They run until <see cref="Dispose"/>.</summary>
        public DebugStatsResponder()
        {
            mainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");
            drawCallsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            batchesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            setPassCallsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            trianglesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        }

        /// <summary>
        /// The statistics of the last frame: <c>frameTimeMilliseconds</c>, <c>mainThreadMilliseconds</c>,
        /// <c>drawCalls</c>, <c>batches</c>, <c>setPassCalls</c>, <c>triangles</c> and <c>graphicsApi</c>.
        /// A counter the platform does not provide reads 0.
        /// </summary>
        /// <returns>The statistics object.</returns>
        public WebMessageValue CaptureStats()
        {
            return WebMessageValue.FromFields(new[]
            {
                Field("frameTimeMilliseconds", Time.unscaledDeltaTime * MillisecondsPerSecond),
                Field("mainThreadMilliseconds", mainThreadRecorder.LastValue / NanosecondsPerMillisecond),
                Field("drawCalls", drawCallsRecorder.LastValue),
                Field("batches", batchesRecorder.LastValue),
                Field("setPassCalls", setPassCallsRecorder.LastValue),
                Field("triangles", trianglesRecorder.LastValue),
                new KeyValuePair<string, WebMessageValue>("graphicsApi", WebMessageValue.FromText(SystemInfo.graphicsDeviceType.ToString())),
            });
        }

        /// <summary>Stops the recorders.</summary>
        public void Dispose()
        {
            mainThreadRecorder.Dispose();
            drawCallsRecorder.Dispose();
            batchesRecorder.Dispose();
            setPassCallsRecorder.Dispose();
            trianglesRecorder.Dispose();
        }

        /// <summary>One numeric field of the statistics object.</summary>
        /// <param name="fieldName">The field name.</param>
        /// <param name="value">The value.</param>
        /// <returns>The field.</returns>
        private static KeyValuePair<string, WebMessageValue> Field(string fieldName, double value)
        {
            return new KeyValuePair<string, WebMessageValue>(fieldName, WebMessageValue.FromNumber(value));
        }
    }
}
#endif
