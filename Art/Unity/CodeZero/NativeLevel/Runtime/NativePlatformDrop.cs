using UnityEngine;

namespace CodeZero.NativeLevel
{
    [RequireComponent(typeof(NativeTiledPlatform), typeof(Rigidbody2D))]
    public sealed class NativePlatformDrop : MonoBehaviour
    {
        [SerializeField] Vector2 landingPosition;
        [SerializeField, Min(.1f)] float fallSpeed = 28.125f;

        NativeTiledPlatform platform;
        Rigidbody2D body;
        Vector2 startPosition;
        bool deployed;

        public Vector2 LandingPosition => landingPosition;
        public bool Landed => deployed && body && (body.position - landingPosition).sqrMagnitude < .0001f;

        public void Configure(Vector2 destination)
        {
            landingPosition = destination;
            var rigidbody = GetComponent<Rigidbody2D>();
            rigidbody.bodyType = RigidbodyType2D.Kinematic;
            rigidbody.interpolation = RigidbodyInterpolation2D.Interpolate;
        }

        void Awake()
        {
            platform = GetComponent<NativeTiledPlatform>();
            body = GetComponent<Rigidbody2D>();
            startPosition = body.position;
        }

        public void SetDeployed(bool value)
        {
            if (!platform) platform = GetComponent<NativeTiledPlatform>();
            platform.SetVisible(value);
            if (!Application.isPlaying) return;
            if (!body) return; // Awake order is unspecified; the authored platform starts hidden.
            if (!value) body.position = startPosition;
            deployed = value;
        }

        void FixedUpdate()
        {
            if (!deployed || Landed) return;
            body.MovePosition(Vector2.MoveTowards(body.position, landingPosition, fallSpeed * Time.fixedDeltaTime));
        }
    }
}
