using UnityEngine;

namespace CodeZero.DDuck
{
    /// <summary>Native level integration: explicit safe spawn, not a NES save state.</summary>
    [RequireComponent(typeof(BoxCollider2D))]
    public sealed class DDuckLevelCheckpoint : MonoBehaviour
    {
        [SerializeField] Vector2 spawnPosition;
        [SerializeField] float minimumY = -64;
        public void Configure(Vector2 spawn, float minY) { spawnPosition = spawn; minimumY = minY; }
        void OnTriggerEnter2D(Collider2D other)
        {
            var actor = other.GetComponent<DDuckController>();
            if (actor) actor.SetCheckpoint(spawnPosition, minimumY);
        }
    }
}
