using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>
    /// Délai de récupération du dash, indépendant de MonoBehaviour pour être testable en EditMode.
    /// Le délai démarre au moment du dash. Une nouvelle durée s'applique au dash suivant.
    /// </summary>
    public sealed class DashCooldown
    {
        private float _duration;
        private float _readyAt = float.NegativeInfinity;

        public DashCooldown(float duration)
        {
            Duration = duration;
        }

        /// <summary>Durée du délai, en secondes (jamais négative).</summary>
        public float Duration
        {
            get => _duration;
            set => _duration = Mathf.Max(0f, value);
        }

        public bool IsReady(float now) => now >= _readyAt;

        /// <summary>Temps restant avant le prochain dash possible, en secondes.</summary>
        public float Remaining(float now) => Mathf.Max(0f, _readyAt - now);

        /// <summary>Consomme le dash si le délai est écoulé. Retourne false sinon.</summary>
        public bool TryConsume(float now)
        {
            if (!IsReady(now)) return false;
            _readyAt = now + _duration;
            return true;
        }

        public void Reset()
        {
            _readyAt = float.NegativeInfinity;
        }
    }
}
