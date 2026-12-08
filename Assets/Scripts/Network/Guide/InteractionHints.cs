using Marco.Core.WinCondition;
using Marco.Network.Player;
using Marco.Network.Round;
using Marco.Network.Valves;
using UnityEngine;

namespace Marco.Network.Guide
{
    // [12-09 V40-D1 ⑥] 밸브 상호작용 거리 안에 들어가면 "[E] 누르고 있기 · 밸브 돌리기". 다섯 밸브 모두 똑같이 보여서 활성 여부는 드러나지 않는다.
    // 팀 HUD의 줍기 · 탈출 안내(화면 중앙 +36)와 겹치지 않게 그 아래(+118)에 그린다. 거리는 기존 상호작용 거리(NetworkRound.InteractRange)를 읽기만 한다.
    public sealed class ValveHint : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            if (Application.isBatchMode) return;
            var host = new GameObject("ValveHint") { hideFlags = HideFlags.DontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<ValveHint>();
        }

        public static string Text => $"[{GuideKeys.Name(GuideKeys.Interact)}] 누르고 있기 · 밸브 돌리기";

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            var round = NetworkRound.Instance;
            var me = NetworkPlayer.Local;
            if (round == null || me == null || round.Mode == RoundMode.NotStarted || round.Result != RoundResult.InProgress || round.IsResultScreenShown) return;
            if (me.Role != PlayerRole.Runner || me.Status != PlayerStatus.Alive || me.HasHealingAction || Cursor.lockState != CursorLockMode.Locked) return;
            if (Settings.SettingsMenu.IsShown || !me.TryGetComponent(out PlayerInteractor interactor) || interactor.WorkingValve != null) return;
            bool near = false;
            foreach (var view in ValveView.All) if (view != null && view.IsInRange(me.transform.position, round.InteractRange)) { near = true; break; }
            if (!near) return;
            TestHudSkin.Begin();
            var rect = new Rect(TestHudSkin.Width * .5f - 220, TestHudSkin.Height * .5f + 118, 440, 34);
            // OS font (TestHudSkin.Text): the lettering atlas does not carry every Hangul syllable.
            var shadow = rect; shadow.position += new Vector2(1, 2);
            var style = TestHudSkin.Text(24, FontStyle.Bold, TextAnchor.MiddleCenter);
            var saved = GUI.color;
            GUI.color = new Color(0, 0, 0, .65f); GUI.Label(shadow, Text, style);
            GUI.color = saved; GUI.Label(rect, Text, style);
        }
    }

    // [12-09 V40-D1 ⑩] 로비 방 코드 줄 아래의 한 줄 안내(LobbyMenu에서 1줄로 부른다). 복사 버튼은 팀 화면에 이미 있다.
    public static class RoomCodeHint
    {
        public static string Text(bool code) => code
            ? "친구에게 이 코드를 알려 주면 방에 들어올 수 있어요 (오른쪽 '코드 복사'를 누르면 복사돼요)"
            : "같은 네트워크의 친구에게 이 주소를 알려 주면 방에 들어올 수 있어요 (오른쪽 'IP 복사'를 누르면 복사돼요)";

        public static void Draw(Rect rect, bool code) => GUI.Label(rect, Text(code), TestHudSkin.Text(12));
    }
}
