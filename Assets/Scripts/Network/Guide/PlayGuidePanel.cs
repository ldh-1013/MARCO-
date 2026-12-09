using System.Collections.Generic;
using Marco.Core.WinCondition;
using Marco.Network.Lobby;
using Marco.Network.Player;
using Marco.Network.Round;
using Marco.Network.Valves;
using UnityEngine;

namespace Marco.Network.Guide
{
    // [12-09 V40-D1 ⑤ ⑧] 로비 화면 왼쪽 아래의 '플레이 가이드' · '플레이어 음량' 버튼과 패널. 씬 · 프리팹 없이 실행 중에 스스로 생긴다.
    // 로비가 보일 때만(라운드 전 · 방 안 대기 포함) 열 수 있고, 라운드가 시작되거나 설정 창이 열리면 닫힌다. 열려 있는 동안 뒤 화면 클릭은 막는다.
    // 전부 이 클라이언트의 표시이고 서버 · 네트워크 데이터는 없다.
    public sealed class PlayGuidePanel : MonoBehaviour
    {
        private enum Open { None, Guide, Volume }
        private Open open;
        private int page;
        private PlayGuideContent.Page[] pages;
        private LobbyMenu menu;
        private Vector2 volumeScroll;
        private static readonly Color Gold = new(.91f, .72f, .42f);

        private static bool Shortcut(Rect rect, string title, bool audio)
        {
            bool hover = rect.Contains(Event.current.mousePosition);
            bool clicked = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            TestHudSkin.Fill(rect, hover ? new Color(.29f, .22f, .13f) : new Color(.09f, .085f, .075f));
            TestHudSkin.Fill(new Rect(rect.x, rect.yMax - 2, rect.width, 2), hover ? Gold : Gold * .58f);
            float x = rect.x + 14, y = rect.center.y;
            if (audio)
            {
                for (int i = 0; i < 5; i++)
                {
                    float height = i == 2 ? 24 : i % 2 == 0 ? 8 : 16;
                    TestHudSkin.Fill(new Rect(x + i * 5, y - height / 2, 3, height), Gold);
                }
            }
            else
            {
                for (int i = 0; i < 2; i++)
                {
                    float edge = x + i * 13;
                    TestHudSkin.Fill(new Rect(edge, y - 10, 11, 19), Gold);
                    for (int line = 0; line < 3; line++)
                        TestHudSkin.Fill(new Rect(edge + 2, y - 6 + line * 4, 7, 2), Color.black);
                }
                TestHudSkin.Fill(new Rect(x + 9, y + 9, 6, 2), Gold);
            }
            RoomLettering.Draw(new Rect(rect.x + 40, rect.y, rect.width - 46, rect.height),
                title, 20, hover ? Gold : new Color(.92f, .89f, .82f), centered: true);
            return clicked;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            if (Application.isBatchMode) return;
            var host = new GameObject("PlayGuidePanel") { hideFlags = HideFlags.DontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<PlayGuidePanel>();
        }

        private bool LobbyVisible
        {
            get
            {
                if (menu == null) menu = FindAnyObjectByType<LobbyMenu>();
                return menu != null && menu.ShowsBackdrop && !Settings.SettingsMenu.IsShown;
            }
        }

        private void OnGUI()
        {
            if (!LobbyVisible || menu.GuideBlocked) { open = Open.None; return; }
            GUI.depth = -50;
            TestHudSkin.Begin();
            float w = TestHudSkin.Width, h = TestHudSkin.Height;
            if (open == Open.None)
            {
                if (Shortcut(menu.GuideShortcut(0), "플레이 가이드", false)) { open = Open.Guide; page = 0; pages = null; }
                if (Shortcut(menu.GuideShortcut(1), "플레이어 음량", true)) open = Open.Volume;
                return;
            }
            TestHudSkin.Fill(new Rect(0, 0, w, h), new Color(0f, 0f, 0f, .6f));
            var panel = new Rect(w * .5f - 460, h * .5f - 280, 920, 560);
            TestHudSkin.GamePanel(panel);
            RoomLettering.Draw(new Rect(panel.x + 36, panel.y + 15, 400, 22),
                open == Open.Guide ? "PLAY GUIDE" : "VOICE MIX", 16, Gold);
            TestHudSkin.Fill(new Rect(panel.x + 36, panel.yMax - 82, panel.width - 72, 1), Gold);
            if (open == Open.Guide) DrawGuide(panel); else DrawVolumes(panel);
            if (LobbyMenu.RoomButton(new Rect(panel.xMax - 150, panel.yMax - 66, 126, 46), "닫기", 22)) open = Open.None;
            // Swallow every other click while open (drawn last so the panel's own buttons get their events first).
            GUI.Button(new Rect(0, 0, w, h), GUIContent.none, GUIStyle.none);
        }

        private void DrawGuide(Rect panel)
        {
            if (pages == null)
            {
                var round = NetworkRound.Instance;
                var half = typeof(NetworkRound).GetField("tagHalfAngle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                pages = PlayGuideContent.Build(round != null ? round.TagRadius : float.NaN, round != null && half != null ? (float)half.GetValue(round) : float.NaN);
            }
            var p = pages[Mathf.Clamp(page, 0, pages.Length - 1)];
            RoomLettering.Draw(new Rect(panel.x + 36, panel.y + 38, panel.width - 72, 46), p.Title, 30);
            var body = new GUIStyle(TestHudSkin.Text(23)) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            for (int i = 0; i < pages.Length; i++)
                TestHudSkin.Fill(new Rect(panel.x + 36 + i * 184f / pages.Length, panel.yMax - 27,
                    184f / pages.Length - 4, 3), i == page ? Gold : TestHudSkin.BarBackColor);
            GUI.Label(new Rect(panel.x + 36, panel.y + 96, panel.width - 72, panel.height - 180), p.Body, body);
            GUI.Label(new Rect(panel.x + 36, panel.yMax - 62, 200, 40), $"{page + 1} / {pages.Length}", TestHudSkin.Text(20));
            GUI.enabled = page > 0;
            if (LobbyMenu.RoomButton(new Rect(panel.x + 250, panel.yMax - 66, 150, 46), "이전", 22)) page--;
            GUI.enabled = page < pages.Length - 1;
            if (LobbyMenu.RoomButton(new Rect(panel.x + 412, panel.yMax - 66, 150, 46), "다음", 22)) page++;
            GUI.enabled = true;
        }

        private void DrawVolumes(Rect panel)
        {
            RoomLettering.Draw(new Rect(panel.x + 36, panel.y + 36, panel.width - 72, 42), "플레이어 음량", 30);
            GUI.Label(new Rect(panel.x + 36, panel.y + 78, panel.width - 72, 30),
                "내 스피커에서 들리는 크기만 바뀌어요. 이번 접속 동안만 유지돼요.", TestHudSkin.Text(18));
            var others = new List<NetworkPlayer>();
            foreach (var p in NetworkPlayer.All) if (p != null && p != NetworkPlayer.Local) others.Add(p);
            var list = new Rect(panel.x + 36, panel.y + 124, panel.width - 72, panel.height - 210);
            if (others.Count == 0)
            {
                TestHudSkin.Panel(list);
                GUI.Label(list, "다른 플레이어가 입장하면 여기서 음량을 조절할 수 있어요.",
                    TestHudSkin.Text(21, FontStyle.Normal, TextAnchor.MiddleCenter));
                return;
            }
            volumeScroll = GUI.BeginScrollView(list, volumeScroll, new Rect(0, 0, list.width - 20, others.Count * 56));
            for (int i = 0; i < others.Count; i++)
            {
                var p = others[i];
                float y = i * 56;
                string name = string.IsNullOrEmpty(p.Nickname) ? $"플레이어 {p.PlayerId}" : p.Nickname;
                TestHudSkin.Panel(new Rect(0, y, list.width - 20, 48));
                GUI.Label(new Rect(12, y, 246, 48), name, TestHudSkin.Text(22));
                float value = VoiceVolumes.For(p.PlayerId);
                float next = GUI.HorizontalSlider(new Rect(270, y + 16, list.width - 420, 20), value, VoiceVolumes.Min, VoiceVolumes.Max);
                if (!Mathf.Approximately(next, value)) VoiceVolumes.Set(p.PlayerId, next);
                TestHudSkin.Fill(new Rect(270, y + 37, (list.width - 420) * next / VoiceVolumes.Max, 2), Gold);
                RoomLettering.Draw(new Rect(list.width - 130, y, 100, 48),
                    $"{Mathf.RoundToInt(next * 100)}%", 22, Gold, centered: true);
            }
            GUI.EndScrollView();
        }
    }

    // [12-09 V40-D1 ⑧] 다른 플레이어마다 내 스피커 재생 크기에만 곱하는 배율(0 ~ 200%). 세션 동안만 메모리에 둔다 — 저장 · 네트워크 없음.
    // PlayerVoice.PlayVoiceTarget(재생 음량)과 ReadVoiceAudio(100% 초과분)만 읽는다. 파문 · 등급 · 청취 판정에는 쓰이지 않는다.
    public static class VoiceVolumes
    {
        public const float Min = 0f, Max = 2f;
        private static readonly Dictionary<int, float> scales = new();
        public static float For(int playerId) => scales.TryGetValue(playerId, out float v) ? v : 1f;
        public static void Set(int playerId, float value) => scales[playerId] = Mathf.Clamp(value, Min, Max);
        public static void Clear() => scales.Clear();
        // AudioSource.volume stops at 1: the part up to 100% goes there, the rest multiplies the decoded samples.
        public static float SourcePart(float scale) => Mathf.Clamp01(scale);
        public static float SampleBoost(float scale) => Mathf.Max(1f, scale);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => scales.Clear();
    }
}
