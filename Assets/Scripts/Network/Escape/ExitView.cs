using System.Collections.Generic;
using UnityEngine;

namespace Marco.Network.Escape
{
    public enum ExitId : byte { MainGate, StaffDoor }

    // The exit's game point (on the GamePoints marker, 1.5 m up): the source of the gate and closing-phase exit pulses, and the
    // position source for the server's escape range check.
    // [11-29 V93] The placeholder cube is gone — the exit is drawn by the map's shutter (ExitShutter).
    public sealed class ExitView : MonoBehaviour
    {
        private static readonly Dictionary<ExitId, ExitView> views = new();

        [SerializeField] private ExitId id;

        public ExitId Id => id;
        public static IEnumerable<ExitView> All => views.Values;

        public static bool AnyInRange(Vector3 position, float range)
        {
            foreach (var view in views.Values)
                if (view.IsInRange(position, range)) return true;
            return false;
        }

        // Horizontal distance only, like ValveView.
        public bool IsInRange(Vector3 position, float range)
        {
            var offset = position - transform.position;
            offset.y = 0;
            return offset.sqrMagnitude <= range * range;
        }

        private void OnEnable() => views[id] = this;

        private void OnDisable()
        {
            if (views.TryGetValue(id, out var view) && view == this) views.Remove(id);
        }
    }
}
