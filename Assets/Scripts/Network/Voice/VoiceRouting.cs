using System;
using Marco.Core.WinCondition;
using Marco.Network.Player;
using Marco.Network.Round;
using UnityEngine;

namespace Marco.Network.Voice
{
    // Microphone loudness grade (기획서 5.1): whisper −50~−30, talk −30~−15, shout −15 dBFS and up.
    public enum VoiceGrade : byte { Whisper, Talk, Shout }

    // 기획서 13.2 (11-10): two in-round channels, nothing crossing — Game (alive Runners · Seeker,
    // proximity) and Echo (eliminated Echoes, escapees, mid-round joiners). Before the round and
    // once the result is decided everyone talks together (6.3 결과 화면 전원 합류).
    public enum VoiceChannel : byte { Everyone, Game, Echo }

    // Server-side rule for "does this listener hear that speaker". Values are tuned on the
    // player prefab's PlayerVoice; the server uses its own copy.
    [Serializable]
    public sealed class VoiceRouting
    {
        // Grade radii and the Seeker's ×1.2 (부록 A [소리 등급] · 기획서 5.7) come from PulseSpec — one place.
        // 기획서 5.6: each wall between them halves the radius (PulseSpec.WallOcclusion).
        // What counts as a wall. Everything until the map gets a SoundBlocking layer
        // (walls and locker rows only); until then furniture blocks voice too.
        [SerializeField] private LayerMask occluders = ~0;

        // [12-02 플레이테스트 B] 메아리(탈출자 · 죽은 메아리 · 난입자)는 살아있는 도망자와 술래의 목소리를 듣는다. 거꾸로 살아있는 쪽은 메아리
        // 목소리를 듣지 못한다. 끄면 예전 동작(메아리는 파문만 보고 소리는 못 들음).
        [SerializeField] private bool echoHearsAliveVoice = true;
        // 살아있는 목소리를 듣는 메아리의 음량 하한(0~1): 거리 감쇠로 소리가 0이 되어 "안 들림"이 되지 않게 한다.
        [SerializeField, Range(0f, 1f)] private float echoAliveVoiceMinGain = 0.3f;
        public bool EchoHearsAliveVoice => echoHearsAliveVoice;
        public float EchoAliveVoiceMinGain => echoAliveVoiceMinGain;

        private readonly Marco.Network.Audio.SoundWorld waterWorld = new();
        private readonly RaycastHit[] hits = new RaycastHit[16];

        public static VoiceChannel ChannelOf(NetworkPlayer player)
        {
            var round = NetworkRound.Instance;
            if (round == null || round.Mode == RoundMode.NotStarted || round.Result != RoundResult.InProgress)
                return VoiceChannel.Everyone;
            return ChannelOfStatus(player.Status);
        }

        // 탈출자(Escaped) · 죽은 메아리(Tagged) · 난입자(Spectating)는 같은 Echo 채널 — 코드 경로가 하나다.
        public static VoiceChannel ChannelOfStatus(PlayerStatus status) =>
            status == PlayerStatus.Alive ? VoiceChannel.Game : VoiceChannel.Echo;   // tagged, escaped, joined mid-round (13.2 ②, 11-10)

        // The whole routing table (round in progress): the same channel hears itself; an Echo also hears the Game channel
        // (alive Runners and the Seeker); the Game channel never hears an Echo.
        public static bool ChannelsConnect(VoiceChannel speaker, VoiceChannel listener, bool echoHearsAlive) =>
            speaker == listener || (echoHearsAlive && speaker == VoiceChannel.Game && listener == VoiceChannel.Echo);

        // radius > 0: proximity (play in 3D up to that distance); 0: channel-wide (play in 2D).
        public bool TryGetHearing(NetworkPlayer speaker, NetworkPlayer listener, VoiceGrade grade, out float radius)
        {
            radius = 0f;
            var channel = ChannelOf(speaker);
            var listenerChannel = ChannelOf(listener);
            if (!ChannelsConnect(channel, listenerChannel, echoHearsAliveVoice)) return false;
            if (channel != VoiceChannel.Game || listenerChannel != VoiceChannel.Game) return true;   // channel-wide (2D), also Game → Echo

            radius = grade switch
            {
                VoiceGrade.Whisper => Round.PulseSpec.Whisper,
                VoiceGrade.Talk => Round.PulseSpec.Talk,
                _ => Round.PulseSpec.Shout,
            };
            if (listener.Role == PlayerRole.Seeker) radius *= Round.PulseSpec.SeekerHearing;
            Vector3 from = speaker.transform.position, to = listener.transform.position;
            if (speaker.TryGetComponent<PlayerMovement>(out var speakerMovement)) from.y = speakerMovement.WaterEyeHeight;
            if (listener.TryGetComponent<PlayerMovement>(out var listenerMovement)) to.y = listenerMovement.WaterEyeHeight;
            float distance = Vector3.Distance(from, to);
            if (distance > radius) return false;
            radius *= Mathf.Pow(Round.PulseSpec.WallOcclusion, CountWalls(from, to, distance));
            radius *= Mathf.Pow(Round.PulseSpec.WaterOcclusion, waterWorld.WaterSurfaceCrossings(from, to));
            return distance <= radius;
        }

        // Players' own CharacterControllers are not walls.
        private int CountWalls(Vector3 from, Vector3 to, float distance)
        {
            if (distance <= 0.001f) return 0;
            int count = Physics.RaycastNonAlloc(from, (to - from) / distance, hits, distance, occluders, QueryTriggerInteraction.Ignore);
            int walls = 0;
            for (int i = 0; i < count; i++)
                if (hits[i].collider.GetComponentInParent<NetworkPlayer>() == null) walls++;
            return walls;
        }
    }
}
