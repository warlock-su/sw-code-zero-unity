using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CodeZero.NativeLevel
{
    /// <summary>
    /// Switch that permanently reveals the platforms assigned to it. Contact with the
    /// controllable actor only records that interaction is possible; activation needs an
    /// explicit key press, gamepad button or a direct Activate() call from the gameplay side.
    /// Deliberately free of any specific-actor dependency so it stays reusable.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CircleCollider2D))]
    public sealed class NativeLever : MonoBehaviour
    {
        private const float MinTriggerRadius = 0.0001f;

        [Tooltip("Platforms revealed when the lever is pulled. Empty entries are ignored.")]
        [SerializeField] private NativeTiledPlatform[] m_Targets;

        [Tooltip("Lever artwork. Left empty, the SpriteRenderer on or below this object is used.")]
        [SerializeField] private SpriteRenderer m_Visual;

        [SerializeField] private Sprite m_OffSprite;
        [SerializeField] private Sprite m_OnSprite;

        [Tooltip("Interaction detection radius in world units, on top of this object's scale.")]
        [SerializeField] private float m_TriggerRadius = 1f;

        [Tooltip("Layer of the controllable actor; the native Darkwing actor is layer 2.")]
        [SerializeField] private int m_ControllableLayer = 2;

        [Tooltip("Create this lever's own activation action. Turn off when gameplay drives Activate().")]
        [SerializeField] private bool m_UseBuiltinActivationInput = true;

        [Tooltip("Binding paths for the built-in action. Empty path disables that device.")]
        [SerializeField] private string m_KeyboardBinding = "<Keyboard>/e";

        [SerializeField] private string m_GamepadBinding = "<Gamepad>/buttonNorth";

        [Tooltip("Set through Activate() and ResetLever(); assigning it calls the matching method.")]
        [SerializeField] private bool m_Activated;

        private readonly List<Collider2D> m_ActorsInRange = new List<Collider2D>();

        private CircleCollider2D m_Trigger;
        private InputAction m_ActivationAction;

        public bool Activated
        {
            get => m_Activated;
            set
            {
                if (value) Activate();
                else ResetLever();
            }
        }

        public NativeTiledPlatform[] Targets
        {
            get => m_Targets;
            set
            {
                m_Targets = value;
                ApplyState();
            }
        }

        public bool IsActorInRange => FindActorInRange() != null;

        /// <summary>Assigns the revealed platforms and artwork, then puts the lever in its initial off state.</summary>
        public void Configure(NativeTiledPlatform[] targets, Sprite offSprite, Sprite onSprite)
        {
            m_Targets = targets;
            m_OffSprite = offSprite;
            m_OnSprite = onSprite;
            m_Activated = false;
            ApplyState();
        }

        /// <summary>Reveals the assigned platforms once and keeps them revealed; repeating it does nothing.</summary>
        public void Activate()
        {
            if (m_Activated) return;

            m_Activated = true;
            ApplyState();
        }

        /// <summary>Hides the assigned platforms again and shows the off artwork.</summary>
        public void ResetLever()
        {
            m_Activated = false;
            ApplyState();
        }

        /// <summary>
        /// Activates from an actor standing in the trigger. Use this when gameplay owns the
        /// button press and the built-in activation action is switched off.
        /// </summary>
        public void InteractIfInRange()
        {
            if (!m_Activated && FindActorInRange() != null) Activate();
        }

        private void Awake()
        {
            m_Activated = false;
            ApplyState();
        }

        private void OnValidate()
        {
            ApplyTrigger();
            ApplyArt();
        }

        private void OnEnable()
        {
            if (!m_UseBuiltinActivationInput) return;

            if (m_ActivationAction == null)
            {
                m_ActivationAction = new InputAction("NativeLeverActivate", InputActionType.Button);
                if (!string.IsNullOrEmpty(m_KeyboardBinding)) m_ActivationAction.AddBinding(m_KeyboardBinding);
                if (!string.IsNullOrEmpty(m_GamepadBinding)) m_ActivationAction.AddBinding(m_GamepadBinding);
                if (m_ActivationAction.bindings.Count == 0)
                {
                    m_ActivationAction.Dispose();
                    m_ActivationAction = null;
                    return;
                }

                m_ActivationAction.performed += OnActivationPerformed;
            }

            m_ActivationAction.Enable();
        }

        private void OnDisable()
        {
            if (m_ActivationAction != null) m_ActivationAction.Disable();
        }

        private void OnDestroy()
        {
            if (m_ActivationAction == null) return;

            m_ActivationAction.performed -= OnActivationPerformed;
            m_ActivationAction.Dispose();
            m_ActivationAction = null;
        }

        private void OnActivationPerformed(InputAction.CallbackContext context)
        {
            InteractIfInRange();
        }

        private void ApplyState()
        {
            ApplyTrigger();
            ApplyArt();

            if (m_Targets == null) return;

            for (int index = 0; index < m_Targets.Length; index++)
            {
                NativeTiledPlatform platform = m_Targets[index];
                if (!platform) continue;
                if (platform.TryGetComponent<NativePlatformDrop>(out var drop)) drop.SetDeployed(m_Activated);
                else platform.SetVisible(m_Activated);
            }
        }

        private void ApplyTrigger()
        {
            if (m_Trigger == null) m_Trigger = GetComponent<CircleCollider2D>();
            if (m_Trigger == null) return;

            m_Trigger.isTrigger = true;
            m_Trigger.radius = Mathf.Max(m_TriggerRadius, MinTriggerRadius);
        }

        private void ApplyArt()
        {
            if (m_Visual == null)
            {
                m_Visual = GetComponent<SpriteRenderer>() ?? GetComponentInChildren<SpriteRenderer>();
            }

            if (m_Visual == null) return;

            m_Visual.sprite = m_Activated ? m_OnSprite : m_OffSprite;
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (IsControllable(other) && !m_ActorsInRange.Contains(other)) m_ActorsInRange.Add(other);
        }

        private void OnTriggerExit2D(Collider2D other)
        {
            m_ActorsInRange.Remove(other);
        }

        private Collider2D FindActorInRange()
        {
            for (int index = m_ActorsInRange.Count - 1; index >= 0; index--)
            {
                Collider2D actor = m_ActorsInRange[index];
                if (actor == null || !actor.enabled || !IsControllable(actor))
                {
                    m_ActorsInRange.RemoveAt(index);
                    continue;
                }
            }

            return m_ActorsInRange.Count > 0 ? m_ActorsInRange[m_ActorsInRange.Count - 1] : null;
        }

        private bool IsControllable(Collider2D collider)
        {
            return collider != null
                && collider.attachedRigidbody != null
                && collider.gameObject.layer == m_ControllableLayer;
        }
    }
}
