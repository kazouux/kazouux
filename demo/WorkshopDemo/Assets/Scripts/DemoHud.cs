using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>Rappel des contrôles à l'écran (IMGUI, sans dépendance).</summary>
    public sealed class DemoHud : MonoBehaviour
    {
        [Tooltip("Texte affiché en haut à gauche.")]
        [SerializeField] private string help = "ZQSD / WASD / flèches : se déplacer";

        private void OnGUI()
        {
            GUI.Label(new Rect(12f, 12f, 480f, 24f), help);
        }
    }
}
