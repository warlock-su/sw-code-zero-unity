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
        Vector3 initialPosition;
        Vector3 initialCameraPosition;

        public void Configure(Transform camera, float horizontal, float vertical)
        {
            cameraTransform = camera;
            horizontalSpeed = horizontal;
            verticalSpeed = vertical;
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
            transform.position = initialPosition + new Vector3(delta.x * (1-horizontalSpeed), delta.y * (1-verticalSpeed), 0);
        }
    }
}
