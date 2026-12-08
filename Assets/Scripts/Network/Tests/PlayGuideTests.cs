using System.IO;
using Marco.Network.Guide;
using Marco.Network.Round;
using Marco.Network.Voice;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [12-09 V40-D1] 플레이 가이드 · 안내 문구 · 마이크 미터 · 플레이어 음량 — 순수 로직.
    public class PlayGuideTests
    {
        private static string Src(string relative) => File.ReadAllText(Path.Combine(Application.dataPath, relative));

        // No rebinding layer exists: the guide's key table must match the keys the input code actually reads.
        [Test]
        public void GuideKeys_MatchTheInputCode()
        {
            string interactor = Src("Scripts/Network/Player/PlayerInteractor.cs") + Src("Scripts/Network/Player/PlayerInteractor.SoundCan.cs");
            string movement = Src("Scripts/Network/Player/PlayerMovement.cs") + Src("Scripts/Network/Player/PlayerMovement.Swimming.cs");
            string shout = Src("Scripts/Network/Player/PlayerMovement.Shout.cs");
            string mic = Src("Scripts/Network/Vision/MicrophoneVisionController.cs");
            StringAssert.Contains("KeyCode." + GuideKeys.Interact, interactor);
            StringAssert.Contains("KeyCode." + GuideKeys.ItemUse, interactor);
            StringAssert.Contains("KeyCode." + GuideKeys.Knock, interactor);
            StringAssert.Contains("KeyCode." + GuideKeys.Clicker, interactor);
            StringAssert.Contains("Input.GetMouseButtonDown(1)", interactor);   // ClickerAlt
            StringAssert.Contains("Input.GetMouseButtonDown(0)", interactor);   // Attack
            StringAssert.Contains("KeyCode." + GuideKeys.Sprint, movement);
            StringAssert.Contains("KeyCode." + GuideKeys.Jump, movement);
            StringAssert.Contains("KeyCode." + GuideKeys.Dive, movement);
            StringAssert.Contains("KeyCode." + GuideKeys.Shout, shout);
            StringAssert.Contains("KeyCode." + GuideKeys.Dive, shout);            // breath hold against the scream
            StringAssert.Contains("KeyCode." + GuideKeys.Mute, mic);
        }

        [Test]
        public void Pages_EightPages_ShortBodies_NumbersFromTheSources()
        {
            var pages = PlayGuideContent.Build(1.6f, 45f);
            Assert.AreEqual(8, pages.Length);
            foreach (var p in pages)
                Assert.LessOrEqual(p.Body.Split('\n').Length, 7, p.Title);
            string all = string.Join("\n", System.Array.ConvertAll(pages, p => p.Body));
            StringAssert.DoesNotContain("?", all, "every constant was found");
            StringAssert.Contains($"속삭임 {PulseSpec.Whisper:0.#}m · 대화 {PulseSpec.Talk:0.#}m · 고함 {PulseSpec.Shout:0.#}m", all);
            StringAssert.Contains("밸브 5개 중 3개", all);
            StringAssert.Contains("1.6m 안, 정면 ±45°", all);
            StringAssert.Contains("R를 1초", all);
            StringAssert.Contains("45초", all);
            StringAssert.Contains("6초 누르고", all);
            StringAssert.Contains("9초 누르고", all);
            StringAssert.Contains($"라운드당 {EchoKnockRules.Limit}번", all);
            StringAssert.Contains("14초", all);
        }

        [Test]
        public void MicZones_FollowTheGradeRule()
        {
            var plain = MicGuide.Boundaries(db => MicCalibration.Grade(db, 0f, -50f));
            Assert.AreEqual(-50f, plain[0], 1e-3f);
            Assert.AreEqual(PulseSpec.TalkDbfs, plain[1], 1e-3f);
            Assert.AreEqual(PulseSpec.ShoutDbfs, plain[2], 1e-3f);
            var raised = MicGuide.Boundaries(db => MicCalibration.Grade(db, 5f, -50f));   // offset +5: Talk / Shout 5 dB lower, silence unchanged
            Assert.AreEqual(-50f, raised[0], 1e-3f);
            Assert.AreEqual(PulseSpec.TalkDbfs - 5f, raised[1], 1e-3f);
            Assert.AreEqual(PulseSpec.ShoutDbfs - 5f, raised[2], 1e-3f);
        }

        [Test]
        public void CalibrationText_SignAndDirection()
        {
            Assert.AreEqual("조정 없이 기본값을 사용해요", MicGuide.CalibrationResultText(.3f));
            StringAssert.Contains("6 dB 낮췄어요", MicGuide.CalibrationResultText(6f));
            StringAssert.Contains("4 dB 높였어요", MicGuide.CalibrationResultText(-4f));
        }

        [Test]
        public void VoiceVolumes_SplitBetweenSourceAndSamples_SessionOnly()
        {
            VoiceVolumes.Clear();
            Assert.AreEqual(1f, VoiceVolumes.For(7));
            VoiceVolumes.Set(7, 1.5f);
            Assert.AreEqual(1f, VoiceVolumes.SourcePart(VoiceVolumes.For(7)));
            Assert.AreEqual(1.5f, VoiceVolumes.SampleBoost(VoiceVolumes.For(7)));
            VoiceVolumes.Set(7, .4f);
            Assert.AreEqual(.4f, VoiceVolumes.SourcePart(.4f));
            Assert.AreEqual(1f, VoiceVolumes.SampleBoost(.4f));
            VoiceVolumes.Set(7, 5f);
            Assert.AreEqual(VoiceVolumes.Max, VoiceVolumes.For(7));
            VoiceVolumes.Clear();
            StringAssert.DoesNotContain("PlayerPrefs", Src("Scripts/Network/Guide/PlayGuidePanel.cs"), "no saved data");
        }

        [Test]
        public void HintTexts_UseTheKeyTable()
        {
            Assert.AreEqual("[E] 누르고 있기 · 밸브 돌리기", ValveHint.Text);
            StringAssert.Contains("코드 복사", RoomCodeHint.Text(true));
            StringAssert.Contains("IP 복사", RoomCodeHint.Text(false));
        }
    }
}
