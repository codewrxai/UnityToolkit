using System;
using System.IO;
using Codewrx.TestProject;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Codewrx.TestProject.Editor
{
    /// <summary>
    /// Builds the test project's three scenes from the terminal and puts them in the build's scene list:
    /// <c>unity run UnityToolkit/TestProject -- -executeMethod Codewrx.TestProject.Editor.BuildTestScenes.Build</c>.
    /// Scene01 (the start-up scene) has a floor, a light, the echo behaviour and one cube mesh placed 225 times;
    /// Scene02 and Scene03 each have the echo behaviour and their own colours and layout, so they differ at a glance.
    /// <see cref="CaptureSnapshots"/> renders each scene from its camera to a PNG.
    /// </summary>
    public static class BuildTestScenes
    {
        /// <summary>Folder the scenes are saved in.</summary>
        private const string ScenesFolder = "Assets/Scenes";

        /// <summary>Folder the scene materials are saved in.</summary>
        private const string MaterialsFolder = "Assets/Materials";

        /// <summary>The URP shader every scene material uses.</summary>
        private const string LitShaderName = "Universal Render Pipeline/Lit";

        /// <summary>Pillars per side of Scene01's grid; the grid holds this number squared (225, at least 200).</summary>
        private const int PillarGridSize = 15;

        /// <summary>Distance between neighbouring pillars, in meters.</summary>
        private const float PillarSpacing = 1.6f;

        /// <summary>Spheres in Scene02's ring.</summary>
        private const int RingSphereCount = 24;

        /// <summary>Radius of Scene02's ring, in meters.</summary>
        private const float RingRadius = 8f;

        /// <summary>Cylinders in Scene03's spiral.</summary>
        private const int SpiralCylinderCount = 40;

        /// <summary>Width of each snapshot, in pixels.</summary>
        private const int SnapshotWidth = 1280;

        /// <summary>Height of each snapshot, in pixels.</summary>
        private const int SnapshotHeight = 720;

        /// <summary>Depth-buffer bits of the snapshot render target.</summary>
        private const int SnapshotDepthBits = 24;

        /// <summary>Command-line flag naming the snapshot output folder.</summary>
        private const string SnapshotFolderArgument = "-snapshotFolder";

        /// <summary>The three scene names, in build order.</summary>
        public static readonly string[] SceneNames = { "Scene01", "Scene02", "Scene03" };

        /// <summary>Creates the three scenes and sets them as the build's scene list, Scene01 first.</summary>
        [MenuItem("Tools/Codewrx/Build Test Scenes")]
        public static void Build()
        {
            Directory.CreateDirectory(ScenesFolder);
            Directory.CreateDirectory(MaterialsFolder);
            CreateScene(SceneNames[0], new Color(0.55f, 0.75f, 0.95f), PopulateScene01);
            CreateScene(SceneNames[1], new Color(0.16f, 0.08f, 0.24f), PopulateScene02);
            CreateScene(SceneNames[2], new Color(0.95f, 0.55f, 0.30f), PopulateScene03);
            SetBuildSceneList();
            AssetDatabase.SaveAssets();
            Debug.Log($"[BuildTestScenes] Built {string.Join(", ", SceneNames)} and set them as the build's scene list.");
        }

        /// <summary>
        /// Renders each test scene from its camera into a PNG named after the scene, in the folder given with
        /// <c>-snapshotFolder &lt;path&gt;</c> (default <c>Snapshots/</c> beside the project's Assets).
        /// </summary>
        public static void CaptureSnapshots()
        {
            string outputFolder = ReadArgument(SnapshotFolderArgument) ?? Path.GetFullPath("Snapshots");
            Directory.CreateDirectory(outputFolder);
            foreach (string sceneName in SceneNames)
            {
                EditorSceneManager.OpenScene(ScenePath(sceneName), OpenSceneMode.Single);
                string outputPath = Path.Combine(outputFolder, sceneName + ".png");
                RenderCameraToPng(Camera.main, outputPath);
                Debug.Log($"[BuildTestScenes] Captured {sceneName} to {outputPath}");
            }
        }

        /// <summary>Creates one scene with the shared furniture, lets the caller add its layout, and saves it.</summary>
        /// <param name="sceneName">The scene name.</param>
        /// <param name="backgroundColor">The camera's background colour.</param>
        /// <param name="populate">Adds the scene's own objects.</param>
        private static void CreateScene(string sceneName, Color backgroundColor, Action populate)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.Lerp(backgroundColor, Color.white, 0.5f) * 0.6f;
            CreateCamera(backgroundColor);
            CreateSunLight();
            new GameObject("Web Message Echo").AddComponent<WebMessageEchoBehaviour>();
            populate();
            EditorSceneManager.SaveScene(scene, ScenePath(sceneName));
        }

        /// <summary>Scene01: a sand floor and a 15 × 15 grid of teal pillars that all share the cube mesh.</summary>
        private static void PopulateScene01()
        {
            CreateFloor(SaveMaterial("Scene01_Floor", new Color(0.86f, 0.78f, 0.60f)), 4f);
            Material pillarMaterial = SaveMaterial("Scene01_Pillar", new Color(0.10f, 0.62f, 0.62f));
            float gridOffset = (PillarGridSize - 1) * PillarSpacing * 0.5f;
            var pillarsRoot = new GameObject("Pillars").transform;
            for (int row = 0; row < PillarGridSize; row++)
            {
                for (int column = 0; column < PillarGridSize; column++)
                {
                    float height = 0.5f + Mathf.PerlinNoise(row * 0.3f, column * 0.3f) * 2.5f;
                    var position = new Vector3(column * PillarSpacing - gridOffset, height * 0.5f, row * PillarSpacing - gridOffset);
                    CreateShape(PrimitiveType.Cube, $"Pillar_{row:00}_{column:00}", position, new Vector3(0.8f, height, 0.8f), pillarMaterial, pillarsRoot);
                }
            }
        }

        /// <summary>Scene02: a magenta floor under a dark sky and a ring of orange spheres around a tall centre post.</summary>
        private static void PopulateScene02()
        {
            CreateFloor(SaveMaterial("Scene02_Floor", new Color(0.55f, 0.12f, 0.45f)), 3f);
            Material sphereMaterial = SaveMaterial("Scene02_Sphere", new Color(1.00f, 0.55f, 0.10f));
            var ringRoot = new GameObject("Ring").transform;
            for (int i = 0; i < RingSphereCount; i++)
            {
                float angle = i * Mathf.PI * 2f / RingSphereCount;
                var position = new Vector3(Mathf.Cos(angle) * RingRadius, 1f, Mathf.Sin(angle) * RingRadius);
                CreateShape(PrimitiveType.Sphere, $"Sphere_{i:00}", position, Vector3.one * 1.6f, sphereMaterial, ringRoot);
            }
            CreateShape(PrimitiveType.Cylinder, "Centre Post", new Vector3(0f, 3f, 0f), new Vector3(1.5f, 3f, 1.5f), sphereMaterial, ringRoot);
        }

        /// <summary>Scene03: a green floor under an orange sky and a rising spiral of blue cylinders.</summary>
        private static void PopulateScene03()
        {
            CreateFloor(SaveMaterial("Scene03_Floor", new Color(0.20f, 0.50f, 0.22f)), 3f);
            Material cylinderMaterial = SaveMaterial("Scene03_Cylinder", new Color(0.15f, 0.30f, 0.90f));
            var spiralRoot = new GameObject("Spiral").transform;
            for (int i = 0; i < SpiralCylinderCount; i++)
            {
                float angle = i * 0.45f;
                float radius = 1.5f + i * 0.22f;
                float height = 0.4f + i * 0.08f;
                var position = new Vector3(Mathf.Cos(angle) * radius, height * 0.5f, Mathf.Sin(angle) * radius);
                CreateShape(PrimitiveType.Cylinder, $"Cylinder_{i:00}", position, new Vector3(0.7f, height * 0.5f, 0.7f), cylinderMaterial, spiralRoot);
            }
        }

        /// <summary>Adds the main camera, looking down at the scene's centre.</summary>
        /// <param name="backgroundColor">The solid background colour.</param>
        private static void CreateCamera(Color backgroundColor)
        {
            var cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = backgroundColor;
            camera.fieldOfView = 55f;
            cameraObject.transform.position = new Vector3(0f, 14f, -20f);
            cameraObject.transform.LookAt(new Vector3(0f, 0.5f, 0f));
            cameraObject.AddComponent<AudioListener>();
        }

        /// <summary>Adds a directional light with soft shadows.</summary>
        private static void CreateSunLight()
        {
            var lightObject = new GameObject("Sun");
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            light.shadows = LightShadows.Soft;
            lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        }

        /// <summary>Adds the floor plane.</summary>
        /// <param name="material">The floor material.</param>
        /// <param name="scale">Plane scale; a plane is 10 m across at scale 1.</param>
        private static void CreateFloor(Material material, float scale)
        {
            CreateShape(PrimitiveType.Plane, "Floor", Vector3.zero, Vector3.one * scale, material, null);
        }

        /// <summary>Adds one primitive with a material.</summary>
        /// <param name="primitive">The primitive shape; every instance of a shape shares its mesh.</param>
        /// <param name="objectName">The GameObject name.</param>
        /// <param name="position">World position, in meters.</param>
        /// <param name="scale">Local scale.</param>
        /// <param name="material">The material.</param>
        /// <param name="parent">The parent transform, or null for the scene root.</param>
        private static void CreateShape(PrimitiveType primitive, string objectName, Vector3 position, Vector3 scale, Material material, Transform parent)
        {
            GameObject shape = GameObject.CreatePrimitive(primitive);
            shape.name = objectName;
            shape.transform.SetParent(parent, false);
            shape.transform.position = position;
            shape.transform.localScale = scale;
            shape.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        /// <summary>Creates or overwrites a URP Lit material asset.</summary>
        /// <param name="materialName">The asset name.</param>
        /// <param name="baseColor">The base colour.</param>
        /// <returns>The saved material.</returns>
        private static Material SaveMaterial(string materialName, Color baseColor)
        {
            string materialPath = $"{MaterialsFolder}/{materialName}.mat";
            var material = new Material(Shader.Find(LitShaderName)) { name = materialName };
            material.SetColor("_BaseColor", baseColor);
            AssetDatabase.DeleteAsset(materialPath);
            AssetDatabase.CreateAsset(material, materialPath);
            return material;
        }

        /// <summary>Sets the build's scene list to the three test scenes, in order.</summary>
        private static void SetBuildSceneList()
        {
            var buildScenes = new EditorBuildSettingsScene[SceneNames.Length];
            for (int i = 0; i < SceneNames.Length; i++)
            {
                buildScenes[i] = new EditorBuildSettingsScene(ScenePath(SceneNames[i]), true);
            }
            EditorBuildSettings.scenes = buildScenes;
        }

        /// <summary>Renders one camera into an off-screen target and saves it as a PNG.</summary>
        /// <param name="camera">The camera.</param>
        /// <param name="outputPath">The PNG path.</param>
        private static void RenderCameraToPng(Camera camera, string outputPath)
        {
            var renderTarget = new RenderTexture(SnapshotWidth, SnapshotHeight, SnapshotDepthBits, RenderTextureFormat.ARGB32);
            var image = new Texture2D(SnapshotWidth, SnapshotHeight, TextureFormat.RGB24, false);
            RenderTexture previousActive = RenderTexture.active;
            try
            {
                camera.targetTexture = renderTarget;
                // The first batch-mode render can draw with material state from before the scene opened; render twice.
                camera.Render();
                camera.Render();
                RenderTexture.active = renderTarget;
                image.ReadPixels(new Rect(0, 0, SnapshotWidth, SnapshotHeight), 0, 0);
                image.Apply();
                File.WriteAllBytes(outputPath, image.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previousActive;
                UnityEngine.Object.DestroyImmediate(image);
                UnityEngine.Object.DestroyImmediate(renderTarget);
            }
        }

        /// <summary>The asset path of a test scene.</summary>
        /// <param name="sceneName">The scene name.</param>
        /// <returns>The path, for example <c>Assets/Scenes/Scene01.unity</c>.</returns>
        private static string ScenePath(string sceneName) => $"{ScenesFolder}/{sceneName}.unity";

        /// <summary>Reads the value after a command-line flag.</summary>
        /// <param name="flag">The flag, for example <c>-snapshotFolder</c>.</param>
        /// <returns>The value, or null when the flag is absent.</returns>
        private static string ReadArgument(string flag)
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int flagIndex = Array.IndexOf(arguments, flag);
            return flagIndex >= 0 && flagIndex + 1 < arguments.Length ? arguments[flagIndex + 1] : null;
        }
    }
}
