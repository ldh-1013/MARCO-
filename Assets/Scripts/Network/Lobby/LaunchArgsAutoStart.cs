#if DEVELOPMENT_BUILD
using Marco.Network;
using UnityEngine;

namespace Marco.Network.Lobby
{
    // Development Build 전용(정식 빌드에는 들어가지 않는다): -host / -client 인자가 있으면 로비를 거치지 않고 바로 방을 만들거나 접속한다.
    // 클라이언트는 호스트가 아직 안 떴을 수 있어 몇 초 간격으로 다시 시도한다(최대 MaxAttempts회). 인자가 없으면 아무것도 하지 않는다.
    public sealed class LaunchArgsAutoStart : MonoBehaviour
    {
        private const int MaxAttempts = 30;
        private const float RetrySeconds = 2.5f;

        private LaunchArgs.Result launch;
        private LanConnector connector;
        private LobbyMenu menu;
        private int attempts;
        private float nextAttempt;
        private bool nameApplied, hostStarted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            var launch = LaunchArgs.Current;
            if (launch.Mode == LaunchArgs.Mode.None && launch.Name == null) return;
            var host = new GameObject("LaunchArgsAutoStart") { hideFlags = HideFlags.DontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<LaunchArgsAutoStart>().launch = launch;
        }

        private void Update()
        {
            if (connector == null) connector = FindAnyObjectByType<LanConnector>();
            if (menu == null) menu = FindAnyObjectByType<LobbyMenu>();
            if (connector == null) return;
            if (!nameApplied && menu != null && launch.Name != null)
            {
                menu.SetNickname(launch.Name);
                nameApplied = true;
                Debug.Log("[MARCO][Launch] 닉네임 " + launch.Name);
            }
            if (Time.unscaledTime < nextAttempt) return;
            switch (launch.Mode)
            {
                case LaunchArgs.Mode.Host:
                    if (hostStarted) { enabled = connector.Status != LanConnectionStatus.Connected; return; }
                    hostStarted = true;
                    Debug.Log("[MARCO][Launch] -host: 방 만들기");
                    connector.Host();
                    break;
                case LaunchArgs.Mode.Client:
                    if (connector.Status == LanConnectionStatus.Connected) { enabled = false; Debug.Log("[MARCO][Launch] -client: 접속 완료 " + launch.Ip); return; }
                    if (connector.Status == LanConnectionStatus.Connecting || attempts >= MaxAttempts) return;
                    attempts++;
                    nextAttempt = Time.unscaledTime + RetrySeconds;
                    Debug.Log($"[MARCO][Launch] -client: {launch.Ip} 접속 시도 {attempts}/{MaxAttempts}");
                    connector.Join(launch.Ip);
                    break;
                default:
                    enabled = false;
                    break;
            }
        }
    }
}
#endif
