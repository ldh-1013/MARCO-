using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Marco.Network.Round;
using Marco.Network.Vision;
using Marco.Network.Voice;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [12-08 V39-A ①] 기획서 §5.2 ⑨ 긴 발화: 대화 크기로 3초 동안 "아~"를 내면 0 / 1.2 / 2.4초에 파문이 나고, 본인 조명은 말하는 동안 계속 켜져 있다.
    // 실제 마이크 경로(MicrophoneVisionController.ProcessFrame, 20 ms 프레임)에 고정 사인파를 넣고, 그 출력(VoiceSamplesReady)을 PlayerVoice와 같은
    // VoicePulseGate에 같은 시각 규칙으로 흘려 발생 시각과 조명 목표값을 기록한다. 값(지속 · 임계 · 밝기)은 읽기만 한다.
    public class VoiceSustainTests
    {
        private const float Frame = .02f;   // FrameSamples 960 @ 48 kHz

        private sealed class Run
        {
            public readonly List<float> Pulses = new();
            public readonly List<VoiceGrade> PulseGrades = new();
            public int Frames, VoiceFrames, LitFrames;
            public readonly StringBuilder Log = new();
        }

        private static MicrophoneVisionController NewController(out GameObject go)
        {
            go = new GameObject("mic-test");
            var mic = go.AddComponent<MicrophoneVisionController>();
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MicrophoneVisionController).GetField("microphoneClip", F).SetValue(mic, AudioClip.Create("t", 48000, 1, 48000, false));
            typeof(MicrophoneVisionController).GetField("microphoneReadBuffer", F).SetValue(mic, new float[960]);
            return mic;
        }

        // segments: (seconds, rms dBFS or NaN for silence)
        private static Run Drive(params (float seconds, float dbfs)[] segments)
        {
            var mic = NewController(out var go);
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
            var process = typeof(MicrophoneVisionController).GetMethod("ProcessFrame", F);
            var buffer = (float[])typeof(MicrophoneVisionController).GetField("microphoneReadBuffer", F).GetValue(mic);
            var radiusField = typeof(MicrophoneVisionController).GetField("targetWorldRadius", F);
            var gate = new VoicePulseGate();
            var run = new Run();
            float now = 0f;
            bool frameVoiced = false;
            mic.VoiceSamplesReady += (_, grade) =>
            {
                frameVoiced = true;
                // PlayerVoice.OnVoiceSamplesReady: the own ring uses the same gate and the grade's own duration.
                float duration = grade == VoiceGrade.Shout ? PulseSpec.ShoutSeconds : grade == VoiceGrade.Talk ? PulseSpec.TalkSeconds : PulseSpec.WhisperSeconds;
                if (gate.ShouldPulse(grade, now, duration)) { run.Pulses.Add(now); run.PulseGrades.Add(grade); }
            };
            try
            {
                int phase = 0;
                foreach (var (seconds, dbfs) in segments)
                {
                    int frames = Mathf.RoundToInt(seconds / Frame);
                    float amplitude = float.IsNaN(dbfs) ? 0f : Mathf.Pow(10f, dbfs / 20f) * Mathf.Sqrt(2f);
                    for (int f = 0; f < frames; f++)
                    {
                        for (int i = 0; i < buffer.Length; i++, phase++) buffer[i] = amplitude * Mathf.Sin(2f * Mathf.PI * 220f * phase / 48000f);
                        frameVoiced = false;
                        process.Invoke(mic, null);
                        run.Frames++;
                        if (frameVoiced) run.VoiceFrames++;
                        if ((float)radiusField.GetValue(mic) > 0f) run.LitFrames++;
                        now += Frame;
                    }
                }
            }
            finally { Object.DestroyImmediate(go); }
            run.Log.Append("pulses at ").Append(string.Join(", ", run.Pulses.ConvertAll(t => t.ToString("0.00")))).Append(" s");
            TestContext.WriteLine(run.Log.ToString() + $" · voice frames {run.VoiceFrames}/{run.Frames} · lit frames {run.LitFrames}/{run.Frames}");
            return run;
        }

        [Test]
        public void ThreeSecondsOfSteadyTalk_PulsesThreeTimes_AndTheLightStaysOn()
        {
            var run = Drive((3f, -22f));
            Assert.AreEqual(3, run.Pulses.Count, run.Log.ToString());
            // the first pulse waits for the 3-frame (60 ms) continuity; the next ones follow the 1.2 s duration
            Assert.AreEqual(.04f, run.Pulses[0], .021f);
            // each re-pulse lands on the first 20 ms frame at or after the previous pulse + 1.2 s (frame-quantised: ≤ 2 frames late)
            for (int i = 1; i < run.Pulses.Count; i++)
                Assert.That(run.Pulses[i] - run.Pulses[i - 1], Is.InRange(PulseSpec.TalkSeconds - .001f, PulseSpec.TalkSeconds + 2 * Frame + .001f), run.Log.ToString());
            Assert.That(run.PulseGrades, Is.All.EqualTo(VoiceGrade.Talk));
            // the own light target is on for every frame after the first one (level > 0 every frame)
            Assert.GreaterOrEqual(run.LitFrames, run.Frames - 1, "light target on while talking");
        }

        [Test]
        public void GradeChange_PulsesAfterTheHeldChange_NotWaitingForTheDuration()
        {
            var run = Drive((.5f, -22f), (1f, -8f));
            Assert.GreaterOrEqual(run.Pulses.Count, 2, run.Log.ToString());
            Assert.AreEqual(VoiceGrade.Talk, run.PulseGrades[0]);
            Assert.AreEqual(VoiceGrade.Shout, run.PulseGrades[1]);
            // shout starts at 0.5 s; §5.2 ⑦ the new grade must hold 0.15 s, well before the talk pulse's 1.2 s end
            Assert.AreEqual(.5f + PulseSpec.VoiceGradeHold, run.Pulses[1], .021f);
        }

        [Test]
        public void StoppingTheVoice_StopsTheRepulses()
        {
            var run = Drive((.5f, -22f), (3f, float.NaN));
            Assert.AreEqual(1, run.Pulses.Count, run.Log.ToString());
        }
    }
}
