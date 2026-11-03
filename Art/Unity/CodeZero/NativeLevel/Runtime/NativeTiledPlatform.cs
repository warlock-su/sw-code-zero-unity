using UnityEngine;

namespace CodeZero.NativeLevel
{
    /// <summary>
    /// Reusable one-sprite Physics2D platform: a tile-mode SpriteRenderer sized in
    /// world units, matched by a BoxCollider2D and an optional PlatformEffector2D.
    /// transform.localScale is authored by the scene and is never rewritten here, so
    /// the tile keeps its texture scale while size controls the covered span.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    [RequireComponent(typeof(BoxCollider2D))]
    [RequireComponent(typeof(PlatformEffector2D))]
    public sealed class NativeTiledPlatform : MonoBehaviour
    {
        private const float MinExtent = 0.0001f;
        private const float OneWaySurfaceArc = 170f;

        [Tooltip("Platform length in world units along local X.")]
        [SerializeField] private float m_Length = 2f;

        [Tooltip("Platform thickness in world units along local Y.")]
        [SerializeField] private float m_Thickness = 0.5f;

        [Tooltip("One-way: solid from above, passable from below and the sides.")]
        [SerializeField] private bool m_OneWay = true;

        [Tooltip("A hidden platform stops rendering and stops colliding.")]
        [SerializeField] private bool m_Visible = true;
        [SerializeField] private bool m_GrabFromBelow;

        public bool GrabFromBelow
        {
            get => m_GrabFromBelow;
            set => m_GrabFromBelow = value;
        }

        private SpriteRenderer m_Renderer;
        private BoxCollider2D m_Collider;
        private PlatformEffector2D m_Effector;

        public float Length
        {
            get => m_Length;
            set
            {
                m_Length = value;
                Refresh();
            }
        }

        public float Thickness
        {
            get => m_Thickness;
            set
            {
                m_Thickness = value;
                Refresh();
            }
        }

        public bool OneWay
        {
            get => m_OneWay;
            set
            {
                m_OneWay = value;
                Refresh();
            }
        }

        public bool Visible
        {
            get => m_Visible;
            set => SetVisible(value);
        }

        public void SetVisible(bool visible)
        {
            m_Visible = visible;
            Refresh();
        }

        /// <summary>Applies the authored size, collider and effector state; idempotent.</summary>
        public void Refresh()
        {
            EnsureComponents();

            m_Renderer.drawMode = SpriteDrawMode.Tiled;
            m_Renderer.tileMode = SpriteTileMode.Continuous;
            m_Renderer.size = new Vector2(Mathf.Max(m_Length, MinExtent), Mathf.Max(m_Thickness, MinExtent));

            m_Collider.size = m_Renderer.size;
            m_Collider.offset = Vector2.zero;
            m_Collider.usedByEffector = m_OneWay;

            m_Effector.useOneWay = m_OneWay;
            m_Effector.surfaceArc = OneWaySurfaceArc;
            m_Effector.useSideFriction = false;
            m_Effector.useSideBounce = false;

            m_Renderer.enabled = m_Visible;
            m_Collider.enabled = m_Visible;
        }

        private void Start()
        {
            Refresh();
        }

        private void OnValidate()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= RefreshAfterValidation;
            UnityEditor.EditorApplication.delayCall += RefreshAfterValidation;
#endif
        }

#if UNITY_EDITOR
        private void RefreshAfterValidation() { if (this != null) Refresh(); }
#endif

        private void EnsureComponents()
        {
            if (m_Renderer == null) m_Renderer = GetComponent<SpriteRenderer>();
            if (m_Collider == null) m_Collider = GetComponent<BoxCollider2D>();
            if (m_Effector == null) m_Effector = GetComponent<PlatformEffector2D>();
        }
    }
}
