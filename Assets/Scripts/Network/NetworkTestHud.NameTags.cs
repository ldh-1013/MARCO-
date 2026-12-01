using Marco.Network.Player;
using Marco.Network.Round;
using Marco.Core.WinCondition;
using UnityEngine;

namespace Marco.Network
{
    // [12-02 플레이테스트 C-1] 메아리 시야(탈출자 · 죽은 메아리 · 난입자 = HasEchoBody)의 본인 화면에서만, 다른 모든 플레이어 머리 위에 닉네임을 띄운다.
    // 살아있는 플레이어 화면에는 그리지 않는다(로컬 플레이어의 HasEchoBody로 분기). 화면 좌표에 그리므로 항상 카메라를 향한다(빌보드).
    // 값은 인스펙터(NetworkTestHud)에서 조정한다. 기획서에 없는 구현 시작값 — [GAP].
    public sealed partial class NetworkTestHud
    {
        [Header("메아리 닉네임표 [12-02 플레이테스트 C-1]")]
        [SerializeField] private bool echoNameTags = true;
        [Tooltip("벽 너머 플레이어의 이름표도 보인다(기본 켬). 끄면 카메라와 머리 사이에 벽이 있을 때 숨긴다.")]
        [SerializeField] private bool echoNameTagsThroughWalls = true;
        [SerializeField, Min(0f)] private float echoNameTagHeight = 2.1f;     // 발 기준 머리 위(m)
        [SerializeField, Min(8)] private int echoNameTagFontSize = 26;
        [SerializeField, Min(1f)] private float echoNameTagMaxDistance = 80f;

        private Camera nameTagCamera;
        private NetworkPlayer nameTagOwner;

        private void DrawEchoNameTags(NetworkRound round)
        {
            var local = NetworkPlayer.Local;
            if (!echoNameTags || local == null || !local.HasEchoBody || round.Result != RoundResult.InProgress || round.IsResultScreenShown) return;
            if (nameTagOwner != local || nameTagCamera == null)
            {
                nameTagOwner = local;
                nameTagCamera = local.GetComponentInChildren<Camera>(true);
            }
            if (nameTagCamera == null) return;
            Vector3 eye = nameTagCamera.transform.position;
            foreach (var other in NetworkPlayer.All)
            {
                if (other == null || other == local || string.IsNullOrEmpty(other.Nickname)) continue;
                Vector3 head = other.transform.position + Vector3.up * echoNameTagHeight;
                if (Vector3.Distance(eye, head) > echoNameTagMaxDistance) continue;
                Vector3 screen = nameTagCamera.WorldToScreenPoint(head);
                if (screen.z <= 0f) continue;   // behind the camera
                if (!echoNameTagsThroughWalls && Physics.Linecast(eye, head, out var hit, ~0, QueryTriggerInteraction.Ignore) &&
                    hit.collider.GetComponentInParent<NetworkPlayer>() == null) continue;
                float x = screen.x / TestHudSkin.Scale, y = (Screen.height - screen.y) / TestHudSkin.Scale;
                var rect = new Rect(x - 120f, y - 18f, 240f, 36f);
                var shadow = rect;
                shadow.position += new Vector2(1, 2);
                Lobby.RoomLettering.Draw(shadow, other.Nickname, echoNameTagFontSize, new Color(0, 0, 0, .65f), centered: true);
                Lobby.RoomLettering.Draw(rect, other.Nickname, echoNameTagFontSize, centered: true);
            }
        }
    }
}
