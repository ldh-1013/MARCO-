using System;
using System.Reflection;
using Marco.Core.WinCondition;
using Marco.Network.Player;
using Marco.Network.Round;
using UnityEngine;

namespace Marco.Network.Guide
{
    // [12-09 V40-D1 ⑤] 로비 '플레이 가이드'의 글. 숫자는 전부 코드의 정본 상수에서 읽는다(새 수치 없음). 키 이름은 GuideKeys 한 곳에서 오고,
    // GuideKeys의 각 키가 실제 입력 코드에 그대로 있는지는 EditMode 테스트(PlayGuideTests)가 확인한다 — 이 프로젝트에는 키 재설정 계층이 없어서
    // 입력 코드가 키를 바꾸면 테스트가 깨지고 이 표를 같이 고치게 된다.
    public static class GuideKeys
    {
        public const KeyCode Interact = KeyCode.E, ItemUse = KeyCode.G, Clicker = KeyCode.Q, Sprint = KeyCode.LeftShift,
            Dive = KeyCode.LeftControl, Jump = KeyCode.Space, Shout = KeyCode.R, Mute = KeyCode.LeftAlt, Knock = KeyCode.G;
        public const string Attack = "마우스 좌클릭", ClickerAlt = "마우스 우클릭";

        public static string Name(KeyCode key) => key switch
        {
            KeyCode.LeftShift => "Left Shift",
            KeyCode.LeftControl => "Left Ctrl",
            KeyCode.LeftAlt => "Left Alt",
            KeyCode.Space => "Space",
            _ => key.ToString(),
        };
    }

    public static class PlayGuideContent
    {
        public sealed class Page
        {
            public readonly string Title, Body;
            public Page(string title, string body) { Title = title; Body = body; }
        }

        // A private const read by name (the source of truth stays where the rule lives).
        internal static float Const(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return field == null ? float.NaN : Convert.ToSingle(field.GetRawConstantValue());
        }

        private static string N(float value) => float.IsNaN(value) ? "?" : value.ToString("0.#");

        public static Page[] Build(float tagRadius = float.NaN, float tagHalfAngle = float.NaN)
        {
            var config = new WinConditionConfig();
            int valves = Enum.GetValues(typeof(ValveId)).Length;
            string e = GuideKeys.Name(GuideKeys.Interact), g = GuideKeys.Name(GuideKeys.ItemUse), q = GuideKeys.Name(GuideKeys.Clicker);
            string shift = GuideKeys.Name(GuideKeys.Sprint), ctrl = GuideKeys.Name(GuideKeys.Dive), r = GuideKeys.Name(GuideKeys.Shout);
            float bandage = Const(typeof(NetworkRound), "BandageUseSeconds"), treat = Const(typeof(NetworkRound), "TeammateTreatmentSeconds");
            float windup = Const(typeof(PlayerMovement), "ShoutWindupSeconds"), shoutCooldown = Const(typeof(PlayerMovement), "ShoutCooldownSeconds");
            string reach = float.IsNaN(tagRadius) ? "가까이" : $"{N(tagRadius)}m 안";
            string cone = float.IsNaN(tagHalfAngle) ? "앞쪽" : $"정면 ±{N(tagHalfAngle)}°";
            return new[]
            {
                new Page("1. 한 줄 규칙",
                    "말해야 앞이 보이고, 말하면 술래가 듣는다.\n" +
                    $"속삭임 {N(PulseSpec.Whisper)}m · 대화 {N(PulseSpec.Talk)}m · 고함 {N(PulseSpec.Shout)}m — 소리가 클수록 멀리 퍼진다.\n" +
                    "너무 작은 소리는 목소리로 인식되지 않을 수 있다.\n" +
                    $"{GuideKeys.Name(GuideKeys.Mute)}를 누르고 있는 동안은 마이크가 꺼진다."),
                new Page("2. 도망자의 목표",
                    $"밸브 {valves}개 중 {config.ActiveValveCount}개가 매 판 무작위로 활성이 되고, 어느 것이 활성인지는 알려 주지 않는다.\n" +
                    $"활성 밸브 {config.RequiredOpenValveCount}개가 모두 열려 있으면 출구가 열린다.\n" +
                    $"출구 앞에서 {e}를 누르고 있으면 탈출한다."),
                new Page("3. 밸브",
                    $"밸브 앞에서 {e}를 누르고 있으면 돌린다. 돌리는 소리는 {N(PulseSpec.Valve)}m까지 퍼진다(기계 소음 속 밸브는 {N(PulseSpec.ValveAMachine)}m).\n" +
                    $"손을 떼고 {N(config.ValveNoWorkerGraceSeconds)}초가 지나면 진행도가 천천히 줄어든다.\n" +
                    $"열린 밸브도 {N(config.ReflowOpenGraceSeconds)}초가 지나면 역류로 서서히 닫힌다."),
                new Page("4. 술래에게서 도망치기",
                    $"{shift} — 질주. 질주는 스태미나 {N(config.RunnerSprintStaminaSeconds)}초만큼 쓸 수 있다.\n" +
                    "벽을 하나 사이에 둘 때마다 소리가 들리는 거리가 절반이 된다.\n" +
                    $"수영 중 {ctrl} — 잠수. 숨은 {N(PlayerMovement.MaxBreath)}초까지 참을 수 있다.\n" +
                    $"{GuideKeys.Name(GuideKeys.Jump)} — 점프 · 수영장에서 나오기."),
                new Page("5. 아이템",
                    "1 2 3 4 — 아이템 슬롯 선택.\n" +
                    $"붕대(1번): {g}를 {N(bandage)}초 누르고 있으면 목숨이 0.5 회복된다.\n" +
                    $"동료 치료: 다친 동료 앞에서 {e}를 {N(treat)}초 누르고 있으면 목숨이 가득 찬다.\n" +
                    $"찰칵이: {q} 또는 {GuideKeys.ClickerAlt} — {N(ClickerSpec.Radius)}m 안을 섬광으로 밝힌다.\n" +
                    $"오리(3번): {g}를 누르고 조준, 떼면 던진다. 떨어진 곳에서 소리가 난다.\n" +
                    $"소리통(4번): {g}로 녹음 → 설치 → 재생. 줍기는 {e}."),
                new Page("6. 술래",
                    $"{GuideKeys.Attack} — 공격. {reach}, {cone}에 있는 도망자만 맞는다.\n" +
                    $"{r}를 {N(windup)}초 누르고 있으면 외침. 중간에 떼면 취소되고, 준비하는 동안은 움직일 수 없다.\n" +
                    $"외침 쿨다운은 {N(shoutCooldown)}초다."),
                new Page("7. 맞았을 때 · 외침 대응",
                    "첫 적중은 상처다(목숨 1.0). 화면 가장자리가 붉어진다.\n" +
                    $"상처 상태에서는 {N(PulseSpec.MoanPeriod)}초마다 신음이 난다.\n" +
                    $"술래가 외침을 준비하는 {N(windup)}초 안에 {ctrl}로 숨을 참으면 비명을 막을 수 있다.\n" +
                    "상처 상태에서 한 번 더 맞으면 메아리가 된다."),
                new Page("8. 메아리",
                    "잡히거나 탈출하면 메아리가 된다.\n" +
                    $"잡힌 메아리는 {GuideKeys.Name(GuideKeys.Knock)}로 노크할 수 있다(라운드당 {EchoKnockRules.Limit}번). 탈출자는 노크가 없다.\n" +
                    "메아리는 소리를 내지 않아도 주변이 보이고, 말하면 더 밝아진다.\n" +
                    "메아리끼리 대화할 수 있고, 살아있는 도망자와 술래의 목소리도 들린다."),
            };
        }
    }
}
