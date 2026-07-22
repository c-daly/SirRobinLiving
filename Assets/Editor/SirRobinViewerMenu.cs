#if UNITY_EDITOR
using System.IO;
using SirRobin.Viewer;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SirRobin.Viewer.EditorTools
{
    public static class SirRobinViewerMenu
    {
        // The headless Python sim (torch) lives at /mnt/c/Users/cddal/SirRobin-Living and serves a live
        // frame stream over a localhost TCP socket; the RunViewer connects as a read-client (no file).
        // Unity does NOT launch the sim: System.Diagnostics.Process is fragile in the Editor (the "can't
        // find the dll" failure) and unnecessary -- run the sim yourself in WSL. WSL2 forwards localhost,
        // so Windows-Unity reaches the WSL sim on 127.0.0.1 with no bridge.
        const string StreamCommand =
            "cd /mnt/c/Users/cddal/SirRobin-Living && uv run python -m sirrobin.cli serve --fps 8";

        [MenuItem("SirRobin/Build Viewer Scene")]
        public static void BuildViewerScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("RunViewer");
            go.AddComponent<RunViewer>();

            const string dir = "Assets/Scenes";
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string path = dir + "/Viewer.unity";
            EditorSceneManager.SaveScene(scene, path);
            Debug.Log($"[SirRobin] Built viewer scene at {path}. Start the sim in WSL, then press Play.");
            EditorUtility.DisplayDialog(
                "SirRobin Viewer",
                "Viewer scene built at Assets/Scenes/Viewer.unity.\n\n" +
                "Start the live sim in a WSL terminal, then press Play:\n\n" + StreamCommand,
                "OK");
        }

        [MenuItem("SirRobin/Log Live-Sim Command")]
        public static void LogLiveSimCommand()
        {
            Debug.Log("[SirRobin] Run this in WSL to feed the live viewer:\n" + StreamCommand);
        }
    }
}
#endif
