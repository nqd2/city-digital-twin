using UnityEngine;

namespace Project.WorldStreaming.Scheduling
{
    /// <summary>
    /// Snapshot of the streaming focal anchor (typically the active camera) on the XZ plane.
    /// </summary>
    public readonly struct StreamingAnchorState
    {
        public readonly Vector3 Position;
        public readonly Vector3 Velocity;
        public readonly Vector3 Forward;

        public StreamingAnchorState(Vector3 position, Vector3 velocity = default, Vector3 forward = default)
        {
            Position = position;
            Velocity = velocity;
            Forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
        }
    }
}
