using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>Déplacement du joueur au clavier avec un CharacterController.</summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerController : MonoBehaviour
    {
        [Tooltip("Vitesse de déplacement, en mètres par seconde.")]
        [SerializeField, Min(0f)] private float moveSpeed = 6f;

        [Tooltip("Vitesse de rotation vers la direction de déplacement, en degrés par seconde.")]
        [SerializeField, Min(0f)] private float turnSpeed = 720f;

        [Tooltip("Gravité appliquée au joueur, en m/s².")]
        [SerializeField, Min(0f)] private float gravity = 20f;

        private CharacterController _controller;
        private float _verticalSpeed;

        public float MoveSpeed
        {
            get => moveSpeed;
            set => moveSpeed = Mathf.Max(0f, value);
        }

        /// <summary>Direction horizontale vers laquelle le joueur est tourné (normalisée).</summary>
        public Vector3 FacingDirection => Flatten(transform.forward);

        /// <summary>Permet à une capacité (dash, recul…) de suspendre le déplacement au clavier.</summary>
        public bool InputLocked { get; set; }

        public CharacterController Controller => _controller;

        private void Awake()
        {
            _controller = GetComponent<CharacterController>();
        }

        private void Update()
        {
            var input = InputLocked ? Vector2.zero : DemoInput.Move();
            var velocity = ComputeVelocity(input, moveSpeed);
            if (velocity.sqrMagnitude > 0.0001f)
            {
                var target = Quaternion.LookRotation(velocity.normalized, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, target, turnSpeed * Time.deltaTime);
            }

            if (_controller.isGrounded && _verticalSpeed < 0f) _verticalSpeed = -1f;
            else _verticalSpeed -= gravity * Time.deltaTime;

            velocity.y = _verticalSpeed;
            _controller.Move(velocity * Time.deltaTime);
        }

        /// <summary>Vitesse horizontale (m/s) pour une entrée clavier ; la diagonale n'est pas plus rapide.</summary>
        public static Vector3 ComputeVelocity(Vector2 input, float speed)
        {
            var direction = new Vector3(input.x, 0f, input.y);
            if (direction.sqrMagnitude > 1f) direction.Normalize();
            return direction * speed;
        }

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward;
        }
    }
}
