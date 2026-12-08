using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [12-09 V40-D2] 설정 창 '게임 나가기'는 새 종료 로직 없이 Esc 메뉴 '방 나가기'와 같은 확인 창(Confirm.Leave) → 같은 종료 경로
    // (ConfirmAccepted → LanConnector.Leave)를 쓰고, 연결돼 있을 때만 보인다.
    public class LeaveGameButtonTests
    {
        private static string Menu => File.ReadAllText(Path.Combine(Application.dataPath, "Scripts/Network/Settings/SettingsMenu.cs"));

        [Test]
        public void LeaveGame_UsesTheExistingLeaveConfirmation()
        {
            string src = Menu;
            StringAssert.Contains("\"게임 나가기\", 22, () => ShowConfirm(Confirm.Leave))", src);
            Assert.AreEqual(2, Regex.Matches(src, @"ShowConfirm\(Confirm\.Leave\)").Count, "Esc menu '방 나가기' + settings '게임 나가기' — one confirmation");
            Assert.AreEqual(1, Regex.Matches(src, @"target\.Leave\(\)").Count, "one leave path (ConfirmAccepted)");
        }

        [Test]
        public void LeaveGame_OnlyWhileConnected() =>
            StringAssert.Contains("leaveGameButton.SetActive(Connected())", Menu);
    }
}
