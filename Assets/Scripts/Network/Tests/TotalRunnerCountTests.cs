using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [12-01 V108] HUD 탈출 카운트 분모 = 전체 도망자 수. 승인된 서버 변경은 NetworkRound의 SyncVar<int> totalRunnerCount 1개뿐이다 —
    // 값은 라운드 시작 때 roster.TotalRunnerCount(역할 배정 뒤 전체 러너 수)로 한 번 쓰고 ResetRound(로비 복귀 · 리매치 전)에서 0으로
    // 비우며, 승패 · 탈출 요구 인원(escapeRequiredCount) · 탈출 확정 로직은 그대로다. SyncVar라 늦게 들어온 클라이언트도 같은 값을 받는다.
    public class TotalRunnerCountTests
    {
        private static string Src(string relative) => File.ReadAllText(Path.Combine(Application.dataPath, relative));

        [Test]
        public void TotalRunnerCount_IsOneSyncVar_WrittenAtRoundStartAndClearedOnReset()
        {
            string src = Src("Scripts/Network/Round/NetworkRound.cs");
            Assert.AreEqual(1, Regex.Matches(src, @"SyncVar<int> totalRunnerCount").Count, "one declaration");
            Assert.AreEqual(18, Regex.Matches(src, @"SyncVar<").Count, "17 before + totalRunnerCount (V108, 승인)");
            Assert.AreEqual(1, Regex.Matches(src, @"totalRunnerCount\.Value = roster\.TotalRunnerCount;").Count, "round start: the full runner count");
            Assert.AreEqual(1, Regex.Matches(src, @"totalRunnerCount\.Value = 0;").Count, "ResetRound: back to 0");
            Assert.AreEqual(1, Regex.Matches(src, @"public int TotalRunnerCount => totalRunnerCount\.Value;").Count);
            Assert.AreEqual(1, Regex.Matches(src, @"escapeRequiredCount\.Value = round\.EscapeRequiredCount;").Count, "the win requirement is untouched");
        }

        [Test]
        public void TotalRunnerCount_ReadOnlyByTheHud_AndAddsNoRpc()
        {
            string rootDir = Path.Combine(Application.dataPath, "Scripts");
            int readers = 0;
            foreach (var file in Directory.GetFiles(rootDir, "*.cs", SearchOption.AllDirectories))
                if (file.Contains("TotalRunnerCountTests") == false && Regex.IsMatch(File.ReadAllText(file), @"round\.TotalRunnerCount|NetworkRound\.Instance\??\.TotalRunnerCount"))
                    readers++;
            Assert.AreEqual(1, readers, "only NetworkTestHud reads it");
            string hud = Src("Scripts/Network/NetworkTestHud.cs");
            StringAssert.Contains("round.TotalRunnerCount > 0", hud);
            StringAssert.Contains("InterfaceArt.Number(new Rect(x + labelWidth + gap, row.y + 8, numberWidth, 26), $\"{escaped}/{total}\");", hud);
            Assert.AreEqual(6, Regex.Matches(Src("Scripts/Network/Round/NetworkRound.cs"), @"ServerRpc|ObserversRpc|TargetRpc").Count, "no RPC added (6 before)");
        }
    }
}
