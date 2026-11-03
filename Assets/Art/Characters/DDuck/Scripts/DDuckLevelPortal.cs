using UnityEngine;

namespace CodeZero.DDuck
{
    [RequireComponent(typeof(BoxCollider2D))]
    public sealed class DDuckLevelPortal : MonoBehaviour
    {
        [SerializeField] Vector2 destination;
        [SerializeField] float minimumY = -64;
        public void Configure(Vector2 target, float minY) { destination = target; minimumY = minY; }
        void OnTriggerEnter2D(Collider2D other)
        {
            var actor = other.GetComponent<DDuckController>();
            if (!actor) return;
            actor.SetCheckpoint(destination, minimumY);
            actor.Respawn();
        }
    }
}
