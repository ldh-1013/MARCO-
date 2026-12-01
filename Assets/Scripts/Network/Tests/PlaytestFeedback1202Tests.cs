using System.IO;
using System.Text.RegularExpressions;
using Marco.Core.WinCondition;
using Marco.Network.Player;
using Marco.Network.Voice;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // 2026-12-02 플레이테스트 피드백 반영 (A 밸런스 · B 음성 라우팅 · E 이동 방향).
    public class PlaytestFeedback1202Tests
    {
        private static string Src(string relative) => File.ReadAllText(Path.Combine(Application.dataPath, relative));

        // ---- A. 밸런스: 기본 수치는 그대로, 술래 배율만 곱한다 ----

        [Test]
        public void SeekerBalance_BaseValuesUntouched_MultipliersAreTheNewTestValues()
        {
            string round = Src("Scripts/Network/Round/NetworkRound.cs");
            StringAssert.Contains("private float tagHitCooldown = 2.5f;", round);
            StringAssert.Contains("private float tagMissCooldown = 1.5f;", round);
            StringAssert.Contains("private float seekerSpeedMultiplier = 1.275f;", round);
            StringAssert.Contains("private float seekerAttackCooldownMultiplier = 0.6f;", round);
            StringAssert.Contains("public float TagHitCooldown => tagHitCooldown * seekerAttackCooldownMultiplier;", round);
            StringAssert.Contains("public float TagMissCooldown => tagMissCooldown * seekerAttackCooldownMultiplier;", round);
            // the server's own cooldown reads the same properties the client HUD reads
            StringAssert.Contains("Time.time + (result == SwingResult.Missed ? TagMissCooldown : TagHitCooldown)", round);
            var config = new WinConditionConfig();
            Assert.AreEqual(5f, config.SeekerBaseMoveSpeed, 1e-4f);
            Assert.AreEqual(3.5f, config.SeekerSneakSpeed, 1e-4f);
            Assert.AreEqual(5f, config.RunnerWalkSpeed, 1e-4f, "Runner values untouched");
            Assert.AreEqual(7.5f, config.RunnerSprintSpeed, 1e-4f, "Runner values untouched");
            Assert.AreEqual(5f, config.RunnerSprintStaminaSeconds, 1e-4f, "Runner values untouched");
        }

        [Test]
        public void SeekerSpeedMultiplier_AppliesToSeekersOnly_InMovementAndSwimming()
        {
            StringAssert.Contains("player.Role == PlayerRole.Seeker && NetworkRound.Instance != null) speed *= NetworkRound.Instance.SeekerSpeedMultiplier;", Src("Scripts/Network/Player/PlayerMovement.cs"));
            StringAssert.Contains("else if (player.Role == PlayerRole.Seeker && NetworkRound.Instance != null)", Src("Scripts/Network/Player/PlayerMovement.Swimming.cs"));
        }

        [Test]
        public void SeekerFootstepGrade_KeepsTheSameGaits()
        {
            // 살금 3.5 × 1.275 = 4.4625 must stay a walk step: the threshold scales with the round's multiplier (no round here → 1).
            Assert.IsFalse(Marco.Network.Vision.MovementPulseClock.IsFastMovement(PlayerRole.Seeker, 3.5f, false));
            Assert.IsTrue(Marco.Network.Vision.MovementPulseClock.IsFastMovement(PlayerRole.Seeker, 5.4f, false));
            Assert.IsTrue(Marco.Network.Vision.MovementPulseClock.IsFastMovement(PlayerRole.Runner, 7.5f, false));
            StringAssert.Contains("SeekerFastSpeed * SeekerScale", Src("Scripts/Network/Vision/MovementPulseClock.cs"));
        }

        // ---- B. 음성 라우팅 표 전체 (듣는 사람 × 말하는 사람) ----

        [TestCase(PlayerStatus.Alive, PlayerStatus.Alive, true)]
        [TestCase(PlayerStatus.Alive, PlayerStatus.Escaped, false)]
        [TestCase(PlayerStatus.Alive, PlayerStatus.Tagged, false)]
        [TestCase(PlayerStatus.Escaped, PlayerStatus.Alive, true)]
        [TestCase(PlayerStatus.Escaped, PlayerStatus.Escaped, true)]
        [TestCase(PlayerStatus.Escaped, PlayerStatus.Tagged, true)]
        [TestCase(PlayerStatus.Tagged, PlayerStatus.Alive, true)]
        [TestCase(PlayerStatus.Tagged, PlayerStatus.Escaped, true)]
        [TestCase(PlayerStatus.Tagged, PlayerStatus.Tagged, true)]
        [TestCase(PlayerStatus.Spectating, PlayerStatus.Alive, true)]
        [TestCase(PlayerStatus.Alive, PlayerStatus.Spectating, false)]
        public void VoiceTable_ListenerHearsSpeaker(PlayerStatus listener, PlayerStatus speaker, bool expected)
        {
            bool heard = VoiceRouting.ChannelsConnect(VoiceRouting.ChannelOfStatus(speaker), VoiceRouting.ChannelOfStatus(listener), echoHearsAlive: true);
            Assert.AreEqual(expected, heard, listener + " hears " + speaker);
        }

        [Test]
        public void VoiceTable_EscapeeAndDeadEcho_FollowTheSamePath()
        {
            foreach (var speaker in new[] { PlayerStatus.Alive, PlayerStatus.Escaped, PlayerStatus.Tagged })
                Assert.AreEqual(
                    VoiceRouting.ChannelsConnect(VoiceRouting.ChannelOfStatus(speaker), VoiceRouting.ChannelOfStatus(PlayerStatus.Escaped), true),
                    VoiceRouting.ChannelsConnect(VoiceRouting.ChannelOfStatus(speaker), VoiceRouting.ChannelOfStatus(PlayerStatus.Tagged), true));
            Assert.AreEqual(VoiceRouting.ChannelOfStatus(PlayerStatus.Escaped), VoiceRouting.ChannelOfStatus(PlayerStatus.Tagged));
        }

        [Test]
        public void VoiceTable_SwitchOff_RestoresTheOldRule()
        {
            Assert.IsFalse(VoiceRouting.ChannelsConnect(VoiceChannel.Game, VoiceChannel.Echo, echoHearsAlive: false));
            Assert.IsTrue(VoiceRouting.ChannelsConnect(VoiceChannel.Echo, VoiceChannel.Echo, echoHearsAlive: false));
        }

        [Test]
        public void VoiceServer_SendsAudioToEchoListeners_NotOnlyPulses()
        {
            string src = Src("Scripts/Network/Voice/PlayerVoice.cs");
            StringAssert.Contains("else if (routing.EchoHearsAliveVoice)", src);
            Assert.GreaterOrEqual(Regex.Matches(src, @"PlayVoiceTarget\(listener\.Owner").Count, 3, "alive listener + echo listener + non-pool path");
        }

        // ---- E. 이동 방향 ----

        [Test]
        public void MoveInput_Planar_IgnoresPitchAndRoll()
        {
            var body = new GameObject("tilted").transform;
            try
            {
                body.rotation = Quaternion.Euler(35f, 40f, 25f);
                Vector3 dir = MoveInput.Planar(body, 1f, 0f);
                Assert.AreEqual(0f, dir.y, 1e-5f, "never leaves the horizontal plane");
                Assert.AreEqual(1f, dir.magnitude, 1e-4f, "W alone is a unit step");
                Vector3 yawOnly = Quaternion.Euler(0f, 40f, 0f) * Vector3.forward;
                Assert.AreEqual(1f, Vector3.Dot(dir, yawOnly), 1e-3f, "same as the yaw-only forward");
                Assert.AreEqual(1f, MoveInput.Planar(body, 1f, 1f).magnitude, 1e-4f, "diagonal keys are clamped to 1");
            }
            finally { Object.DestroyImmediate(body.gameObject); }
        }

        [Test]
        public void MovementReadsKeyboardAxesOnly()
        {
            foreach (var file in new[] { "Scripts/Network/Player/PlayerMovement.cs", "Scripts/Network/Player/PlayerMovement.Swimming.cs" })
            {
                string text = Src(file);
                Assert.IsFalse(text.Contains("GetAxisRaw(\"Horizontal\")") || text.Contains("GetAxisRaw(\"Vertical\")"),
                    file + " must not read the joystick-sharing axes");
            }
            Assert.IsFalse(MoveInput.AllowJoystickAxes);
        }
    }
}
