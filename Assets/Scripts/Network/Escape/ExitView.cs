using System.Collections.Generic;
using UnityEngine;

namespace Marco.Network.Escape
{
    public enum ExitId : byte { MainGate, StaffDoor }

    // The exit's game point (on the GamePoints marker, 1.5 m up): the source of the gate and closing-phase exit pulses.
    // [11-29 V93] The placeholder cube is gone — the exit is drawn by the map's shutter (ExitShutter), and the escape is judged
    // in the box outside that shutter, no longer within a radius of this point.
    public sealed class ExitView : MonoBehaviour
    {
        private static readonly Dictionary<ExitId, ExitView> views = new();

        [SerializeField] private ExitId id;

        public ExitId Id => id;
        public static IEnumerable<ExitView> All => views.Values;

        // 기획서 10.5 [11-29 V93]: the one exit test — inside the box outside an exit's shutter (as wide and tall as the opening,
        // `depth` deep). NetworkRound.TryEscape (server) and PlayerInteractor (the owner's request) both call it with the same
        // range; the gate itself is checked by the round. An exit without its shutter in the loaded map accepts nobody.
        public static bool AnyInEscapeBox(Vector3 position, float depth)
        {
            foreach (var view in views.Values)
                if (view.IsInEscapeBox(position, depth)) return true;
            return false;
        }

        public bool IsInEscapeBox(Vector3 position, float depth) =>
            ExitShutter.TryGet(id, out var shutter) && shutter.Contains(position, depth);

        // A point in the middle of this exit's escape box, at this game point's height (for checks).
        public bool TryGetEscapeSpot(float depth, out Vector3 spot)
        {
            spot = transform.position;
            if (!ExitShutter.TryGet(id, out var shutter)) return false;
            spot = shutter.BoxCentre(depth, transform.position.y);
            return true;
        }

        private void OnEnable() => views[id] = this;

        private void OnDisable()
        {
            if (views.TryGetValue(id, out var view) && view == this) views.Remove(id);
        }
    }
}
