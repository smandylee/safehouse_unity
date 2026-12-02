using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Safehouse.Editor
{
    /// <summary>
    /// The Windows release: Builds/Safehouse-VERSION, ready to zip. icon_cache (the downloaded item and trader
    /// pictures, someone else's art) goes beside the exe, for playing with friends: never publish a build that has it.
    /// CLI: Unity.exe -batchmode -projectPath ... -executeMethod Safehouse.Editor.ReleaseBuild.Build
    /// </summary>
    public static class ReleaseBuild
    {
        public const string TitleScene = "Assets/_Project/Scenes/Title.unity";
        public const string Scene = "Assets/_Project/Scenes/Gear.unity";

        public static EditorBuildSettingsScene[] Scenes =>
            new[] { new EditorBuildSettingsScene(TitleScene, true), new EditorBuildSettingsScene(Scene, true) };

        [MenuItem("Safehouse/Build Windows Release")]
        public static void Build()
        {
            var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds", "Safehouse-" + PlayerSettings.bundleVersion));
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { TitleScene, Scene },
                locationPathName = Path.Combine(folder, "Safehouse.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.StrictMode | BuildOptions.CompressWithLz4HC,
            });
            var ok = report.summary.result == BuildResult.Succeeded;
            Debug.Log($"ReleaseBuild: {report.summary.result}, {report.summary.totalErrors} errors, {folder}");
            if (ok)
            {
                var icons = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "icon_cache"));
                if (Directory.Exists(icons))
                {
                    FileUtil.CopyFileOrDirectory(icons, Path.Combine(folder, "icon_cache"));
                }

                File.WriteAllText(Path.Combine(folder, "README.txt"), string.Join(Environment.NewLine,
                    "SAFEHOUSE " + PlayerSettings.bundleVersion, "",
                    "Run Safehouse.exe. Windows 10 or 11, 64-bit.", "",
                    "First time: create an account (you need an invite code), then make your first character.",
                    "After that CONTINUE signs you in. If the server is down you can still play offline.",
                    "Press ? or F1 for help.",
                    "Saves: SETTINGS > OPEN FOLDER. Copy that folder to back them up.", ""));
            }

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(ok ? 0 : 1);
            }
        }

        /// <summary>Sets what a release needs in the project settings. Run once; the project keeps it.</summary>
        public static void Configure()
        {
            PlayerSettings.companyName = "Safehouse";
            PlayerSettings.bundleVersion = "1.2.0";
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
            PlayerSettings.SplashScreen.show = false;
            EditorBuildSettings.scenes = Scenes;
            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/_Project/UI/AppIcon.png");
            PlayerSettings.SetIcons(UnityEditor.Build.NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
            AssetDatabase.SaveAssets();
            Debug.Log("ReleaseBuild: configured, icon " + (icon != null));
            if (Application.isBatchMode)
            {
                EditorApplication.Exit(icon != null ? 0 : 1);
            }
        }
    }
}
