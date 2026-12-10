using UnityEditor;
using UnityEngine;

namespace WorkshopDemo.EditorTools.Workshop
{
    /// <summary>
    /// Ajoute PlayerDash au prefab du joueur. Idempotent : une seconde exécution ne modifie rien.
    /// La scène utilise une instance du prefab : elle hérite du composant sans être réécrite (GUID et références conservés).
    /// Mode batch : -executeMethod WorkshopDemo.EditorTools.Workshop.DashSetup.Apply
    /// </summary>
    public static class DashSetup
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/Player.prefab";

        [MenuItem("Workshop Demo/Configurer le dash du joueur")]
        public static void Apply()
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath) == null)
                throw new System.InvalidOperationException($"Prefab introuvable : {PlayerPrefabPath}. Générez d'abord la scène de démo.");

            var root = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
            try
            {
                if (root.GetComponent<PlayerDash>() != null)
                {
                    Debug.Log("[Workshop] PlayerDash est déjà présent sur le prefab Player : aucune modification.");
                    return;
                }
                root.AddComponent<PlayerDash>();
                PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
                Debug.Log("[Workshop] PlayerDash ajouté au prefab Player (cooldown réglable dans l'Inspector).");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
            AssetDatabase.SaveAssets();
        }
    }
}
