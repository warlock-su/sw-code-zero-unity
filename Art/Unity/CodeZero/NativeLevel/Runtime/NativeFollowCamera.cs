using UnityEngine;

namespace CodeZero.NativeLevel
{
    /// <summary>
    /// Native 2D follow camera for the orthographic level view: smooth horizontal and
    /// vertical tracking of the target, clamped so the visible view never leaves the
    /// authored world bounds. Depth is left exactly as authored, so zoom or pixel-perfect
    /// Z placement stays with the scene.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class NativeFollowCamera : MonoBehaviour
    {
        [SerializeField, Tooltip("Actor the camera follows. Unassigned leaves the camera still.")]
        private Transform m_Target;

        [SerializeField, Tooltip("Camera view stays inside this box. A zero-size axis is unbounded; an all-zero box disables clamping.")]
        private Bounds m_WorldBounds;

        [SerializeField, Tooltip("Tracking time in seconds. 0 follows without lag.")]
        private float m_SmoothTime = 0.12f;

        private Camera m_Camera;
        private Vector3 m_Velocity;

        public Transform Target
        {
            get => m_Target;
            set
            {
                m_Target = value;
                m_Velocity = Vector3.zero;
            }
        }

        public Bounds WorldBounds
        {
            get => m_WorldBounds;
            set => m_WorldBounds = value;
        }

        public float SmoothTime
        {
            get => m_SmoothTime;
            set => m_SmoothTime = Mathf.Max(0f, value);
        }

        /// <summary>Moves the camera onto the target without smoothing, for respawn and deterministic checks.</summary>
        public void SnapToTarget()
        {
            m_Velocity = Vector3.zero;
            if (m_Target == null) return;

            Vector3 position = transform.position;
            position.x = m_Target.position.x;
            position.y = m_Target.position.y;
            transform.position = ClampToBounds(position);
        }

        private void Awake()
        {
            EnsureCamera();
        }

        private void LateUpdate()
        {
            if (m_Target == null || m_Camera == null) return;

            Vector3 position = transform.position;
            Vector3 goal = new Vector3(m_Target.position.x, m_Target.position.y, position.z);
            Vector3 followed = Vector3.SmoothDamp(position, goal, ref m_Velocity, Mathf.Max(0f, m_SmoothTime));
            transform.position = ClampToBounds(followed);
        }

        private Vector3 ClampToBounds(Vector3 position)
        {
            EnsureCamera();
            if (m_Camera == null) return position;

            Vector3 size = m_WorldBounds.size;
            if (size.x <= 0f && size.y <= 0f) return position;

            float viewHalfHeight = m_Camera.orthographicSize;
            float viewHalfWidth = viewHalfHeight * m_Camera.aspect;

            position.x = ClampAxis(position.x, m_WorldBounds.min.x, m_WorldBounds.max.x, viewHalfWidth, m_WorldBounds.center.x);
            position.y = ClampAxis(position.y, m_WorldBounds.min.y, m_WorldBounds.max.y, viewHalfHeight, m_WorldBounds.center.y);
            return position;
        }

        private static float ClampAxis(float value, float min, float max, float viewHalfExtent, float center)
        {
            float span = max - min;
            if (span <= 0f) return value;
            if (span <= viewHalfExtent * 2f) return center;
            return Mathf.Clamp(value, min + viewHalfExtent, max - viewHalfExtent);
        }

        private void EnsureCamera()
        {
            if (m_Camera == null) m_Camera = GetComponent<Camera>();
        }
    }
}
