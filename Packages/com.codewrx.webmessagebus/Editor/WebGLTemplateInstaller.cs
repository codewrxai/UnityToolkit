using System.IO;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Codewrx.Messaging.Editor
{
    /// <summary>
    /// Copies the package's <c>CodewrxBridge</c> WebGL template into the project (<c>Assets/WebGLTemplates/</c>) and
    /// selects it in Player Settings. Run it from Tools ▸ Codewrx ▸ Install WebGL Template, or from the terminal:
    /// <c>unity run &lt;project&gt; -- -executeMethod Codewrx.Messaging.Editor.WebGLTemplateInstaller.Install</c>.
    /// </summary>
    public static class WebGLTemplateInstaller
    {
        /// <summary>The template's folder name, in the package and in the project.</summary>
        public const string TemplateName = "CodewrxBridge";

        /// <summary>The Player Settings value that selects a project template.</summary>
        public const string TemplateSetting = "PROJECT:" + TemplateName;

        /// <summary>Where Unity looks for project WebGL templates.</summary>
        private const string ProjectTemplatesFolder = "Assets/WebGLTemplates";

        /// <summary>The package folder holding the template; the trailing <c>~</c> keeps Unity from importing it.</summary>
        private const string PackageTemplatesFolder = "WebGLTemplates~";

        /// <summary>
        /// Copies the template into the project, replacing an older copy, and selects it for WebGL builds.
        /// </summary>
        [MenuItem("Tools/Codewrx/Install WebGL Template")]
        public static void Install()
        {
            string sourceFolder = FindPackageTemplateFolder();
            string destinationFolder = Path.Combine(ProjectTemplatesFolder, TemplateName);
            if (Directory.Exists(destinationFolder)) Directory.Delete(destinationFolder, true);
            CopyFolder(sourceFolder, destinationFolder);
            AssetDatabase.Refresh();
            PlayerSettings.WebGL.template = TemplateSetting;
            AssetDatabase.SaveAssets();
            Debug.Log($"[WebMessageBus] Installed the {TemplateName} WebGL template and selected it ({PlayerSettings.WebGL.template}).");
        }

        /// <summary>Finds the template folder inside the installed package.</summary>
        /// <returns>The absolute folder path.</returns>
        /// <exception cref="DirectoryNotFoundException">The package or its template is missing.</exception>
        private static string FindPackageTemplateFolder()
        {
            PackageInfo package = PackageInfo.FindForAssembly(typeof(WebGLTemplateInstaller).Assembly);
            if (package == null) throw new DirectoryNotFoundException("The com.codewrx.webmessagebus package could not be found.");
            string templateFolder = Path.Combine(package.resolvedPath, PackageTemplatesFolder, TemplateName);
            if (!Directory.Exists(templateFolder)) throw new DirectoryNotFoundException($"The WebGL template is missing: {templateFolder}");
            return templateFolder;
        }

        /// <summary>Copies a folder and everything in it, skipping Unity <c>.meta</c> files.</summary>
        /// <param name="sourceFolder">The folder to copy.</param>
        /// <param name="destinationFolder">Where to copy it; created when missing.</param>
        private static void CopyFolder(string sourceFolder, string destinationFolder)
        {
            Directory.CreateDirectory(destinationFolder);
            foreach (string filePath in Directory.GetFiles(sourceFolder))
            {
                if (filePath.EndsWith(".meta")) continue;
                File.Copy(filePath, Path.Combine(destinationFolder, Path.GetFileName(filePath)), true);
            }
            foreach (string folderPath in Directory.GetDirectories(sourceFolder))
            {
                CopyFolder(folderPath, Path.Combine(destinationFolder, Path.GetFileName(folderPath)));
            }
        }
    }
}
