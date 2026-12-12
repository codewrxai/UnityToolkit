using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Codewrx.Messaging;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Codewrx.TestProject.Editor
{
    /// <summary>
    /// Builds the test project's development WebGL player from the terminal (the Unity WebGL game platform, not the
    /// BabylonJS asset-editor role). <c>UnityToolkit/Tools/build-webgl.sh</c> calls it through
    /// <c>unity build --execute-method Codewrx.TestProject.Editor.WebGLPlayerBuild.Build --output &lt;folder&gt;</c>.
    /// It makes sure the bridge settings asset allows the UnityTemplate dev server's origins (and, for this development
    /// player, the App Builder's WebContainer preview pattern), sets the Web player
    /// settings the bridge needs (CodewrxBridge template; gzip without the decompression fallback for release builds), and
    /// builds with the project's WebGL build profile as a development player. Unity applies Compression Format only to
    /// release builds, so this development build comes out uncompressed (plain <c>.wasm</c> / <c>.data</c> /
    /// <c>.framework.js</c>), and the build server sends it without <c>Content-Encoding</c>.
    /// </summary>
    public static class WebGLPlayerBuild
    {
        /// <summary>The WebGL build profile <c>unity build --create-profile WebGL</c> writes.</summary>
        private const string BuildProfileFolder = "Assets/Settings/Build Profiles";

        /// <summary>Folder of the bridge settings asset; the bus loads it with <c>Resources.Load</c>.</summary>
        private const string ResourcesFolder = "Assets/Resources";

        /// <summary>The page template the bridge needs: no splash, loader progress posted to the host.</summary>
        private const string BridgeTemplateName = "PROJECT:CodewrxBridge";

        /// <summary>Command-line flag the Unity CLI forwards <c>--output</c> as.</summary>
        private const string BuildOutputArgument = "-buildOutput";

        /// <summary>Output folder used when the command line names none, relative to the project.</summary>
        private const string DefaultOutputFolder = "../Export";

        /// <summary>Exit code for a failed build, so the CLI and the shell script see the failure.</summary>
        private const int BuildFailedExitCode = 1;

        /// <summary>
        /// Origins of the pages allowed to embed the player and talk to the bus: UnityTemplate's dev server on its
        /// usual port and on its fallback port. Never <c>*</c>.
        /// </summary>
        private static readonly string[] HostOrigins = { "http://localhost:5314", "http://localhost:5324" };

        /// <summary>
        /// Host patterns allowed in development players only: the App Builder's WebContainer preview, whose
        /// <c>*.webcontainer-api.io</c> host changes between sessions (D1). Release players drop them at run time anyway;
        /// a release build also removes them from the asset.
        /// </summary>
        private static readonly string[] DevelopmentHostOrigins = { "https://*.webcontainer-api.io" };

        /// <summary>Build options of the player: always a development build, for iterating with the App Builder.</summary>
        private const BuildOptions PlayerBuildOptions = BuildOptions.Development;

        /// <summary>
        /// Prepares the settings and builds the development WebGL player into the folder named by <c>-buildOutput</c>.
        /// Exits the editor with code 1 when the build does not succeed.
        /// </summary>
        public static void Build()
        {
            string outputFolder = Path.GetFullPath(ReadArgument(BuildOutputArgument) ?? DefaultOutputFolder);
            bool isDevelopmentBuild = (PlayerBuildOptions & BuildOptions.Development) != 0;
            EnsureBridgeSettings(isDevelopmentBuild);
            ConfigureWebPlayerSettings();
            BuildReport report = BuildWithProfile(outputFolder);
            BuildSummary summary = report.summary;
            Debug.Log($"[WebGLPlayerBuild] Result {summary.result}: {summary.totalSize} bytes in {summary.totalTime.TotalSeconds:F0} s, {summary.totalErrors} errors, {summary.totalWarnings} warnings, output {outputFolder}");
            if (summary.result != BuildResult.Succeeded && Application.isBatchMode) EditorApplication.Exit(BuildFailedExitCode);
        }

        /// <summary>
        /// Creates <c>Assets/Resources/WebMessageBusSettings.asset</c> with the host origins, or adds any that are missing.
        /// A development build also allows the development-only host patterns; any other build removes them.
        /// </summary>
        /// <param name="isDevelopmentBuild">Whether the player being built is a development build.</param>
        private static void EnsureBridgeSettings(bool isDevelopmentBuild)
        {
            string assetPath = $"{ResourcesFolder}/{WebMessageBusSettings.ResourceName}.asset";
            var settings = AssetDatabase.LoadAssetAtPath<WebMessageBusSettings>(assetPath);
            bool isNewAsset = settings == null;
            if (isNewAsset)
            {
                Directory.CreateDirectory(ResourcesFolder);
                settings = ScriptableObject.CreateInstance<WebMessageBusSettings>();
            }
            string[] currentOrigins = settings.AllowedOrigins ?? new string[0];
            var origins = new List<string>(currentOrigins);
            foreach (string hostOrigin in HostOrigins)
            {
                if (!origins.Contains(hostOrigin)) origins.Add(hostOrigin);
            }
            foreach (string developmentOrigin in DevelopmentHostOrigins)
            {
                if (!isDevelopmentBuild) origins.Remove(developmentOrigin);
                else if (!origins.Contains(developmentOrigin)) origins.Add(developmentOrigin);
            }
            settings.AllowedOrigins = origins.ToArray();
            if (isNewAsset)
            {
                AssetDatabase.CreateAsset(settings, assetPath);
                AssetDatabase.SaveAssets();
                return;
            }
            if (origins.SequenceEqual(currentOrigins)) return;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Sets the Web player settings: the CodewrxBridge template, gzip with no decompression fallback (used by release
        /// builds only, for which the server sends <c>Content-Encoding: gzip</c>; development builds are never
        /// compressed), and no IndexedDB data cache while iterating.
        /// </summary>
        private static void ConfigureWebPlayerSettings()
        {
            PlayerSettings.WebGL.template = BridgeTemplateName;
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
            PlayerSettings.WebGL.decompressionFallback = false;
            PlayerSettings.WebGL.dataCaching = false;
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Builds with the project's WebGL build profile as a development player, or with the WebGL target when the
        /// project has no profile yet.
        /// </summary>
        /// <param name="outputFolder">Absolute output folder.</param>
        /// <returns>Unity's build report.</returns>
        private static BuildReport BuildWithProfile(string outputFolder)
        {
            BuildProfile profile = FindWebGLProfile();
            if (profile == null)
            {
                Debug.LogWarning("[WebGLPlayerBuild] No WebGL build profile found; building with the WebGL target.");
                return BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = Array.ConvertAll(EditorBuildSettings.scenes, scene => scene.path),
                    target = BuildTarget.WebGL,
                    locationPathName = outputFolder,
                    options = PlayerBuildOptions,
                });
            }
            BuildProfile.SetActiveBuildProfile(profile);
            return BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
            {
                buildProfile = profile,
                locationPathName = outputFolder,
                options = PlayerBuildOptions,
            });
        }

        /// <summary>Finds the first build profile asset for the WebGL target.</summary>
        /// <returns>The profile, or null.</returns>
        private static BuildProfile FindWebGLProfile()
        {
            if (!AssetDatabase.IsValidFolder(BuildProfileFolder)) return null;
            foreach (string guid in AssetDatabase.FindAssets("t:BuildProfile", new[] { BuildProfileFolder }))
            {
                var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(AssetDatabase.GUIDToAssetPath(guid));
                if (profile != null && profile.name.IndexOf("Web", StringComparison.OrdinalIgnoreCase) >= 0) return profile;
            }
            return null;
        }

        /// <summary>Reads the value after a command-line flag.</summary>
        /// <param name="flag">The flag, for example <c>-buildOutput</c>.</param>
        /// <returns>The value, or null when the flag is absent.</returns>
        private static string ReadArgument(string flag)
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(arguments, flag);
            return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
        }
    }
}
