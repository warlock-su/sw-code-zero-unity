using UnityEngine;

namespace CodeZero.NativeLevel
{
    /// <summary>Presentation-only offset. Gameplay and collisions remain in world space.</summary>
    [DefaultExecutionOrder(100)]
    public sealed class NativeParallaxLayer : MonoBehaviour
    {
        [SerializeField] Transform cameraTransform;
        [SerializeField, Range(0,1)] float horizontalSpeed = .35f;
        [SerializeField, Range(0,1)] float verticalSpeed = .2f;
        [SerializeField] Vector2 maximumOffset;
        Vector3 initialPosition;
        Vector3 initialCameraPosition;

        public void Configure(Transform camera, float horizontal, float vertical, Vector2 limit = default)
        {
            cameraTransform = camera;
            horizontalSpeed = horizontal;
            verticalSpeed = vertical;
            maximumOffset = limit;
        }
        void OnEnable()
        {
            if (!cameraTransform && Camera.main) cameraTransform = Camera.main.transform;
            initialPosition = transform.position;
            if (cameraTransform) initialCameraPosition = cameraTransform.position;
        }
        void LateUpdate()
        {
            if (!cameraTransform) return;
            var delta = cameraTransform.position - initialCameraPosition;
            float x = delta.x * (1 - horizontalSpeed);
            float y = delta.y * (1 - verticalSpeed);
            if (maximumOffset.x > 0) x = Mathf.Clamp(x, -maximumOffset.x, maximumOffset.x);
            if (maximumOffset.y > 0) y = Mathf.Clamp(y, -maximumOffset.y, maximumOffset.y);
            transform.position = initialPosition + new Vector3(x, y, 0);
        }
    }
}
