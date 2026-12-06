#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;

namespace Marco.Network.Lobby
{
    // [12-02 같은 PC 두 창 테스트] 실행 인자로 역할을 정한다. 인자가 없으면(Mode.None) 지금까지와 똑같이 동작한다.
    //   -host              바로 방을 만든다(LAN 호스트, 포트 7770).
    //   -client            바로 접속한다. -ip <주소>가 없으면 127.0.0.1.
    //   -ip <주소>         -client가 접속할 IPv4 (또는 IP:포트).
    //   -name <닉네임>     창마다 다른 닉네임(이름표 테스트용). 닉네임 규칙(NetworkPlayer.CleanNickname)은 적용된다.
    // 창 모드는 Unity 기본 인자(-screen-fullscreen 0 -screen-width 1280 -screen-height 720)를 쓰고, 저장된 화면 설정이 그걸 덮어쓰지 않게 HasScreenArgs로 알린다.
    // [12-06] 이 파일 전체가 에디터 · Development Build 전용이다(정식 빌드에는 컴파일되지 않는다). 자동 시작은 LaunchArgsAutoStart.
    public static class LaunchArgs
    {
        public enum Mode { None, Host, Client }

        public const string DefaultIp = "127.0.0.1";

        public readonly struct Result
        {
            public readonly Mode Mode;
            public readonly string Ip, Name;
            public readonly bool HasScreenArgs;
            public Result(Mode mode, string ip, string name, bool hasScreenArgs) { Mode = mode; Ip = ip; Name = name; HasScreenArgs = hasScreenArgs; }
        }

        // `args` is Environment.GetCommandLineArgs(). -host wins when both -host and -client are given.
        public static Result Parse(string[] args)
        {
            var mode = Mode.None;
            string ip = DefaultIp, name = null;
            bool screen = false;
            if (args != null)
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (Is(a, "-host")) mode = Mode.Host;
                    else if (Is(a, "-client") && mode != Mode.Host) mode = Mode.Client;
                    else if (Is(a, "-ip") && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1])) ip = args[++i].Trim();
                    else if (Is(a, "-name") && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1])) name = args[++i].Trim();
                    else if (Is(a, "-screen-width") || Is(a, "-screen-height") || Is(a, "-screen-fullscreen")) screen = true;
                }
            return new Result(mode, ip, name, screen);
        }

        private static bool Is(string value, string flag) => string.Equals(value, flag, StringComparison.OrdinalIgnoreCase);

        private static Result? current;
        public static Result Current => current ??= Parse(Environment.GetCommandLineArgs());
    }
}
#endif
