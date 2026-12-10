using UnityEngine;

namespace WorkshopDemo
{
    /// <summary>Caméra en vue plongeante qui suit une cible.</summary>
    public sealed class CameraFollow : MonoBehaviour
    {
        [Tooltip("Objet suivi par la caméra.")]
        [SerializeField] private Transform target;

        [Tooltip("Décalage de la caméra par rapport à la cible.")]
        [SerializeField] private Vector3 offset = new Vector3(0f, 12f, -9f);

        [Tooltip("Douceur du suivi (plus grand = plus réactif).")]
        [SerializeField, Min(0.1f)] private float sharpness = 10f;

        public Transform Target
        {
            get => target;
            set => target = value;
        }

        private void LateUpdate()
        {
            if (target == null) return;
            var desired = target.position + offset;
            var t = 1f - Mathf.Exp(-sharpness * Time.deltaTime);
            transform.position = Vector3.Lerp(transform.position, desired, t);
            transform.LookAt(target.position);
        }
    }
}
