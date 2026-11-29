using UnityEngine;

namespace Marco.Network.Escape
{
    // Escape presentation timeline (연출.md 5 · 기획서 3.3-3 · 부록 A [탈출자]), pure so tests can pin it.
    //   0.0 – 1.0 s  screen fills with the exit white #E8E8E8 (smootherstep, fully covered at 1.0 s)
    //   1.0 s        the body becomes the Echo body under full cover (no blackout)
    //   1.0 – 1.5 s  the white clears and the Echo view opens; 0.5 s is 연출.md 7.1's step to the self glow
    // [11-30 V102] The fade was cyan #7FE7E0; it is now the exit white (16.2 환경 파문 색 — not pure white, 광과민 배려). Cyan stays
    // the escapee's body colour (16.1), not the fade's.
    public static class EscapeFade
    {
        public const float FadeOutSeconds = 1.0f;
        public const float RevealSeconds = 0.5f;
        public const float TotalSeconds = FadeOutSeconds + RevealSeconds;

        // #E8E8E8 (16.2 환경 파문 색 = 출구 오브젝트, 연출.md 5) — the fade's colour.
        public static readonly Color Overlay = new(0xE8 / 255f, 0xE8 / 255f, 0xE8 / 255f, 1f);

        public static bool HasSwitchedBody(float elapsed) => elapsed >= FadeOutSeconds;
        public static bool IsFinished(float elapsed) => elapsed >= TotalSeconds;

        // Overlay opacity at a time since the escape was judged.
        public static float Alpha(float elapsed)
        {
            if (elapsed <= 0f) return 0f;
            if (elapsed < FadeOutSeconds) return Smootherstep(elapsed / FadeOutSeconds);
            return Reveal(1f, elapsed - FadeOutSeconds);
        }

        // Clearing from any opacity (also used when the round ends mid-fade and the result screen takes over).
        public static float Reveal(float from, float elapsed)
        {
            if (elapsed <= 0f) return Mathf.Clamp01(from);
            if (elapsed >= RevealSeconds) return 0f;
            return Mathf.Clamp01(from) * (1f - Smootherstep(elapsed / RevealSeconds));
        }

        private static float Smootherstep(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * t * (t * (t * 6f - 15f) + 10f);
        }
    }
}
