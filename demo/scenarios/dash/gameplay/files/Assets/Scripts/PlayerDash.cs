using System;
using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>
    /// Dash du joueur : déplacement rapide sur une courte distance, limité par un délai réglable dans l'Inspector.
    /// Utilise DemoInput (Maj) et le CharacterController de PlayerController.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public sealed class PlayerDash : MonoBehaviour
    {
        [Header("Dash")]
        [Tooltip("Délai minimal entre deux dashs, en secondes. Modifiable en Play mode.")]
        [SerializeField, Min(0f)] private float cooldown = 1f;

        [Tooltip("Distance parcourue pendant un dash, en mètres.")]
        [SerializeField, Min(0f)] private float distance = 5f;

        [Tooltip("Durée du dash, en secondes.")]
        [SerializeField, Min(0.01f)] private float duration = 0.15f;

        [Tooltip("Affiche l'état du dash à l'écran.")]
        [SerializeField] private bool showHud = true;

        private PlayerController _player;
        private DashCooldown _cooldown;
        private float _dashTimeLeft;
        private Vector3 _dashDirection;

        /// <summary>Déclenché au début de chaque dash.</summary>
        public event Action Dashed;

        public float Cooldown
        {
            get => cooldown;
            set => cooldown = Mathf.Max(0f, value);
        }

        public bool IsDashing => _dashTimeLeft > 0f;

        public float CooldownRemaining => _cooldown != null ? _cooldown.Remaining(Time.time) : 0f;

        private void Awake()
        {
            _player = GetComponent<PlayerController>();
            _cooldown = new DashCooldown(cooldown);
        }

        private void Update()
        {
            // Une valeur changée dans l'Inspector s'applique au dash suivant.
            _cooldown.Duration = cooldown;

            if (!IsDashing && DemoInput.DashPressed()) TryDash();
            if (!IsDashing) return;

            var step = Mathf.Min(Time.deltaTime, _dashTimeLeft);
            _player.Controller.Move(_dashDirection * (distance / duration * step));
            _dashTimeLeft -= step;
            if (_dashTimeLeft <= 0f) EndDash();
        }

        /// <summary>Lance un dash si le délai est écoulé. Retourne false sinon.</summary>
        public bool TryDash()
        {
            if (IsDashing || !_cooldown.TryConsume(Time.time)) return false;
            var input = DemoInput.Move();
            _dashDirection = input.sqrMagnitude > 0.01f
                ? new Vector3(input.x, 0f, input.y).normalized
                : _player.FacingDirection;
            _dashTimeLeft = duration;
            _player.InputLocked = true;
            Dashed?.Invoke();
            return true;
        }

        private void EndDash()
        {
            _dashTimeLeft = 0f;
            if (_player != null) _player.InputLocked = false;
        }

        private void OnDisable()
        {
            EndDash();
        }

        private void OnGUI()
        {
            if (!showHud) return;
            var remaining = CooldownRemaining;
            var text = remaining > 0f ? $"Dash : recharge {remaining:0.0} s" : "Dash : prêt (Maj)";
            GUI.Label(new Rect(12f, 36f, 480f, 24f), text);
        }
    }
}
