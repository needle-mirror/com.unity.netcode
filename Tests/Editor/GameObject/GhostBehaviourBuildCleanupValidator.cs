using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Unity.Netcode.Tests
{
    internal class GhostBehaviourBuildCleanupValidator : IPostprocessBuildWithReport
    {
        public int callbackOrder => int.MaxValue; // so it executes after the netcode package's own postprocess step to validate it.

        public void OnPostprocessBuild(BuildReport report)
        {
            if (!report.summary.options.HasFlag(BuildOptions.IncludeTestAssemblies))
                return;

            var folder = $"Assets/{Netcode.kTempBuildFolder}";
            var errors = new List<string>();
            if (AssetDatabase.IsValidFolder(folder))
                errors.Add($"'{folder}' is still in the AssetDatabase.");
            if (Directory.Exists(folder))
                errors.Add($"'{folder}' is still on disk.");
            if (File.Exists($"{folder}.meta"))
                errors.Add($"'{folder}.meta' is still on disk.");
            foreach (var asset in PlayerSettings.GetPreloadedAssets())
            {
                if (asset == null)
                    errors.Add("PlayerSettings preloaded assets contain a null entry. An asset was deleted before being removed from the list.");
                else if (asset is GhostBehaviourSortOrder)
                    errors.Add($"PlayerSettings preloaded assets still contain '{AssetDatabase.GetAssetPath(asset)}'.");
            }

            if (errors.Count > 0)
                throw new BuildFailedException($"{nameof(GhostBehaviourBuildProcessor)}.{nameof(GhostBehaviourBuildProcessor.OnPostprocessBuild)} didn't clean up after the build:\n- {string.Join("\n- ", errors)}");
        }
    }
}
