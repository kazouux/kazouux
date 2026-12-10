using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace WorkshopDemo.EditorTools
{
    /// <summary>
    /// Génère (ou répare) la scène de démonstration et le prefab du joueur.
    /// Idempotent : relancer ne crée pas de doublons et conserve les GUID existants.
    /// Mode batch : Unity.exe -batchmode -nographics -quit -projectPath &lt;projet&gt; -executeMethod WorkshopDemo.EditorTools.DemoSceneBuilder.Build
    /// </summary>
    public static class DemoSceneBuilder
    {
        public const string ScenePath = "Assets/Scenes/Demo.unity";
        public const string PlayerPrefabPath = "Assets/Prefabs/Player.prefab";

        [MenuItem("Workshop Demo/Générer ou réparer la scène de démo")]
        public static void Build()
        {
            EnsureLegacyInputEnabled();
            EnsureFolder("Assets", "Prefabs");
            EnsureFolder("Assets", "Scenes");
            EnsureFolder("Assets", "Materials");

            var groundMat = EnsureMaterial("Assets/Materials/Ground.mat", new Color(0.36f, 0.46f, 0.36f));
            var playerMat = EnsureMaterial("Assets/Materials/Player.mat", new Color(0.20f, 0.50f, 0.90f));
            var markerMat = EnsureMaterial("Assets/Materials/Marker.mat", new Color(0.90f, 0.60f, 0.20f));
            var prefab = EnsurePlayerPrefab(playerMat);

            var scene = File.Exists(ScenePath)
                ? EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single)
                : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var ground = FindOrCreatePrimitive("Ground", PrimitiveType.Plane);
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(4f, 1f, 4f);
            ground.GetComponent<Renderer>().sharedMaterial = groundMat;

            var markers = new[] { new Vector3(6f, 0.5f, 6f), new Vector3(-6f, 0.5f, 6f), new Vector3(6f, 0.5f, -6f), new Vector3(-6f, 0.5f, -6f) };
            for (var i = 0; i < markers.Length; i++)
            {
                var marker = FindOrCreatePrimitive($"Repere {i + 1}", PrimitiveType.Cube);
                marker.transform.position = markers[i];
                marker.GetComponent<Renderer>().sharedMaterial = markerMat;
            }

            var player = Object.FindObjectsByType<PlayerController>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Select(p => p.gameObject).FirstOrDefault();
            if (player == null)
            {
                player = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                player.name = "Player";
                player.transform.position = new Vector3(0f, 1.1f, 0f);
            }

            var camera = Camera.main;
            if (camera == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                camera = go.AddComponent<Camera>();
            }
            camera.transform.position = player.transform.position + new Vector3(0f, 12f, -9f);
            camera.transform.LookAt(player.transform.position);
            var follow = camera.GetComponent<CameraFollow>();
            if (follow == null) follow = camera.gameObject.AddComponent<CameraFollow>();
            if (follow.Target != player.transform)
            {
                follow.Target = player.transform;
                EditorUtility.SetDirty(follow);
            }

            if (Object.FindObjectsByType<DemoHud>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == 0)
                new GameObject("HUD").AddComponent<DemoHud>();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddSceneToBuildSettings(ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("[WorkshopDemo] Scène de démo prête : " + ScenePath);
        }

        private static GameObject EnsurePlayerPrefab(Material material)
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            if (existing != null) return existing;

            var player = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            player.name = "Player";
            Object.DestroyImmediate(player.GetComponent<CapsuleCollider>());
            var controller = player.AddComponent<CharacterController>();
            controller.height = 2f;
            controller.radius = 0.5f;
            controller.center = Vector3.zero;
            player.AddComponent<PlayerController>();
            player.GetComponent<Renderer>().sharedMaterial = material;

            // Repère visuel indiquant la direction du joueur.
            var nose = GameObject.CreatePrimitive(PrimitiveType.Cube);
            nose.name = "Direction";
            Object.DestroyImmediate(nose.GetComponent<BoxCollider>());
            nose.transform.SetParent(player.transform, false);
            nose.transform.localPosition = new Vector3(0f, 0.5f, 0.55f);
            nose.transform.localScale = new Vector3(0.25f, 0.25f, 0.25f);

            var saved = PrefabUtility.SaveAsPrefabAsset(player, PlayerPrefabPath);
            Object.DestroyImmediate(player);
            return saved;
        }

        private static GameObject FindOrCreatePrimitive(string name, PrimitiveType type)
        {
            var existing = GameObject.Find(name);
            if (existing != null) return existing;
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            return go;
        }

        private static Material EnsureMaterial(string path, Color color)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            var shader = Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit");
            mat = new Material(shader) { color = color };
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        private static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder($"{parent}/{name}")) AssetDatabase.CreateFolder(parent, name);
        }

        private static void AddSceneToBuildSettings(string path)
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.Any(s => s.path == path)) return;
            scenes.Insert(0, new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        /// <summary>La démo utilise l'Input Manager : s'il est désactivé (Input System seul), passe en « Both ».</summary>
        private static void EnsureLegacyInputEnabled()
        {
            var settings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (settings == null || settings.Length == 0) return;
            var so = new SerializedObject(settings[0]);
            var prop = so.FindProperty("activeInputHandler");
            if (prop == null || prop.intValue != 1) return;
            prop.intValue = 2;
            so.ApplyModifiedPropertiesWithoutUndo();
            Debug.LogWarning("[WorkshopDemo] Active Input Handling réglé sur « Both ». Redémarrez Unity si l'éditeur est ouvert.");
        }
    }
}
