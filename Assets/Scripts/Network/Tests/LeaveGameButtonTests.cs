using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    public class LeaveGameButtonTests
    {
        private static string Menu => File.ReadAllText(Path.Combine(Application.dataPath, "Scripts/Network/Settings/SettingsMenu.cs"));

        [Test]
        public void LeaveGame_OnlyAvailableFromEscapeMenu()
        {
            string src = Menu;
            StringAssert.DoesNotContain("\"게임 나가기\"", src);
            StringAssert.Contains("\"방 나가기\", 26, () => ShowConfirm(Confirm.Leave)", src);
            Assert.AreEqual(1, Regex.Matches(src, @"ShowConfirm\(Confirm\.Leave\)").Count);
            Assert.AreEqual(1, Regex.Matches(src, @"target\.Leave\(\)").Count);
        }
    }
}
