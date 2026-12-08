using Marco.Network.Player;
using Marco.Network.Round;
using Marco.Network.Settings;
using Marco.Network.Vision;
using UnityEngine;
using UnityEngine.UI;

namespace Marco.Network.Guide
{
    // [12-09 V40-D1 ⑦] 마이크 입력 미터의 등급 구간 표시와 보정 결과 문구. 마이크 처리 경로는 읽기만 한다.
    // 경계는 MicCalibration.Grade(현재 오프셋 · 저장된 개인 하한 포함)를 MicrophoneVisionController.GradeLevel로 물어서 찾는다 —
    // 규칙이 바뀌어도 표시가 따라간다. 막대는 설정 창과 같은 표시 눈금(−60 ~ 0 dBFS, 표시 전용).
    public static class MicGuide
    {
        public const float ScaleMin = -60f, ScaleMax = 0f;   // the settings bar's display scale (SettingsMenu.TickMic)
        public static readonly string[] GradeNames = { "조용함", "속삭임", "대화", "고함" };

        public const string SettingsLevelTip =
            "지금 마이크에 들어오는 소리 크기를 보여 줘요(표시만 하고 설정은 바꾸지 않아요). " +
            "막대 위 눈금은 속삭임 · 대화 · 고함이 갈리는 경계예요. 경계는 로비의 마이크 보정 결과에 따라 달라져요.";

        // The lowest dBFS (in 0.25 dB steps over the display scale) at which grade() reaches each level 1..3; NaN if never.
        public static float[] Boundaries(System.Func<float, int> grade)
        {
            var result = new[] { float.NaN, float.NaN, float.NaN };
            for (float db = ScaleMin; db <= ScaleMax + .001f; db += .25f)
            {
                int level = grade(db);
                for (int l = 1; l <= 3; l++) if (level >= l && float.IsNaN(result[l - 1])) result[l - 1] = db;
            }
            return result;
        }

        public static float Fraction(float dbfs) => Mathf.InverseLerp(ScaleMin, ScaleMax, dbfs);

        // offset > 0: the measured voice was quieter than the target, so graded = dbfs + offset lifts the voice and the Talk / Shout
        // boundaries (−30 / −15 on the graded value) sit offset dB lower on the measured level — easier to reach.
        public static string CalibrationResultText(float offset)
        {
            int rounded = Mathf.RoundToInt(offset);
            if (rounded == 0) return "조정 없이 기본값을 사용해요";
            return rounded > 0
                ? $"작은 목소리 기준으로 대화 · 고함 경계를 {rounded} dB 낮췄어요(더 쉽게 인식돼요)"
                : $"작은 목소리 기준으로 대화 · 고함 경계를 {-rounded} dB 높였어요(큰 소리가 필요해요)";
        }

        internal static MicrophoneVisionController LocalMic()
        {
            var local = NetworkPlayer.Local;
            return local != null ? local.GetComponentInChildren<MicrophoneVisionController>(true) : null;
        }

        // Lobby calibration panel (IMGUI, LobbyMicCalibration.Draw): the live bar with the grade boundaries, the grade name, the result.
        public static void DrawLobbyMeter(Rect rect, MicrophoneVisionController mic)
        {
            if (mic == null) return;
            var meter = mic.LastMeter;
            int grade = Mathf.Clamp(meter.level, 0, 3);
            var bar = new Rect(rect.x, rect.y + 24, rect.width, 10);
            TestHudSkin.Fill(bar, new Color(.91f, .91f, .91f, .15f));
            TestHudSkin.Fill(new Rect(bar.x, bar.y, bar.width * Fraction(meter.dbfs), bar.height), new Color(1f, .72f, .30f, .85f));
            var bounds = Boundaries(mic.GradeLevel);
            for (int i = 0; i < 3; i++)
                if (!float.IsNaN(bounds[i]))
                    TestHudSkin.Fill(new Rect(bar.x + bar.width * Fraction(bounds[i]) - 1, bar.y - 4, 2, bar.height + 8), new Color(.91f, .91f, .91f, .9f));
            GUI.Label(new Rect(rect.x, rect.y, rect.width, 22),
                $"지금: {GradeNames[grade]} · {CalibrationResultText(mic.CalibrationOffsetDb)}", TestHudSkin.Text(16));
        }

        // Settings › 오디오 › 마이크 레벨 (uGUI): tick marks on the existing bar, kept in step with the local microphone.
        public static void AddZoneMarks(RectTransform bar, float width) => bar.gameObject.AddComponent<MicZoneMarks>().Init(bar, width);
    }

    internal sealed class MicZoneMarks : MonoBehaviour
    {
        private readonly RectTransform[] ticks = new RectTransform[3];
        private readonly Text[] labels = new Text[3];
        private float width, nextUpdate;

        public void Init(RectTransform bar, float barWidth)
        {
            width = barWidth;
            for (int i = 0; i < 3; i++)
            {
                ticks[i] = SettingsUi.At(bar, "Zone " + i, 0, -4, 2, 28);
                SettingsUi.Fill(ticks[i], SettingsUi.LightA(.9f));
                labels[i] = SettingsUi.Label(bar, "Zone Label " + i, 0, -26, 80, 20, MicGuide.GradeNames[i + 1], 14, SettingsUi.LightA(.8f));
            }
            Refresh();
        }

        private void Update()
        {
            if (Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + .5f;
            Refresh();
        }

        private void Refresh()
        {
            var mic = MicGuide.LocalMic();
            float[] bounds = mic != null ? MicGuide.Boundaries(mic.GradeLevel)
                : MicGuide.Boundaries(db => Voice.MicCalibration.Grade(db, 0f, -50f));
            for (int i = 0; i < 3; i++)
            {
                bool on = !float.IsNaN(bounds[i]);
                ticks[i].gameObject.SetActive(on);
                labels[i].gameObject.SetActive(on);
                if (!on) continue;
                float x = width * MicGuide.Fraction(bounds[i]);
                ticks[i].anchoredPosition = new Vector2(x - 1, ticks[i].anchoredPosition.y);
                labels[i].rectTransform.anchoredPosition = new Vector2(x + 2, labels[i].rectTransform.anchoredPosition.y);
            }
        }
    }
}
