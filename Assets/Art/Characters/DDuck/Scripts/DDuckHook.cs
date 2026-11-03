using UnityEngine;
using CodeZero.NativeLevel;

namespace CodeZero.DDuck
{
    [RequireComponent(typeof(CircleCollider2D))]
    public sealed class DDuckHook : MonoBehaviour
    {
        [SerializeField] NativeLever lever;

        public Vector2 Anchor => transform.position;

        public void ConfigureLever(NativeLever target) => lever = target;

        void OnTriggerStay2D(Collider2D other)
        {
            var player = other.GetComponentInParent<DDuckController>();
            if (!player || (lever && player.Body.linearVelocityY <= 0)) return;
            if (player.TryGrabHook(this) && lever) lever.Activate();
        }
    }
}
