using System.Collections.Generic;
using Marco.Network.Round;
using UnityEngine;

namespace Marco.Network.Escape
{
    // [11-29 V93] 기획서 10.5 · 연출 2.x "출구 오브젝트": the exit shutter on the map's exit door (Exterior_Shutter_3, fitted to the
    // measured opening by ExitShutterSceneBuilder). Display only. It reads only the existing gate state (NetworkRound.GateOpen, the
    // gateOpen SyncVar — the same on the server and on every client, late joiners included):
    //   closed — the leaf covers the opening, no glow;
    //   open   — the leaf rolls up over RiseSeconds and the gap shows the exit surface in the exit green (#40A669, 16.2 — a surface
    //            colour, not a light). The gate latches on the server (6.1-2), so a backflow never closes it; only a new round
    //            (gateOpen back to false) closes the shutter again.
    // Seen already open on its first frame (a late join) it is drawn open with no motion.
    public sealed class ExitShutter : MonoBehaviour
    {
        // [GAP 연출 고유 시작값 — 연출.md 16.2] the roll-up time; the same length as the escape fade (연출 2.x 청록 1.0초).
        public const float RiseSeconds = 1f;

        private static readonly Dictionary<ExitId, ExitShutter> shutters = new();

        [SerializeField] private ExitId id;
        [SerializeField] private Transform leaf;
        [SerializeField] private Renderer openSurface;
        // Leaf pose in its parent's space: closed covers the opening, open is the prefab's own raised pose.
        [SerializeField] private Vector3 leafClosedPosition, leafClosedScale, leafOpenPosition, leafOpenScale;

        private float progress;
        private bool seenClosed;

        public ExitId Id => id;
        public static IEnumerable<ExitShutter> All => shutters.Values;
        public float Progress => progress;

        public static bool TryGet(ExitId exitId, out ExitShutter shutter) => shutters.TryGetValue(exitId, out shutter) && shutter != null;

        private void OnEnable()
        {
            shutters[id] = this;
            seenClosed = false;
            progress = 0f;
            Apply(false, 0f);
        }

        private void OnDisable()
        {
            if (shutters.TryGetValue(id, out var shutter) && shutter == this) shutters.Remove(id);
        }

        private void Update()
        {
            var round = NetworkRound.Instance;
            bool open = round != null && round.GateOpen;
            if (!open) { seenClosed = true; progress = 0f; }
            else if (!seenClosed) progress = 1f;
            else progress = Mathf.MoveTowards(progress, 1f, Time.deltaTime / RiseSeconds);
            Apply(open, progress);
        }

        private void Apply(bool open, float t)
        {
            if (openSurface != null && openSurface.enabled != open) openSurface.enabled = open;
            if (leaf == null) return;
            float eased = t * t * (3f - 2f * t);
            leaf.localPosition = Vector3.Lerp(leafClosedPosition, leafOpenPosition, eased);
            leaf.localScale = Vector3.Lerp(leafClosedScale, leafOpenScale, eased);
        }
    }
}
