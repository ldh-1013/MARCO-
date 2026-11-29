using System.Collections.Generic;
using Marco.Network.Round;
using UnityEngine;

namespace Marco.Network.Escape
{
    // [11-29 V93 · V94] 기획서 10.5 · 연출 2.x "출구 오브젝트": the exit shutter on the map's exit door — the map's own shutter model
    // (Assets/Object/셔터2.fbx, one instance per exit; V94 replaces the Exterior_Shutter_3 leaf of V93). It reads only the existing
    // gate state (NetworkRound.GateOpen, the gateOpen SyncVar — the same on the server and on every client, late joiners included):
    //   closed — the model covers the opening and its MeshCollider stops everyone (approval ③), no glow;
    //   open   — the model rolls up over RiseSeconds (its bottom edge rises to the opening's top; the part above the opening stays,
    //            hidden in the header), then its MeshCollider goes off; the gap shows the exit surface in the exit green (#40A669, 16.2
    //            — a surface colour, not a light). The gate latches on the server (6.1-2), so a backflow never closes it; only a new
    //            round (gateOpen back to false) closes the shutter again.
    // Seen already open on its first frame (a late join) it is drawn open with no motion.
    // The escape box (approval ②): outside the wall's outer face, as wide and as tall as the opening, `depth` deep (the caller passes
    // the existing 2.0 m range). ExitView.AnyInEscapeBox is the one test the server and the owner's request both use.
    public sealed class ExitShutter : MonoBehaviour
    {
        // [GAP 연출 고유 시작값 — 연출.md 16.2] the roll-up time; the same length as the escape fade (연출 2.x 청록 1.0초).
        public const float RiseSeconds = 1f;

        private static readonly Dictionary<ExitId, ExitShutter> shutters = new();

        [SerializeField] private ExitId id;
        [SerializeField] private Transform art;
        [SerializeField] private Collider artCollider;
        [SerializeField] private Renderer openSurface;
        // The model's closed pose (world position, local scale), which local axis is world up, its top (world y) and the height
        // ratio left when open: (model top − opening top) / model height — all measured by ExitShutterSceneBuilder.
        [SerializeField] private Vector3 artClosedPosition, artClosedScale;
        [SerializeField] private int heightAxis;
        [SerializeField] private float artTop, openRatio = 1f;
        // World: bottom centre of the opening on the wall's outer face, the horizontal outward unit, the opening's width and height.
        [SerializeField] private Vector3 boxOrigin;
        [SerializeField] private Vector3 outward = Vector3.forward;
        [SerializeField] private float width, height;

        private float progress;
        private bool seenClosed;

        public ExitId Id => id;
        public static IEnumerable<ExitShutter> All => shutters.Values;
        public float Progress => progress;

        public static bool TryGet(ExitId exitId, out ExitShutter shutter) => shutters.TryGetValue(exitId, out shutter) && shutter != null;

        // Inside the box: past the wall's outer face and at most `depth` beyond it, within half the opening's width either side
        // and between the opening's floor and its top (the player position is the capsule centre, about 1.05 m above the floor).
        public bool Contains(Vector3 position, float depth)
        {
            var offset = position - boxOrigin;
            var across = Vector3.Cross(Vector3.up, outward);
            float along = Vector3.Dot(offset, outward), side = Vector3.Dot(offset, across);
            return along > 0f && along <= depth && Mathf.Abs(side) <= width * .5f && offset.y >= 0f && offset.y <= height;
        }

        // The middle of the box at height `y` (for checks that put a player in it).
        public Vector3 BoxCentre(float depth, float y)
        {
            var centre = boxOrigin + outward * (depth * .5f);
            centre.y = y;
            return centre;
        }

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
            if (artCollider != null)
            {
                bool solid = !(open && t >= 1f);   // off only once the model has rolled up
                if (artCollider.enabled != solid) artCollider.enabled = solid;
            }
            if (openSurface != null && openSurface.enabled != open) openSurface.enabled = open;
            if (art == null) return;
            float eased = t * t * (3f - 2f * t);
            float ratio = Mathf.Lerp(1f, openRatio, eased);
            var scale = artClosedScale; scale[heightAxis] *= ratio;
            art.localScale = scale;
            var position = artClosedPosition; position.y = artTop + (artClosedPosition.y - artTop) * ratio;   // the top edge stays
            art.position = position;
        }
    }
}
