using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>
    /// Point d'entrée unique des contrôles du jeu (Input Manager).
    /// Ajoutez ici les nouvelles actions plutôt que d'appeler Input ailleurs dans le code.
    /// </summary>
    public static class DemoInput
    {
        /// <summary>Direction de déplacement : ZQSD, WASD ou flèches. Composantes dans [-1, 1].</summary>
        public static Vector2 Move()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            float x = 0f, y = 0f;
            if (AnyKey(KeyCode.D, KeyCode.RightArrow)) x += 1f;
            if (AnyKey(KeyCode.A, KeyCode.Q, KeyCode.LeftArrow)) x -= 1f;
            if (AnyKey(KeyCode.W, KeyCode.Z, KeyCode.UpArrow)) y += 1f;
            if (AnyKey(KeyCode.S, KeyCode.DownArrow)) y -= 1f;
            return new Vector2(x, y);
#else
            WarnMissingInputManager();
            return Vector2.zero;
#endif
        }

        /// <summary>Dash : Maj gauche ou Maj droite (appui, pas maintien).</summary>
        public static bool DashPressed()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            return AnyKeyDown(KeyCode.LeftShift, KeyCode.RightShift);
#else
            WarnMissingInputManager();
            return false;
#endif
        }

#if ENABLE_LEGACY_INPUT_MANAGER
        private static bool AnyKeyDown(params KeyCode[] keys)
        {
            foreach (var key in keys)
                if (Input.GetKeyDown(key)) return true;
            return false;
        }

        private static bool AnyKey(params KeyCode[] keys)
        {
            foreach (var key in keys)
                if (Input.GetKey(key)) return true;
            return false;
        }
#else
        private static bool _warned;

        private static void WarnMissingInputManager()
        {
            if (_warned) return;
            _warned = true;
            Debug.LogError("[WorkshopDemo] L'Input Manager est désactivé : Project Settings > Player > Active Input Handling = Both.");
        }
#endif
    }
}
