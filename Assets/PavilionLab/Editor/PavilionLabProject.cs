using System;
using System.IO;
using System.Linq;
using RobotModule;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PavilionLab.Editor
{
    public static class PavilionLabProject
    {
        private const string Prepared = "Assets/SceneCandidates/Prepared/ExhibitionPavilion.unity";
        private const string DemoScene = "Assets/PavilionLab/PavilionDemo.unity";
        private const string RobotPrefab = "Assets/Lite3RobotModule/Runtime/Prefabs/Lite3SimulatedKinematics.prefab";
        private const string TrailMaterial = "Assets/PavilionLab/Trajectory.mat";

        [MenuItem("Pavilion Lab/Open Demo")]
        public static void OpenDemo()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                Prepare();
        }

        public static void Prepare()
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(DemoScene))
            {
                EditorSceneManager.OpenScene(DemoScene);
                return;
            }
            if (LayerMask.NameToLayer("IKGround") != 6 || LayerMask.NameToLayer("Robot") != 7)
                throw new InvalidDataException("Lite3 requires IKGround at layer 6 and Robot at layer 7.");
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(Prepared))
                throw new FileNotFoundException("Import the local pavilion assets first. See README.md.", Prepared);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RobotPrefab);
            if (!prefab) throw new FileNotFoundException("Import the local Lite3 module first. See README.md.", RobotPrefab);
            var scene = EditorSceneManager.OpenScene(Prepared);
            if (scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                .Any(node => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject) != 0))
                throw new InvalidDataException("The prepared pavilion has a missing script.");
            Physics.SyncTransforms();
            Vector3 spawn = new Vector3(47f, 0.88f, 1f);
            if (!Physics.Raycast(spawn, Vector3.down, out var support, 0.55f, 1 << 6) || Mathf.Abs(support.point.y - 0.4f) > 0.01f)
                throw new InvalidDataException("Missing prepared pavilion floor at the starting pose.");

            var host = new GameObject("Pavilion Lab");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            instance.name = "Lite3 · manual robot";
            instance.transform.SetPositionAndRotation(spawn, Quaternion.Euler(0, 90, 0));
            var robot = instance.GetComponent<RobotDogController>();
            var robotSettings = new SerializedObject(robot);
            robotSettings.FindProperty("startStanding").boolValue = true;
            robotSettings.ApplyModifiedPropertiesWithoutUndo();

            var animator = instance.GetComponentInChildren<Animator>(true);
            var feet = instance.transform.Find("FootTargets");
            if (!animator || !feet) throw new InvalidDataException("Lite3 IK hierarchy is missing.");
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
            feet.SetParent(animator.transform, true);
            var drive = instance.GetComponent<DynamicRobotMovement>();
            drive.forwardSpeed = 0.95f;
            drive.rightSpeed = 0.50f;
            drive.moveInputFallRate = 14f;
            var suite = instance.GetComponent<RobotSensorSuite>();
            suite.rgbEnabled = suite.depthEnabled = suite.lidarEnabled = suite.imuEnabled = false;
            suite.enabled = false;
            robot.EnsureOnboardCamera().enabled = false;

            var view = new GameObject("Pavilion chase view").AddComponent<Camera>();
            view.transform.SetParent(host.transform, false);
            view.gameObject.tag = "MainCamera";
            view.gameObject.AddComponent<AudioListener>();
            view.fieldOfView = 55;
            view.nearClipPlane = 0.05f;
            view.farClipPlane = 120;
            view.transform.SetPositionAndRotation(spawn + new Vector3(-3.1f, 2f, -0.75f), Quaternion.LookRotation(new Vector3(4.45f, -1.78f, 0.75f)));

            var material = AssetDatabase.LoadAssetAtPath<Material>(TrailMaterial);
            if (!material)
            {
                material = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(material, TrailMaterial);
            }
            var lab = new SerializedObject(host.AddComponent<PavilionDemo>());
            lab.FindProperty("robot").objectReferenceValue = robot;
            lab.FindProperty("followCamera").objectReferenceValue = view;
            lab.FindProperty("sensorShader").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Shader>("Assets/PavilionLab/Resources/GallerySensorDepth.shader");
            lab.FindProperty("trailMaterial").objectReferenceValue = material;
            lab.ApplyModifiedPropertiesWithoutUndo();

            if (!EditorSceneManager.SaveScene(scene, DemoScene)) throw new IOException(DemoScene);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(DemoScene, true) };
            PlayerSettings.productName = "Pavilion Lab";
            PlayerSettings.companyName = "PavilionLab";
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Standalone, "org.pavilionlab.lite3");
            PlayerSettings.defaultScreenWidth = 1440;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.runInBackground = true;
            AssetDatabase.SaveAssets();
            Debug.Log("[Pavilion Lab] Prepared " + DemoScene);
        }

        public static void BuildWindows()
        {
            Prepare();
            string output = Environment.GetEnvironmentVariable("PAVILION_BUILD_OUTPUT");
            if (string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException("Set PAVILION_BUILD_OUTPUT to a Windows player output directory.");
            Directory.CreateDirectory(output);
            // The player can start the optional local model sidecar from StreamingAssets.
            // Model weights stay in the project's Models folder and are never baked into the player.
            string serviceSource = Path.Combine(Directory.GetCurrentDirectory(), "Tools", "SemanticService", "serve.py");
            if (File.Exists(serviceSource))
            {
                string streaming = Path.Combine(Application.dataPath, "StreamingAssets", "SemanticService");
                Directory.CreateDirectory(streaming);
                File.Copy(serviceSource, Path.Combine(streaming, "serve.py"), true);
                AssetDatabase.Refresh();
            }
            var report = BuildPipeline.BuildPlayer(new[] { DemoScene }, Path.Combine(output, "PavilionLab.exe"),
                BuildTarget.StandaloneWindows64, BuildOptions.CompressWithLz4);
            Debug.Log($"[Pavilion Lab] Windows build {report.summary.result}, {report.summary.totalSize} bytes");
            if (report.summary.result != BuildResult.Succeeded) throw new IOException("Windows player build failed.");
        }

    }
}
