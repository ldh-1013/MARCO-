#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Text;
using UnityEngine;

namespace Marco.Network.Player
{
    // [12-02 플레이테스트 E] 디버그 빌드 전용 오버레이(F10): 화면 기울어짐 · 대각선 이동 제보를 받을 때 스크린샷으로 원인을 가린다.
    // 카메라 오일러각 · 몸 오일러각 · 이동 방향 벡터 · 키보드 축과 원시 조이스틱 축 값 · 연결된 입력 장치 목록 · 스폰 순번(플레이어 접속 순서 기준) · 몸 기울기 보정 횟수.
    // 릴리스 빌드에는 들어가지 않는다.
    public sealed class MoveDebugOverlay : MonoBehaviour
    {
        private bool visible;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            var host = new GameObject("MoveDebugOverlay") { hideFlags = HideFlags.DontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<MoveDebugOverlay>();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F10)) visible = !visible;
        }

        private void OnGUI()
        {
            if (!visible) return;
            var local = NetworkPlayer.Local;
            var text = new StringBuilder();
            text.AppendLine("MOVE DEBUG (F10)");
            if (local == null) text.AppendLine("no local player");
            else
            {
                var movement = local.GetComponent<PlayerMovement>();
                var camera = local.GetComponentInChildren<Camera>(true);
                Vector3 body = local.transform.eulerAngles, view = camera != null ? camera.transform.eulerAngles : Vector3.zero;
                text.AppendLine($"role {local.Role} status {local.Status}");
                text.AppendLine($"body euler  x {Norm(body.x):F2}  y {Norm(body.y):F2}  z {Norm(body.z):F2}");
                text.AppendLine($"camera euler x {Norm(view.x):F2}  y {Norm(view.y):F2}  z(roll) {Norm(view.z):F2}");
                if (movement != null)
                {
                    text.AppendLine($"pitch {movement.DebugPitch:F1}  body-tilt corrections {movement.bodyTiltCorrections}");
                    text.AppendLine($"move dir  x {movement.lastInputDirection.x:F2}  y {movement.lastInputDirection.y:F2}  z {movement.lastInputDirection.z:F2}");
                }
                int index = 0;
                foreach (var player in NetworkPlayer.All) { if (player == local) break; index++; }
                text.AppendLine($"player order (spawn index base) {index}");
            }
            text.AppendLine($"keyboard axes  H {MoveInput.Horizontal:F2}  V {MoveInput.Vertical:F2}   (MoveInput.AllowJoystickAxes = {MoveInput.AllowJoystickAxes})");
            text.AppendLine($"raw Input axes H {Input.GetAxisRaw("Horizontal"):F2}  V {Input.GetAxisRaw("Vertical"):F2}   (joystick drift shows here only)");
            text.AppendLine($"mouse X {Input.GetAxisRaw("Mouse X"):F2}  Y {Input.GetAxisRaw("Mouse Y"):F2}   screen {Screen.width}x{Screen.height}");
            var names = Input.GetJoystickNames();
            text.AppendLine($"joysticks: {(names.Length == 0 ? "(none)" : string.Join(" | ", names))}");
            var rect = new Rect(12, 12, 760, 260);
            GUI.color = new Color(0, 0, 0, .7f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(rect.x + 8, rect.y + 6, rect.width - 16, rect.height - 12), text.ToString());
        }

        private static float Norm(float degrees) => Mathf.DeltaAngle(0f, degrees);
    }
}
#endif
