using System;
using System.Collections.Generic;
using FishNet.Component.Spawning;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using Marco.Network.Character;
using Marco.Core.WinCondition;
using Marco.Network.Escape;
using Marco.Network.Map;
using Marco.Network.Player;
using Marco.Network.Roles;
using Marco.Network.Valves;
using Marco.Network.Vision;
using UnityEngine;

namespace Marco.Network.Round
{
    // Rejected: not the Seeker, no round, or still cooling down (no swing is played).
    // Wounded: first hit at full lives (2.0 → 1.0). Echoed: hit below full lives → Echo (기획서 3.3-1).
    public enum SwingResult : byte { Rejected, Missed, Wounded, Echoed }

    // ValvesOnly: fewer than 2 Runners (RoundState only supports 2~5), so only board.Tick runs.
    // Escape and tagging still work there, but no result is ever decided.
    public enum RoundMode : byte { NotStarted, ValvesOnly, Full }

    // Server reply to a valve press. NeedsDive is decided before the active set is consulted and is
    // the same for B and E whether active or not, so it never reveals which valves are active.
    public enum ValveWorkReply : byte { Accepted, Jammed, NeedsDive }

    // No "active" flag: the active set stays on the server (기획서 6.1-0 · 14.3 ValveActivated, 10-26).
    // Inactive valves simply stay Closed at 0, like an untouched active one.
    public struct ValveSnapshot
    {
        public ValveStatus Status;
        public float Progress;
    }

    // Scene object. The server assembles WinCondition (INTERFACES.md §0), ticks it and validates
    // valve / drain / escape / tag requests; clients only read the synced snapshot.
    public sealed partial class NetworkRound : NetworkBehaviour
    {
        private const int ValveCount = 5;
        private const float ProgressSyncEpsilon = 0.001f;
        private const float BandageUseSeconds = 6f;
        private const float TeammateTreatmentSeconds = 9f;
        private const float HealingProgressSyncSeconds = 0.1f;
        private const float ClickerRespawnSeconds = 120f;
        private const float ClickerVisibilityRadius = ClickerSpec.Radius;   // 부록 A [아이템]
        private const float ClickerPickupRange = 1.5f;
        // One each in the four diagram regions: lobby, 2F lobby, dock, main pool hall.
        private static readonly Vector3[] ClickerSpawnPoints =
        {
            new(44.5f, 0f, 2.5f),  // 로비 · 안내데스크
            new(33f, 3.5f, 18f),   // 2층 관람 로비
            new(50f, 0f, 60f),     // 하역장
            new(1f, 0f, 58f),      // 메인 풀 홀 북서 모서리
        };
        // Map coordinates (x, height, z) from docs/맵설계.md §9.1. The nine fixed pickups
        // match the map diagram: AID 2, main pool hall 2, staff corridor 1, both changing rooms 1,
        // lobby 1, and second-floor spectator lobby 1.
        private static readonly Vector3[] BandageSpawnPoints =
        {
            new(2f, 0f, 21.5f),   // 구조 · 응급실 남쪽
            new(2f, 0f, 29f),     // 구조 · 응급실 북쪽
            new(1f, 0f, 52f),     // 메인 풀 홀 서측
            new(29f, 0f, 60.5f),  // 메인 풀 홀 북측
            new(49f, 0f, 44.5f),  // 직원 통로
            new(16.5f, 0f, 16f),  // 남 탈의실
            new(38.5f, 0f, 16f),  // 여 탈의실
            new(37f, 0f, 6.5f),   // 로비
            new(44f, 3.5f, 24f),  // 2층 관람 로비
        };

        private sealed class HealingChannel
        {
            public int ActorId;
            public int PatientId;
            public bool IsBandage;
            public float Duration;
            public float Elapsed;
            public double StartedAt;
            public double SyncAt;
            public Vector3 ActorStart;
            public Vector3 PatientStart;
            public bool PatientWasCrouching;
        }

        public static NetworkRound Instance { get; private set; }

        [SerializeField] private float interactRange = 2f;
        [Header("Tag (기획서 3.1-2 · 부록 A [태그 판정])")]
        // [수정] Client attack range is derived from the base range and multiplier.
        [SerializeField] private float tagBaseRadius = 1.6f;
        // [추가] Keep the hunter attack range adjustable without changing the character scale.
        [SerializeField] private float tagRangeMultiplier = 1f;
        // Server re-check allowance on top of TagRadius (기획서 3.1-2 · 부록 A [태그 판정]): movement is owner-authoritative,
        // so a sprinting Runner (7.5 m/s × 100 ms round trip ≈ 0.75 m) has moved on by the time the swing arrives.
        // Kept as "radius + allowance" so changing the radius keeps the same latency margin.
        [SerializeField] private float tagServerTolerance = .8f;
        // Half of the horizontal cone in front of the Seeker.
        [SerializeField] private float tagHalfAngle = 45f;
        [SerializeField] private float tagHitCooldown = 2.5f;
        [SerializeField] private float tagMissCooldown = 1.5f;
        // [12-02 플레이테스트 A · 테스트용 확정 수치 — 인스펙터에서 바로 다시 조정] 술래 이동속도(걷기 · 질주 · 살금 · 수영 전부)와
        // 공격 재사용 대기(명중 · 빗나감)에 곱하는 배율. 기본 수치(위 · WinConditionConfig)는 그대로 두고 배율만 곱하므로
        // 서버(nextTagTimes) · 클라이언트(쿨다운 HUD · 입력 잠금) · 발소리 등급 임계값이 같은 값을 읽는다. 도망자 수치에는 닿지 않는다.
        [SerializeField, Min(0.1f)] private float seekerSpeedMultiplier = 1.275f;
        [SerializeField, Min(0.05f)] private float seekerAttackCooldownMultiplier = 0.6f;
        // [12-02 플레이테스트 D · 테스트용] 출구(탈출 상자) 안에서 E를 이만큼 계속 눌러야 탈출한다. 서버가 시작 시각부터 재서 확정한다.
        [SerializeField, Min(0.1f)] private float escapeHoldSeconds = 3f;

        [Header("Runner lives (기획서 3.3-1 · 부록 A [도망자 체력])")]
        // Lives move in 0.5 steps and travel as "halves" (2.0 = 4) to avoid float comparisons (14.3).
        [SerializeField] private float startLives = 2f;
        [SerializeField] private float woundedLives = 1f;
        // Recovering (between wounded and full, i.e. 1.5) moves this much slower.
        [SerializeField, Range(0, 0.24f)] private float recoveringSpeedPenalty = 0.15f;
        // Design value is 90 s; lower it in the inspector to test the phase timeout quickly.
        [SerializeField] private float lastSurvivorPhaseSeconds = 90f;
        // GamePoints marker the Seeker is moved to when a round starts.
        [SerializeField] private string seekerSpawnPoint = "SpawnPoint_4";
        // Valve reaching Open: map-wide 2D for everyone, no position, no pulse (기획서 6.1 · 부록 A [밸브], 10-26).
        // Asset not made yet — while empty the cue is only logged.
        [SerializeField] private AudioClip valveOpenedClip;
        // Sudden death low drone from 2:00 left (기획서 6.2-1): presentation only, each client plays it from the
        // synced remaining time. P4 owns the real cue (14.2) — while empty it is only logged.
        [SerializeField] private AudioClip suddenDeathDroneClip;
        [SerializeField] private GameObject bandagePickupModel;
        [SerializeField] private Material bandagePickupMaterial;
        [SerializeField] private GameObject clickerPickupModel;

        // Index = (int)ValveId.
        private readonly SyncList<ValveSnapshot> valveStates = new();
        private readonly SyncList<bool> bandagePickupStates = new();
        private readonly SyncList<bool> clickerPickupStates = new();
        private readonly SyncVar<RoundMode> mode = new();
        private readonly SyncVar<bool> gateOpen = new();
        private readonly SyncVar<RoundResult> result = new();
        private readonly SyncVar<float> remainingSeconds = new();
        private readonly SyncVar<int> escapedCount = new();
        private readonly SyncVar<int> escapeRequiredCount = new();
        private readonly SyncVar<int> totalRunnerCount = new();
        private readonly SyncVar<bool> lastSurvivorPhase = new();
        private readonly SyncVar<float> lastSurvivorRemainingSeconds = new();
        private readonly SyncVar<bool> hasDrainHatch = new();
        private readonly SyncVar<DrainHatchId> activeDrainHatch = new();
        private readonly SyncVar<float> drainHatchProgress = new();
        // Set once at 1:00 left and kept until the round is reset (기획서 6.2-1).
        private readonly SyncVar<bool> seekerSpeedBoosted = new();
        // Fixed for the round from the connected player count at round start (기획서 6.2).
        private readonly SyncVar<float> seekerPopulationSpeedMultiplier = new();
        // Round start order (기획서 부록 A [라운드 시작], 10-26). Movement is client-authoritative, so the
        // owners read these to lock input; the server rejects interactions from its own schedule below.
        private readonly SyncVar<RoundStartPhase> startPhase = new();
        private readonly SyncVar<float> startPhaseRemainingSeconds = new();

        private readonly Dictionary<int, float> nextTagTimes = new();
        private readonly Dictionary<int, HealingChannel> healingChannels = new();
        private readonly List<int> healingChannelIds = new();
        private readonly RaycastHit[] treatmentPathHits = new RaycastHit[32];
        // Server only (기획서 14.2): never in a SyncVar, sent to the owner alone. Missing = full.
        private readonly Dictionary<int, int> runnerHalves = new();
        private readonly Dictionary<int, int> bandageCounts = new();
        private readonly Dictionary<int, bool> clickerHoldings = new();
        private readonly Dictionary<int, float> clickerRespawnTimes = new();
        private readonly List<Vector3> bandagePositions = new();
        private readonly HashSet<int> resolvedBandageSpawns = new();
        private readonly List<Transform> bandageViews = new();
        private readonly List<Transform> clickerViews = new();
        private Material bandageWrapMaterial, bandageMarkMaterial;
        private Material clickerMaterial;
        private bool clientStarted;
        private NetworkPlayerRoster roster;
        private ValveBoard board;
        private Gate gate;
        private ValveInteractionService valves;
        private RoundState round;
        private DrainHatchInteractionService drains;
        private AudioSource valveOpenedSource;
        private AudioSource suddenDeathDroneSource;
        private bool suddenDeathDronePlaying;
        private const float EndDroneFadeSeconds = 10f;
        internal bool IsEndDronePhase => Mode == RoundMode.Full && Result == RoundResult.InProgress &&
            RemainingSeconds > 0f && RemainingSeconds <= DefaultConfig.SuddenDeathDroneRemainingSeconds;
        internal float EndDroneBlend => IsEndDronePhase
            ? Mathf.Clamp01((DefaultConfig.SuddenDeathDroneRemainingSeconds - RemainingSeconds) / EndDroneFadeSeconds)
            : 0f;
        private static readonly WinConditionConfig DefaultConfig = new();
        private static readonly int RequiredOpenValves = DefaultConfig.RequiredOpenValveCount;
        // Lives across rounds; ResetRound puts it back to 0 s (role reveal start).
        private readonly RoundStartSchedule startSchedule = new(DefaultConfig);

        public float InteractRange => interactRange;
        public float ClickerInteractRange => ClickerPickupRange;
        // [수정] This one value is shared by the local attack check and server re-check.
        public float TagRadius => tagBaseRadius * tagRangeMultiplier;
        public float TagHitCooldown => tagHitCooldown * seekerAttackCooldownMultiplier;
        public float TagMissCooldown => tagMissCooldown * seekerAttackCooldownMultiplier;
        public float SeekerSpeedMultiplier => seekerSpeedMultiplier;
        public float EscapeHoldSeconds => escapeHoldSeconds;
        public bool HasBandageCapacity(NetworkPlayer player) => player != null && player.BandageCount < MaxBandages;
        public int FullHalves => Mathf.RoundToInt(startLives * 2);
        private int WoundedHalves => Mathf.RoundToInt(woundedLives * 2);

        // Only the recovering 1.5-life state is slowed; wounded 1.0-life runners keep speed.
        public float SpeedMultiplierFor(int halves) =>
            halves == WoundedHalves + 1 ? 1 - recoveringSpeedPenalty : 1;

        public WinConditionConfig MovementConfig => DefaultConfig;
        public float SeekerChaseSpeed => DefaultConfig.SeekerBaseMoveSpeed *
            (seekerPopulationSpeedMultiplier.Value > 0f
                ? seekerPopulationSpeedMultiplier.Value
                : DefaultConfig.GetSeekerPopulationSpeedMultiplier(NetworkPlayer.All.Count));

        // Owner side: sudden death +5% for the Seeker once the server has applied it (기획서 6.2-1, multiplied).
        public float SeekerSpeedMultiplierFor(PlayerRole role) =>
            role == PlayerRole.Seeker && seekerSpeedBoosted.Value ? DefaultConfig.SuddenDeathSeekerSpeedMultiplier : 1;
        public bool IsSurfaceSwimming(NetworkPlayer player)
        {
            if (!SoundMap || player == null) return false;
            soundWorld ??= new Marco.Network.Audio.SoundWorld();
            return soundWorld.WaterState(player, out _) == 1;
        }
        public RoundMode Mode => mode.Value;
        public bool GateOpen => gateOpen.Value;
        public RoundResult Result => result.Value;
        public float RemainingSeconds => remainingSeconds.Value;
        public int EscapedCount => escapedCount.Value;
        public int EscapeRequiredCount => escapeRequiredCount.Value;
        public int TotalRunnerCount => totalRunnerCount.Value;
        public bool InLastSurvivorPhase => lastSurvivorPhase.Value;
        public float LastSurvivorRemainingSeconds => lastSurvivorRemainingSeconds.Value;
        public float DrainHatchProgress => drainHatchProgress.Value;
        public RoundStartPhase StartPhase => startPhase.Value;
        // Seconds until the current start phase ends: InGame start during RoleReveal, Seeker release during SeekerHold.
        public float StartPhaseRemainingSeconds => startPhaseRemainingSeconds.Value;

        // Owner side: no moving, jumping, crouching or sprinting while locked; looking around stays free.
        // The lobby (no round) never locks.
        public bool IsStartLocked(PlayerRole role) =>
            mode.Value != RoundMode.NotStarted && RoundStartSchedule.IsMovementLocked(startPhase.Value, role);

        public bool TryGetValveState(ValveId id, out ValveSnapshot state)
        {
            int index = (int)id;
            state = index < valveStates.Count ? valveStates[index] : default;
            return index < valveStates.Count;
        }

        // What clients may know: how many valves are open, never which ones are active (기획서 12.4 · 6.1-0).
        public int OpenValveCount
        {
            get
            {
                int count = 0;
                foreach (var state in valveStates)
                    if (state.Status == ValveStatus.Open) count++;
                return count;
            }
        }

        public int RequiredOpenValveCount => RequiredOpenValves;

        public bool TryGetActiveDrainHatch(out DrainHatchId id)
        {
            id = activeDrainHatch.Value;
            return hasDrainHatch.Value;
        }

        private void Awake()
        {
            Instance = this;
            Debug.Log($"[MARCO][Round] Awake (scene object '{name}')");
        }

        public override void OnStartNetwork()
        {
            base.OnStartNetwork();
            Debug.Log($"[MARCO][Round] OnStartNetwork (ObjectId {ObjectId})");
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            clientStarted = true;
            StartAudioClient();
            if (SoundMap && suddenDeathDroneClip == null)
                suddenDeathDroneClip = Resources.Load<AudioClip>("MarcoSound/EndDrone");
            EnsureBandageViews();
            EnsureClickerViews();
            Debug.Log($"[MARCO][Round] OnStartClient (mode {mode.Value})");
        }

        public override void OnStopClient()
        {
            base.OnStopClient();
            clientStarted = false;
            StopAudioClient();
            suddenDeathDronePlaying = false;
            if (suddenDeathDroneSource != null) suddenDeathDroneSource.Stop();
            ClearBandageViews();
            ClearClickerViews();
            ClearDecoyViews();
            ClearSoundCanViews();
        }

        private void Update()
        {
            if (IsServerInitialized)
            {
                TickHealingChannels();
                TickAudioServer();
                TickDecoysServer();
                TickSoundCansServer();
                TickAwardsServer();
            }
            if (IsServerInitialized) TickClickerRespawns();
            // The map's GamePoints can finish registering after the network scene object starts.
            // Retry on the server and make any late-resolved pickups available for this round.
            if (IsServerInitialized && mode.Value != RoundMode.NotStarted)
            {
                ResolveBandagePositions();
                while (bandagePickupStates.Count < bandagePositions.Count)
                    bandagePickupStates.Add(true);
            }
            if (!clientStarted) return;
            UpdateSuddenDeathDrone();
            UpdateDecoyViews();
            UpdateSoundCanViews();
            UpdateResultScreenClient();
            EnsureBandageViews();
            EnsureClickerViews();
            for (int i = 0; i < bandageViews.Count; i++)
            {
                var view = bandageViews[i];
                if (view == null) continue;
                bool available = i < bandagePickupStates.Count && bandagePickupStates[i];
                if (view.gameObject.activeSelf != available) view.gameObject.SetActive(available);
                if (!available) continue;
                view.Rotate(Vector3.up, 55f * Time.deltaTime, Space.World);
                Vector3 position = bandagePositions[i];
                position.y += 0.05f * Mathf.Sin(Time.time * 2.5f + i);
                view.position = position;
            }
            for (int i = 0; i < clickerViews.Count; i++)
            {
                Transform view = clickerViews[i];
                if (view == null) continue;
                bool available = i < clickerPickupStates.Count && clickerPickupStates[i];
                if (view.gameObject.activeSelf != available) view.gameObject.SetActive(available);
                if (!available) continue;
                view.Rotate(Vector3.up, 45f * Time.deltaTime, Space.World);
                Vector3 position = ClickerSpawnPoints[i];
                position.y += 0.12f + 0.05f * Mathf.Sin(Time.time * 2.5f + i);
                view.position = position;
            }
        }

        public override void OnStartServer()
        {
            base.OnStartServer();
            // Scene object survives Leave → Host again, so start every session from a clean state.
            ResetRound();
            ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            TimeManager.OnTick += TickLobby;
            Debug.Log("[MARCO][Round] OnStartServer");
        }

        public override void OnStopServer()
        {
            ResetSoundCansServer(false);
            ResetDecoysServer(false);
            ResetAudioServer();
            CancelAllHealingActions();
            base.OnStopServer();
            ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
            TimeManager.OnTick -= TickLobby;
            TimeManager.OnTick -= OnServerTick;
            TimeManager.OnTick -= OnRematchTick;
            rematchVote = null;
            ClearCore();
        }

        private const int MinimumFullRulesPlayers = 3;
        private const int LobbyCountdownDuration = 3;
        private readonly SyncVar<int> lobbyCountdown = new();
        private float lobbyCountdownRemaining;

        private readonly SyncVar<bool> soloRound = new();

        public int LobbyCountdown => lobbyCountdown.Value;
        public bool IsSoloRound => soloRound.Value;
        private const int MaximumMatchPlayers = 6;

        // [11-26 V84] 기획서 118행 "인원 최소 3 / 최대 6": a release build starts a match only with 3 or more players
        // (TickLobby countdown, BeginRound and the rematch vote all use this one check). 1~2 player rooms are development-only.
        public static bool CanStartMatch(int playerCount)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return playerCount > 0 && playerCount <= MaximumMatchPlayers;
#else
            return playerCount >= MinimumFullRulesPlayers && playerCount <= MaximumMatchPlayers;
#endif
        }

        internal void CancelLobbyCountdown()
        {
            lobbyCountdownRemaining = 0;
            lobbyCountdown.Value = 0;
        }

        private void TickLobby()
        {
            if (mode.Value != RoundMode.NotStarted) return;
            var players = NetworkPlayer.All;
            if (!CanStartMatch(players.Count) || players.Count != ServerManager.Clients.Count)
            {
                CancelLobbyCountdown();
                return;
            }
            foreach (var player in players)
            {
                if (player.LobbyReady) continue;
                CancelLobbyCountdown();
                return;
            }

            if (lobbyCountdown.Value == 0)
                lobbyCountdownRemaining = LobbyCountdownDuration;
            else
                lobbyCountdownRemaining -= (float)TimeManager.TickDelta;

            if (lobbyCountdownRemaining > 0)
            {
                lobbyCountdown.Value = Mathf.CeilToInt(lobbyCountdownRemaining);
                return;
            }

            BeginRound(allowSmallRoom: true);
        }

        [Server]
        public void StartRound()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            BeginRound(allowSmallRoom: false);
#else
            BeginRound(allowSmallRoom: true);
#endif
        }

        private void BeginRound(bool allowSmallRoom)
        {
            Debug.Log($"[MARCO][Round] StartRound (mode {mode.Value})");
            if (mode.Value != RoundMode.NotStarted) return;
            int playerCount = NetworkPlayer.All.Count;
            if (!CanStartMatch(playerCount)) return;
            CancelLobbyCountdown();
            roster = NetworkManager.GetComponent<NetworkPlayerRoster>();
            // The Seeker is drawn once per round, before RoundState reads the Runner count.
            soloRound.Value = allowSmallRoom && playerCount == 1;
            if (soloRound.Value)
                NetworkPlayer.All[0].SetRole(PlayerRole.Runner);
            else if (NetworkManager.TryGetComponent(out RoleAssigner roles))
                roles.AssignRoles();
            seekerSpeedBoosted.Value = false;
            seekerPopulationSpeedMultiplier.Value = DefaultConfig.GetSeekerPopulationSpeedMultiplier(NetworkPlayer.All.Count);
            // Everyone connected now takes part, including last round's spectators.
            foreach (var player in NetworkPlayer.All)
            {
                player.ClearLobbyReady();
                player.SetStatus(PlayerStatus.Alive);
                player.SetCrouching(false);
                player.SetTreatmentLocked(false);
                if (player.TryGetComponent(out PlayerMovement movement)) movement.ResetSprintStamina();
            }
            MovePlayersToSpawn();
            BeginAwards();
            foreach (var player in NetworkPlayer.All)
            {
                bandageCounts[player.PlayerId] = 0;
                player.SendBandageCount(0);
                clickerHoldings[player.PlayerId] = false;
                player.SendClickerCount(0);
            }
            ResetBandagePickups(available: true);
            ResetClickerPickups(available: true);
            ResetDecoysServer(true);
            ResetSoundCansServer(true);

            // INTERFACES.md §0 assembly order.
            var config = new WinConditionConfig { LastSurvivorPhaseDurationSeconds = lastSurvivorPhaseSeconds };
            // Server only: the active set is never written to a SyncVar or sent to clients (기획서 14.3).
            var active = ValveActivation.SelectActiveValves(new System.Random().Next, config.ActiveValveCount);
            board = new ValveBoard(active, config);
            gate = new Gate(config.RequiredOpenValveCount);
            var events = new RoundEventRelay(this);
            IValveSoundSink valveSound = SoundMap ? new ValveAudioSink(this) : new LogValveSoundSink();
            valves = new ValveInteractionService(board, gate, roster, valveSound, events);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!allowSmallRoom && playerCount < MinimumFullRulesPlayers)
            {
                round = null;
                mode.Value = RoundMode.ValvesOnly;
                TimeManager.OnTick += OnServerTick;
                return;
            }
#endif
            round = new RoundState(config, roster, gate, valves, events, allowSmallRoom: allowSmallRoom);
            round.SuddenDeath.SeekerSpeedBoosted += () => seekerSpeedBoosted.Value = true;
            round.SuddenDeath.ExitPulseTriggered += EmitExitPulses;
            drains = new DrainHatchInteractionService(round.LastSurvivorPhase, roster);
            WatchDrainHatch(DrainHatchId.First);
            WatchDrainHatch(DrainHatchId.Second);
            escapeRequiredCount.Value = round.EscapeRequiredCount;
            totalRunnerCount.Value = roster.TotalRunnerCount;
            mode.Value = RoundMode.Full;
            // The clock does not run during role reveal, but the HUD shows the full limit meanwhile.
            remainingSeconds.Value = round.RemainingSeconds;

            TimeManager.OnTick += OnServerTick;
        }

        // Every round starts from the spawns, so last round's Echoes are not left inside a wall:
        // the Seeker at seekerSpawnPoint, everyone else spread over the PlayerSpawner's spawns.
        // Scenes without GamePoints (NetworkTest) have no Seeker marker and leave the Seeker in place.
        private void MovePlayersToSpawn()
        {
            bool hasSeekerPoint = GamePoints.TryGet(seekerSpawnPoint, out var seekerPoint);
            var spawns = NetworkManager.TryGetComponent(out PlayerSpawner spawner) ? spawner.Spawns : null;
            int next = 0;
            foreach (var player in NetworkPlayer.All)
            {
                if (player.Role == PlayerRole.Seeker)
                {
                    if (hasSeekerPoint) player.TeleportOwner(
                        seekerPoint.position + Vector3.up * GamePoints.PlayerStandHeight, seekerPoint.rotation);
                }
                else if (spawns != null && spawns.Length > 0)
                {
                    var spawn = spawns[next++ % spawns.Length];
                    if (spawn != null) player.TeleportOwner(spawn.position, spawn.rotation);
                }
            }
        }

        // Rematch vote passed (or the host's ValvesOnly "다시 시작"): throw the finished Core objects away
        // and assemble a fresh round with roles drawn again.
        [Server]
        public void RestartRound()
        {
            Debug.Log("[MARCO][Round] RestartRound");
            bool fullMatch = mode.Value == RoundMode.Full;
            ResetRound();
            if (fullMatch) BeginRound(allowSmallRoom: true);
            else StartRound();
        }

        private void ResetRound()
        {
            ResetSoundCansServer(false);
            ResetDecoysServer(false);
            ResetAudioServer();
            CancelAllHealingActions();
            TimeManager.OnTick -= OnServerTick;
            EndRematchVote();
            ClearCore();
            nextTagTimes.Clear();
            ResetLives();
            foreach (var player in NetworkPlayer.All) player.SendBandageCount(0);
            bandageCounts.Clear();
            foreach (var player in NetworkPlayer.All) player.SendClickerCount(0);
            clickerHoldings.Clear();
            ResetClickerPickups(available: false);
            bandagePickupStates.Clear();
            valveStates.Clear();
            for (int i = 0; i < ValveCount; i++) valveStates.Add(default);
            CancelLobbyCountdown();
            soloRound.Value = false;
            mode.Value = RoundMode.NotStarted;
            gateOpen.Value = false;
            result.Value = RoundResult.InProgress;
            remainingSeconds.Value = 0;
            escapedCount.Value = 0;
            escapeRequiredCount.Value = 0;
            totalRunnerCount.Value = 0;
            lastSurvivorPhase.Value = false;
            lastSurvivorRemainingSeconds.Value = 0;
            hasDrainHatch.Value = false;
            drainHatchProgress.Value = 0;
            seekerSpeedBoosted.Value = false;
            seekerPopulationSpeedMultiplier.Value = 1f;
            startSchedule.Reset();
            ClearKnocks();
            ResetAwards();
            SyncStartPhase();
        }

        // Both exits, Shout grade 22 m, every 5 s from 0:30 left (기획서 6.2-1). With ExitPulseJudged the pulses go
        // through the judged EmitSound path (EmitExitPulsesJudged); otherwise the temporary ring RPC below draws them.
        private void EmitExitPulses()
        {
            foreach (var exit in ExitView.All)
                Debug.Log($"[MARCO] 종반 출구 파문 {exit.Id} @ {exit.transform.position} (고함급 22m)");
            if (RippleServerFeatures.ExitPulseJudged) EmitExitPulsesJudged();
            else ExitPulseRingsObservers(); // TEMPORARY — 파문 시스템 생기면 교체 (전달 경로로 보내고 이 RPC는 삭제)
        }

        // TEMPORARY — 파문 시스템 생기면 교체. Every client draws a ring at both exits, with no distance
        // or occlusion check; the exit positions are public, so the payload carries nothing.
        [ObserversRpc]
        private void ExitPulseRingsObservers() => TemporaryExitPulseRings.ShowAtAllExits();

        // Client side, from the synced remaining time: on at 2:00 left, off when the round ends or resets.
        private void UpdateSuddenDeathDrone()
        {
            bool shouldPlay = IsEndDronePhase;
            if (suddenDeathDroneSource != null && shouldPlay)
                suddenDeathDroneSource.volume = (SoundMap ? .2f : 1f) * EndDroneBlend;   // [GAP] 기획서에 없는 구현 시작값(사운드맵 모드 드론 볼륨)
            if (shouldPlay == suddenDeathDronePlaying) return;
            suddenDeathDronePlaying = shouldPlay;

            if (suddenDeathDroneClip == null)
            {
                Debug.Log(shouldPlay ? "[MARCO] 종반 저역 드론 시작 (에셋 없음)" : "[MARCO] 종반 저역 드론 끝");
                return;
            }
            if (suddenDeathDroneSource == null)
            {
                suddenDeathDroneSource = gameObject.AddComponent<AudioSource>();
                suddenDeathDroneSource.playOnAwake = false;
                suddenDeathDroneSource.loop = true;
                suddenDeathDroneSource.spatialBlend = 0f; // map-wide ambience
                suddenDeathDroneSource.clip = suddenDeathDroneClip;
                if (SoundMap) suddenDeathDroneSource.volume = 0.2f;   // [GAP] 기획서에 없는 구현 시작값(사운드맵 모드 드론 볼륨)
            }
            if (shouldPlay)
            {
                suddenDeathDroneSource.volume = (SoundMap ? .2f : 1f) * EndDroneBlend;   // [GAP] 기획서에 없는 구현 시작값(사운드맵 모드 드론 볼륨)
                suddenDeathDroneSource.Play();
            }
            else suddenDeathDroneSource.Stop();
        }

        private void ClearCore()
        {
            board = null;
            gate = null;
            valves = null;
            round = null;
            drains = null;
        }

        // RoundState escapes drain workers internally without naming them, so mirror that into the
        // roster here. RoundState subscribed first (in its constructor), so its handler has already run.
        private void WatchDrainHatch(DrainHatchId id)
        {
            var hatch = round.LastSurvivorPhase.GetDrainHatch(id);
            hatch.StatusChanged += status =>
            {
                if (status != DrainHatchStatus.Completed) return;
                // Copy: MarkEscaped ends their drain work, which removes them from WorkerIds.
                foreach (int playerId in new List<int>(hatch.WorkerIds))
                    if (TryGetAliveRunner(playerId, out var player)) MarkEscaped(player);
            };
        }

        private void OnServerTick() => Step((float)TimeManager.TickDelta);

        // §0 tick order: board first, then round. Both only get the time past InGame start, so the round
        // clock, reflow and the last-survivor check all begin there (기획서 부록 A [라운드 시작] · 6.5-1).
        private void Step(float dt)
        {
            dt = startSchedule.Tick(dt);
            SyncStartPhase();
            if (dt <= 0f) return;

            board.Tick(dt);
            round?.Tick(dt);
            TickKnocksServer();

            foreach (var pair in board.Valves)
            {
                int index = (int)pair.Key;
                var current = valveStates[index];
                if (current.Status == pair.Value.Status && Mathf.Abs(current.Progress - pair.Value.Progress) < ProgressSyncEpsilon)
                    continue;
                current.Status = pair.Value.Status;
                current.Progress = pair.Value.Progress;
                valveStates[index] = current;
            }

            if (round == null) return;
            remainingSeconds.Value = round.RemainingSeconds;
            escapedCount.Value = round.EscapedCount;
            SyncLastSurvivorPhase(round.LastSurvivorPhase);
            if (round.Result == RoundResult.InProgress) return;
            // RoundEnd (기획서 15.4): stop the round clock and open the result screen's rematch vote.
            TimeManager.OnTick -= OnServerTick;
            CancelPendingKnocks();
            FinishAwards();
            BeginRematchVote();
        }

        private void SyncStartPhase()
        {
            if (startPhase.Value != startSchedule.Phase) startPhase.Value = startSchedule.Phase;
            startPhaseRemainingSeconds.Value = startSchedule.PhaseRemainingSeconds;
        }

        private void SyncLastSurvivorPhase(LastSurvivorPhase phase)
        {
            if (!phase.HasEntered) return;
            lastSurvivorRemainingSeconds.Value = Mathf.Max(0, phase.RemainingSeconds);
            if (phase.ActiveDrainHatchId is not DrainHatchId id) return;
            float progress = phase.GetDrainHatch(id).Progress;
            if (Mathf.Abs(drainHatchProgress.Value - progress) >= ProgressSyncEpsilon) drainHatchProgress.Value = progress;
        }

        // Role is checked inside ValveInteractionService via IPlayerRoster; distance is checked here
        // against the server's copy of the player transform (client-authoritative movement for now).
        // Underwater valves (B · E) answer NeedsDive to an alive Runner who is not diving, checked before
        // the active set so the reply is identical for active and inactive ones.
        [Server]
        public ValveWorkReply TryBeginWork(int playerId, ValveId id, Vector3 playerPosition)
        {
            if (NetworkPlayer.TryGet(playerId, out var placing) && placing.IsPlacingSoundCan) return ValveWorkReply.Jammed;
            if (valves == null || !startSchedule.HasInGameStarted || !ValveView.TryGet(id, out var view)) return ValveWorkReply.Jammed;
            if (!view.IsInRange(playerPosition, interactRange)) return ValveWorkReply.Jammed;
            if (SoundMap && (id == ValveId.B || id == ValveId.E))
            {
                if (!NetworkPlayer.TryGet(playerId, out var swimmer)) return ValveWorkReply.Jammed;
                if (!swimmer.GetComponent<PlayerMovement>().CanWorkUnderwater)
                    return swimmer.Role == PlayerRole.Runner && swimmer.Status == PlayerStatus.Alive && !IsStartLocked(swimmer.Role)
                        ? ValveWorkReply.NeedsDive : ValveWorkReply.Jammed;
            }
            return valves.TryBeginWork(playerId, id) ? ValveWorkReply.Accepted : ValveWorkReply.Jammed;
        }

        [Server]
        public void EndWork(int playerId, ValveId id) => valves?.EndWork(playerId, id);

        // Role and alive state are checked inside DrainHatchInteractionService via IPlayerRoster.
        [Server]
        public bool TryBeginDrainWork(int playerId, DrainHatchId id, Vector3 playerPosition)
        {
            if (NetworkPlayer.TryGet(playerId, out var placing) && placing.IsPlacingSoundCan) return false;
            if (drains == null || !startSchedule.HasInGameStarted || !DrainHatchView.TryGet(id, out var view)) return false;
            if (!view.IsInRange(playerPosition, interactRange)) return false;
            if (SoundMap && (!NetworkPlayer.TryGet(playerId, out var swimmer) || !swimmer.GetComponent<PlayerMovement>().CanWorkUnderwater)) return false;
            return drains.TryBeginWork(playerId, id);
        }

        [Server]
        public void EndDrainWork(int playerId, DrainHatchId id) => drains?.EndWork(playerId, id);

        // Gate state is checked by RoundState; in ValvesOnly mode there is no RoundState, so here.
        [Server]
        public bool TryEscape(int playerId, Vector3 playerPosition)
        {
            if (valves == null || !TryGetAliveRunner(playerId, out var player)) return false;
            if (!ExitView.AnyInEscapeBox(playerPosition, interactRange)) return false;   // [11-29 V93] the box outside the shutter (10.5)
            if (!ApplyEscape(player)) return false;

            Debug.Log($"[MARCO] P{playerId} escaped");
            return true;
        }

        private bool ApplyEscape(NetworkPlayer player)
        {
            if (round != null ? !round.NotifyRunnerEscaped(player.PlayerId) : !gate.IsOpen) return false;

            MarkEscaped(player);
            return true;
        }

        // Exit or drain hatch: the escapee becomes an Echo body and keeps nothing (3.3-3) — work,
        // treatment on either side, and every item. The duck and the recorder follow on the next tick
        // (TickDecoysServer / TickSoundCansServer drop any holder who is no longer alive), as after a tag.
        private void MarkEscaped(NetworkPlayer player)
        {
            CancelHealingFor(player.PlayerId);
            ClearClickerHolding(player);
            bandageCounts[player.PlayerId] = 0;
            player.SendBandageCount(0);
            RemoveFromWork(player.PlayerId);
            AwardEscaped(player.PlayerId);
            player.SetStatus(PlayerStatus.Escaped);
        }

        // Local targeting hint; the server repeats role, status, distance and availability checks.
        public bool TryFindBandagePickup(Vector3 playerPosition, float range, out int pickupIndex)
        {
            ResolveBandagePositions();
            pickupIndex = -1;
            float best = range * range;
            int count = Mathf.Min(bandagePositions.Count, bandagePickupStates.Count);
            for (int i = 0; i < count; i++)
            {
                if (!bandagePickupStates[i]) continue;
                float distance = (bandagePositions[i] - playerPosition).sqrMagnitude;
                if (distance > best) continue;
                best = distance;
                pickupIndex = i;
            }
            return pickupIndex >= 0;
        }

        public bool TryFindClickerPickup(Vector3 playerPosition, float range, out int pickupIndex)
        {
            ResolveBandagePositions();
            pickupIndex = -1;
            float best = range * range;
            int count = Mathf.Min(ClickerSpawnPoints.Length, clickerPickupStates.Count);
            for (int i = 0; i < count; i++)
            {
                if (!clickerPickupStates[i] || !HasClickerBandageClearance(i)) continue;
                float distance = (ClickerSpawnPoints[i] - playerPosition).sqrMagnitude;
                if (distance > best) continue;
                best = distance;
                pickupIndex = i;
            }
            return pickupIndex >= 0;
        }

        private bool HasClickerBandageClearance(int clickerIndex)
        {
            if (clickerIndex < 0 || clickerIndex >= ClickerSpawnPoints.Length) return false;
            ResolveBandagePositions();
            // Keep the pickup areas apart even if the bandage range is tuned in the Inspector.
            float minimumDistance = Mathf.Max(0f, interactRange) + ClickerPickupRange;
            float minimumDistanceSquared = minimumDistance * minimumDistance;
            foreach (Vector3 bandagePosition in bandagePositions)
                if ((ClickerSpawnPoints[clickerIndex] - bandagePosition).sqrMagnitude < minimumDistanceSquared)
                    return false;
            return true;
        }

        // Select the closest injured Runner so E can request treatment. Health stays private;
        // the injury flag only reveals that help is needed, not the remaining health amount.
        public bool TryFindInjuredRunner(NetworkPlayer healer, float range, out NetworkPlayer target)
        {
            target = null;
            if (healer == null) return false;
            float best = range * range;
            foreach (var player in NetworkPlayer.All)
            {
                if (player == healer || player.Role != PlayerRole.Runner ||
                    player.Status != PlayerStatus.Alive || !player.NeedsTreatment || player.IsTreatmentLocked) continue;
                float distance = (player.transform.position - healer.transform.position).sqrMagnitude;
                if (distance > best || !HasClearTreatmentPath(healer, player)) continue;
                best = distance;
                target = player;
            }
            return target != null;
        }

        [Server]
        public bool TryPickupBandage(int playerId, int pickupIndex, Vector3 playerPosition)
        {
            if (!startSchedule.HasInGameStarted) return false;
            if (valves == null || result.Value != RoundResult.InProgress || !TryGetAliveRunner(playerId, out var player)) return false;
            ResolveBandagePositions();
            if (pickupIndex < 0 || pickupIndex >= bandagePositions.Count || pickupIndex >= bandagePickupStates.Count ||
                !bandagePickupStates[pickupIndex] ||
                (bandagePositions[pickupIndex] - playerPosition).sqrMagnitude > interactRange * interactRange)
                return false;

            int count = bandageCounts.TryGetValue(playerId, out int stored) ? stored : 0;
            if (count >= MaxBandages) return false;
            bandagePickupStates[pickupIndex] = false;
            bandageCounts[playerId] = ++count;
            player.SendBandageCount(count);
            return true;
        }

        [Server]
        public bool TryPickupClicker(int playerId, int pickupIndex)
        {
            if (!startSchedule.HasInGameStarted) return false;
            if (valves == null || result.Value != RoundResult.InProgress ||
                !TryGetAliveRunner(playerId, out var player) ||
                pickupIndex < 0 || pickupIndex >= ClickerSpawnPoints.Length || pickupIndex >= clickerPickupStates.Count ||
                !clickerPickupStates[pickupIndex] ||
                !HasClickerBandageClearance(pickupIndex) ||
                (ClickerSpawnPoints[pickupIndex] - player.transform.position).sqrMagnitude > ClickerPickupRange * ClickerPickupRange ||
                (clickerHoldings.TryGetValue(playerId, out bool alreadyHolding) && alreadyHolding))
                return false;

            clickerPickupStates[pickupIndex] = false;
            clickerRespawnTimes[pickupIndex] = Time.time + ClickerRespawnSeconds;
            clickerHoldings[playerId] = true;
            player.SendClickerCount(1);
            return true;
        }

        [Server]
        public bool TryUseClicker(int playerId)
        {
            if (NetworkPlayer.TryGet(playerId, out var placing) && placing.IsPlacingSoundCan) return false;
            if (!startSchedule.HasInGameStarted) return false;
            if (valves == null || result.Value != RoundResult.InProgress ||
                !TryGetAliveRunner(playerId, out var source) ||
                !clickerHoldings.TryGetValue(playerId, out bool isHolding) || !isHolding)
                return false;

            clickerHoldings[playerId] = false;
            source.SendClickerCount(0);
            ApplyClickerEffect(source);
            return true;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // F7 exercises the real clicker effect without consuming a pickup. A Seeker uses the
        // nearest living Runner as the simulated source so the local Seeker view is testable.
        [Server]
        public bool TryClickerFlashTest(int requesterId)
        {
            if (valves == null || result.Value != RoundResult.InProgress ||
                !NetworkPlayer.TryGet(requesterId, out NetworkPlayer requester) || requester.Status != PlayerStatus.Alive)
                return false;

            NetworkPlayer source = null;
            if (!TryGetAliveRunner(requesterId, out source))
            {
                float nearest = float.MaxValue;
                foreach (NetworkPlayer candidate in NetworkPlayer.All)
                {
                    if (candidate == null || candidate.Role != PlayerRole.Runner || candidate.Status != PlayerStatus.Alive) continue;
                    float distance = (candidate.transform.position - requester.transform.position).sqrMagnitude;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    source = candidate;
                }
            }

            if (source == null) return false;
            ApplyClickerEffect(source);
            return true;
        }
#endif

        private void ApplyClickerEffect(NetworkPlayer source)
        {
            Vector3 flashOrigin = source.transform.position;
            if (source.TryGetComponent(out CharacterController sourceController))
                flashOrigin = sourceController.bounds.center;
            foreach (NetworkPlayer listener in NetworkPlayer.All)
            {
                if (listener == null) continue;
                bool within = (listener.transform.position - source.transform.position).sqrMagnitude <= ClickerVisibilityRadius * ClickerVisibilityRadius;
                // 7절 [11-16]: structures (walls, storey slabs, locker rows) block the flash; furniture and props do not.
                if (!ClickerSightRules.Receives(listener == source, listener.Status, within, within && HasClearClickerPath(source, listener)))
                    continue;
                // Nearby players all receive the terrain flash; entity concealment is applied only
                // on the Seeker's client and only to this source Runner plus nearby props.
                ClickerFlashTarget(listener.Owner, flashOrigin, source.PlayerId);
            }
        }

        // 7절 · 부록 A [아이템] [11-16]: the same structure test as sound occlusion (SoundWorld.HasClearSight), at +0.6 m.
        private bool HasClearClickerPath(NetworkPlayer source, NetworkPlayer listener)
        {
            if (source == listener) return true;
            soundWorld ??= new Marco.Network.Audio.SoundWorld();
            return soundWorld.HasClearSight(source.transform.position + Vector3.up * 0.6f, listener.transform.position + Vector3.up * 0.6f);
        }

        [TargetRpc]
        private void ClickerFlashTarget(NetworkConnection conn, Vector3 flashOrigin, int sourcePlayerId)
        {
            NetworkPlayer localPlayer = NetworkPlayer.Local;
            Camera camera = localPlayer != null ? localPlayer.GetComponentInChildren<Camera>(true) : null;
            MicrophoneVisionController vision = camera != null ? camera.GetComponent<MicrophoneVisionController>() : null;
            if (vision == null)
            {
                Debug.LogError("Clicker flash arrived before the local camera vision controller was ready.");
                return;
            }

            vision.TriggerClickerCameraFlash(flashOrigin, sourcePlayerId);
        }

        [Server]
        public bool TryBeginBandage(int playerId)
        {
            if (!startSchedule.HasInGameStarted) return false;
            if (valves == null || result.Value != RoundResult.InProgress || healingChannels.ContainsKey(playerId) ||
                !TryGetAliveRunner(playerId, out var player) || player.IsTreatmentLocked || !HasMissingLives(playerId) ||
                !bandageCounts.TryGetValue(playerId, out int count) || count <= 0)
                return false;

            StartHealingChannel(player, player, true, BandageUseSeconds);
            return true;
        }

        [Server]
        public bool TryBeginTreatment(int healerId)
        {
            if (!startSchedule.HasInGameStarted) return false;
            if (valves == null || result.Value != RoundResult.InProgress || healingChannels.ContainsKey(healerId) ||
                !TryGetAliveRunner(healerId, out var healer) || healer.IsTreatmentLocked ||
                healer.GetComponent<PlayerMovement>().IsSwimming)   // 3.3-2 · 8절: 수중 치료 불가 (11-14)
                return false;

            NetworkPlayer patient = null;
            float best = interactRange * interactRange;
            foreach (var candidate in NetworkPlayer.All)
            {
                if (candidate == healer || candidate.Role != PlayerRole.Runner ||
                    candidate.Status != PlayerStatus.Alive || !candidate.NeedsTreatment ||
                    candidate.IsTreatmentLocked || healingChannels.ContainsKey(candidate.PlayerId) ||
                    !HasMissingLives(candidate.PlayerId) || candidate.GetComponent<PlayerMovement>().IsSwimming) continue;
                float distance = (candidate.transform.position - healer.transform.position).sqrMagnitude;
                if (distance > best || !HasClearTreatmentPath(healer, candidate)) continue;
                best = distance;
                patient = candidate;
            }

            if (patient == null) return false;
            StartHealingChannel(healer, patient, false, TeammateTreatmentSeconds);
            return true;
        }

        [Server]
        public void CancelHealingAction(int playerId)
        {
            if (healingChannels.ContainsKey(playerId)) { EndHealingChannel(playerId, cancelled: true); return; }
            // 3.3-2: the patient's movement key also cancels a teammate treatment (11-14) — same cancel as the healer's.
            int healer = -1;
            foreach (var pair in healingChannels)
                if (!pair.Value.IsBandage && pair.Value.PatientId == playerId) { healer = pair.Key; break; }
            if (healer >= 0) EndHealingChannel(healer, cancelled: true);
        }

        private bool HasMissingLives(int playerId)
        {
            int halves = runnerHalves.TryGetValue(playerId, out int stored) ? stored : FullHalves;
            return halves > 0 && halves < FullHalves;
        }

        private void StartHealingChannel(NetworkPlayer actor, NetworkPlayer patient, bool isBandage, float duration)
        {
            var channel = new HealingChannel
            {
                ActorId = actor.PlayerId,
                PatientId = patient.PlayerId,
                IsBandage = isBandage,
                Duration = duration,
                StartedAt = Time.realtimeSinceStartupAsDouble,
                SyncAt = Time.realtimeSinceStartupAsDouble + HealingProgressSyncSeconds,
                ActorStart = actor.transform.position,
                PatientStart = patient.transform.position,
                PatientWasCrouching = patient.IsCrouching,
            };
            healingChannels.Add(actor.PlayerId, channel);
            if (!isBandage)
            {
                actor.SetTreatmentLocked(true);
                patient.SetTreatmentLocked(true);
                patient.SetCrouching(true);
            }
            actor.SendHealingProgress(true, isBandage, 0f);
            if (patient != actor) patient.SendHealingProgress(true, false, 0f);
            TreatmentObservers(actor.PlayerId, patient.PlayerId, duration);
        }

        private void TickHealingChannels()
        {
            if (healingChannels.Count == 0) return;
            double now = Time.realtimeSinceStartupAsDouble;
            healingChannelIds.Clear();
            foreach (int actorId in healingChannels.Keys) healingChannelIds.Add(actorId);

            foreach (int actorId in healingChannelIds)
            {
                if (!healingChannels.TryGetValue(actorId, out var channel)) continue;
                if (!IsHealingChannelValid(channel))
                {
                    EndHealingChannel(actorId, cancelled: true);
                    continue;
                }

                channel.Elapsed = Mathf.Min(channel.Duration, (float)(now - channel.StartedAt));
                if (now >= channel.SyncAt)
                {
                    if (NetworkPlayer.TryGet(actorId, out var actor))
                        actor.SendHealingProgress(true, channel.IsBandage, channel.Elapsed / channel.Duration);
                    if (channel.PatientId != actorId && NetworkPlayer.TryGet(channel.PatientId, out var patient))
                        patient.SendHealingProgress(true, false, channel.Elapsed / channel.Duration);
                    channel.SyncAt = now + HealingProgressSyncSeconds;
                }

                if (channel.Elapsed >= channel.Duration) CompleteHealingChannel(channel);
            }
        }

        private bool IsHealingChannelValid(HealingChannel channel)
        {
            if (valves == null || result.Value != RoundResult.InProgress ||
                !TryGetAliveRunner(channel.ActorId, out var actor) || !TryGetAliveRunner(channel.PatientId, out var patient) ||
                !HasMissingLives(channel.PatientId)) return false;

            if (channel.IsBandage)
                return channel.ActorId == channel.PatientId &&
                    bandageCounts.TryGetValue(channel.ActorId, out int count) && count > 0;

            return channel.ActorId != channel.PatientId && patient.IsCrouching &&
                actor.IsTreatmentLocked && patient.IsTreatmentLocked &&
                (actor.transform.position - channel.ActorStart).sqrMagnitude <= 0.16f &&
                (patient.transform.position - channel.PatientStart).sqrMagnitude <= 0.16f &&
                (patient.transform.position - actor.transform.position).sqrMagnitude <= interactRange * interactRange &&
                HasClearTreatmentPath(actor, patient);
        }

        // Treatment works from any direction, but world geometry must not separate the players.
        // Ignore only the two participants' colliders so their own character meshes do not block the ray.
        private bool HasClearTreatmentPath(NetworkPlayer healer, NetworkPlayer patient)
        {
            const float chestHeight = 0.8f;
            Vector3 start = healer.transform.position + Vector3.up * chestHeight;
            Vector3 end = patient.transform.position + Vector3.up * chestHeight;
            Vector3 offset = end - start;
            float distance = offset.magnitude;
            if (distance <= 0.001f) return true;

            int hitCount = Physics.RaycastNonAlloc(start, offset / distance, treatmentPathHits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // If the buffer fills, fail closed rather than accidentally allowing treatment through geometry.
            if (hitCount >= treatmentPathHits.Length) return false;

            for (int i = 0; i < hitCount; i++)
            {
                Transform hitTransform = treatmentPathHits[i].transform;
                if (IsPlayerCollider(hitTransform, healer) || IsPlayerCollider(hitTransform, patient)) continue;
                return false;
            }

            return true;
        }

        private static bool IsPlayerCollider(Transform hitTransform, NetworkPlayer player)
        {
            return hitTransform == player.transform || hitTransform.IsChildOf(player.transform);
        }

        private void CompleteHealingChannel(HealingChannel channel)
        {
            if (!healingChannels.ContainsKey(channel.ActorId) ||
                !NetworkPlayer.TryGet(channel.ActorId, out var actor) ||
                !NetworkPlayer.TryGet(channel.PatientId, out var patient))
            {
                EndHealingChannel(channel.ActorId, cancelled: true);
                return;
            }

            if (channel.IsBandage)
            {
                int count = bandageCounts[channel.ActorId] - 1;
                bandageCounts[channel.ActorId] = count;
                actor.SendBandageCount(count);
                int halves = runnerHalves[channel.ActorId];
                SetLives(actor, Mathf.Min(FullHalves, halves + 1));
            }
            else SetLives(patient, FullHalves);

            EndHealingChannel(channel.ActorId, cancelled: false);
        }

        private void EndHealingChannel(int actorId, bool cancelled)
        {
            if (!healingChannels.TryGetValue(actorId, out var channel)) return;
            healingChannels.Remove(actorId);
            if (!IsServerStarted) return;   // OnStopServer after the server stopped: the players' SyncVars can no longer be written
            StopHealingAudio(actorId);
            if (NetworkPlayer.TryGet(channel.ActorId, out var actor))
            {
                actor.SendHealingProgress(false, channel.IsBandage, 0f);
                if (!channel.IsBandage) actor.SetTreatmentLocked(false);
            }
            if (!channel.IsBandage && NetworkPlayer.TryGet(channel.PatientId, out var patient))
            {
                patient.SendHealingProgress(false, false, 0f);
                patient.SetTreatmentLocked(false);
                patient.SetCrouching(channel.PatientWasCrouching);
            }
            if (cancelled) StopTreatmentObservers(channel.ActorId, channel.PatientId);
        }

        private void CancelHealingFor(int playerId)
        {
            healingChannelIds.Clear();
            foreach (var pair in healingChannels)
                if (pair.Value.ActorId == playerId || pair.Value.PatientId == playerId)
                    healingChannelIds.Add(pair.Key);
            foreach (int actorId in healingChannelIds) EndHealingChannel(actorId, cancelled: true);
        }

        private void CancelAllHealingActions()
        {
            healingChannelIds.Clear();
            foreach (int actorId in healingChannels.Keys) healingChannelIds.Add(actorId);
            foreach (int actorId in healingChannelIds) EndHealingChannel(actorId, cancelled: true);
        }

        private const int MaxBandages = 3;

        [ObserversRpc]
        private void TreatmentObservers(int healerId, int patientId, float duration)
        {
            if (NetworkPlayer.TryGet(healerId, out var healer) && healer.TryGetComponent(out CharacterMotion healerMotion))
                healerMotion.PlayTreatment(duration);
            if (patientId != healerId && NetworkPlayer.TryGet(patientId, out var patient) &&
                patient.TryGetComponent(out CharacterMotion patientMotion))
                patientMotion.PlayTreatment(duration);
        }

        [ObserversRpc]
        private void StopTreatmentObservers(int healerId, int patientId)
        {
            if (NetworkPlayer.TryGet(healerId, out var healer) && healer.TryGetComponent(out CharacterMotion healerMotion))
                healerMotion.StopTreatment();
            if (patientId != healerId && NetworkPlayer.TryGet(patientId, out var patient) &&
                patient.TryGetComponent(out CharacterMotion patientMotion))
                patientMotion.StopTreatment();
        }

        // The client predicts with TagRadius (targetInReach); the server re-picks the target from its own state,
        // allowing up to TagRadius + tagServerTolerance for latency (기획서 3.1-2).
        [Server]
        public SwingResult TrySwing(int seekerId, Transform seeker, bool targetInReach)
        {
            if (valves == null || roster.GetRole(seekerId) != PlayerRole.Seeker) { LogTagFail("server", "state", $"seeker=P{seekerId} role"); return SwingResult.Rejected; }
            if (!startSchedule.IsSeekerReleased) { LogTagFail("server", "state", $"seeker=P{seekerId} not-released"); return SwingResult.Rejected; }
            if (nextTagTimes.TryGetValue(seekerId, out float next) && Time.time < next) { LogTagFail("server", "cooldown", $"seeker=P{seekerId} left={next - Time.time:0.00}"); return SwingResult.Rejected; }

            NetworkPlayer target = null;
            // [12-09 V39-C] 서버 재검증: 거리 여유와 같은 tagServerTolerance를 각도에도 준다(TagConeRules). 클라 판정은 여유 0 그대로.
            var result = targetInReach && TryFindTagTarget(seeker, TagRadius + tagServerTolerance, out target, tagServerTolerance)
                ? Hit(target) : SwingResult.Missed;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (result == SwingResult.Missed)
                LogTagFail("server", targetInReach ? null : "client-miss", $"seeker=P{seekerId} " + DescribeTagMiss(seeker, TagRadius + tagServerTolerance, tagServerTolerance));
#endif
            nextTagTimes[seekerId] = Time.time + (result == SwingResult.Missed ? TagMissCooldown : TagHitCooldown);
            if (result != SwingResult.Missed) Debug.Log($"[MARCO] P{seekerId} hit P{target.PlayerId}: {result}");
            if (result != SwingResult.Missed) AwardSeekerHit();
            return result;
        }

        // [11-24 V51 D] 사용자 결정 2026-11-23 (기획서 5.9-1 · 3.3-1 · 부록 A [숨 게이지] 질식 페널티): one choke is one tag hit's damage —
        // the same Hit as the Seeker's swing (2.0 → 1.0 wounded, below 2.0 → Echo), nothing else. Not a swing: no Seeker cooldown, no
        // Seeker hit award (TrySwing keeps those). The breath code calls it once, at the moment it forces the Runner up.
        [Server]
        internal void ApplyChokeDamage(NetworkPlayer target)
        {
            if (target == null || valves == null || result.Value != RoundResult.InProgress) return;
            if (target.Role != PlayerRole.Runner || target.Status != PlayerStatus.Alive) return;
            var outcome = Hit(target);
            Debug.Log($"[MARCO] P{target.PlayerId} choked: {outcome}");
        }

        // Full lives → wounded, told to the target alone (other Runners learn it from the moan later).
        // Below full → Echo, which every client sees through the status SyncVar.
        private SwingResult Hit(NetworkPlayer target)
        {
            CancelHealingFor(target.PlayerId);
            if (target.TryGetComponent(out PlayerInteractor targetInteractor)) targetInteractor.ServerCancelEscapeHold();   // [12-02 D] 피격 → 탈출 진행도 초기화
            int halves = runnerHalves.TryGetValue(target.PlayerId, out int stored) ? stored : FullHalves;
            if (halves >= FullHalves)
            {
                SetLives(target, WoundedHalves);
                PlayHurtAudio(target);
                return SwingResult.Wounded;
            }
            if (!ApplyTag(target)) return SwingResult.Missed;
            // Keep the terminal value so ResetLives can restore the owner's private HUD next round.
            SetLives(target, 0);
            EmitTagPulse(target);
            return SwingResult.Echoed;
        }

        private void SetLives(NetworkPlayer player, int halves)
        {
            runnerHalves[player.PlayerId] = halves;
            player.SendHealth(halves);
            player.SetNeedsTreatment(halves > 0 && halves < FullHalves);
        }

        // A new round starts everyone at full lives again; only players who changed need telling.
        private void ResetLives()
        {
            foreach (int playerId in runnerHalves.Keys)
                if (NetworkPlayer.TryGet(playerId, out var player))
                {
                    player.SendHealth(FullHalves);
                    player.SetNeedsTreatment(false);
                }
            runnerHalves.Clear();
        }

        private bool ApplyTag(NetworkPlayer target)
        {
            if (round != null && !round.NotifyRunnerTagged(target.PlayerId)) return false;

            ClearClickerHolding(target);
            RemoveFromWork(target.PlayerId);
            AwardTagged(target.PlayerId);
            target.SetStatus(PlayerStatus.Tagged);
            RecordKnockTagged(target.PlayerId);   // §3.2 노크: 20 s lock from here
            return true;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // [12-08 V39-B] 태그 실패 사유 로그(개발 빌드 전용, 판정에는 쓰지 않는다). TryFindTagTarget와 같은 기준(술래 CC 중심 → 대상 캡슐 표면
        // ClosestPoint, 수평 각도, TagBlockRules)으로 가장 가까운 살아있는 도망자 1명의 거리 · 각도 · 막은 콜라이더를 적는다.
        internal string DescribeTagMiss(Transform seeker, float range, float angleSlack = 0f)
        {
            var seekerBody = seeker.GetComponent<CharacterController>();
            Vector3 origin = seekerBody != null && seekerBody.enabled ? seekerBody.bounds.center : seeker.position;
            var forward = Vector3.ProjectOnPlane(seeker.forward, Vector3.up);
            NetworkPlayer nearest = null;
            Vector3 nearestOffset = default;
            foreach (var player in NetworkPlayer.All)
            {
                if (player.Role != PlayerRole.Runner || player.Status != PlayerStatus.Alive || player.transform == seeker) continue;
                var body = player.GetComponent<CharacterController>();
                if (body == null || !body.enabled) continue;
                var offset = body.ClosestPoint(origin) - origin;
                if (nearest == null || offset.sqrMagnitude < nearestOffset.sqrMagnitude) { nearest = player; nearestOffset = offset; }
            }
            if (nearest == null) return "reason=none";
            float dist = nearestOffset.magnitude;
            float angle = Vector3.Angle(forward, Vector3.ProjectOnPlane(nearestOffset, Vector3.up));
            string wall = "";
            Vector3 end = origin + nearestOffset;
            if (dist > .001f)
                foreach (var hit in Physics.RaycastAll(origin, nearestOffset / dist, dist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (hit.transform.IsChildOf(seeker) || hit.transform.IsChildOf(nearest.transform)) continue;
                    var part = Marco.Network.Map.MapParts.Read(hit.collider);
                    if (TagBlockRules.Blocks(part != null, part != null && part.TagBlocker))
                    { wall = $"{hit.collider.name}/{LayerMask.LayerToName(hit.collider.gameObject.layer)}"; break; }
                }
            string reason = wall.Length > 0 ? "wall" : dist > range ? "distance" :
                !TagConeRules.WithinCone(forward, nearestOffset, tagHalfAngle, angleSlack) ? "angle" : "ok";
            var flat = Vector3.ProjectOnPlane(nearest.transform.position - seeker.position, Vector3.up);
            return $"reason={reason} dist={dist:0.00} angle={angle:0.0} flat={flat.magnitude:0.00} dy={nearestOffset.y:0.00} range={range:0.00}" +
                   $" target=P{nearest.PlayerId}{(wall.Length > 0 ? " wall=" + wall : "")}";
        }
#endif

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        internal static void LogTagFail(string side, string reason, string detail) =>
            Debug.Log($"[TagFail] side={side}{(reason != null ? " reason=" + reason : "")} {detail}");

        // Nearest alive Runner body surface within range (3D) and the horizontal ±tagHalfAngle cone, with
        // no wall in between. The client calls it with TagRadius, the server with TagRadius + tagServerTolerance.
        // angleSlack: the server re-check's latency allowance for the angle (TagConeRules); 0 = the client's exact cone.
        public bool TryFindTagTarget(Transform seeker, float range, out NetworkPlayer target, float angleSlack = 0f)
        {
            Physics.SyncTransforms();
            target = null;
            float best = range * range;
            var seekerBody = seeker.GetComponent<CharacterController>();
            Vector3 origin = seekerBody != null && seekerBody.enabled ? seekerBody.bounds.center : seeker.position;
            var forward = Vector3.ProjectOnPlane(seeker.forward, Vector3.up);
            foreach (var player in NetworkPlayer.All)
            {
                if (player.Role != PlayerRole.Runner || player.Status != PlayerStatus.Alive) continue;
                if (player.transform == seeker) continue;
                var body = player.GetComponent<CharacterController>();
                if (body == null || !body.enabled) continue;
                var offset = body.ClosestPoint(origin) - origin;
                if (offset.sqrMagnitude > best || !TagConeRules.WithinCone(forward, offset, tagHalfAngle, angleSlack)) continue;
                // 부록 A [태그 판정] [11-16]: only tagBlocker map parts stop a tag (TagBlockRules); bodies are ignored.
                if (TagBlockRules.PathBlocked(origin, origin + offset, seeker, player.transform)) continue;
                best = offset.sqrMagnitude;
                target = player;
            }
            return target != null;
        }

        // Every Runner request (valve, drain, exit, items, treatment) goes through this or the roster's
        // IsAlive, so escapees and mid-round joiners — Echo bodies without interaction (3.3-3) — are
        // rejected silently (14.2 P2).
        private bool TryGetAliveRunner(int playerId, out NetworkPlayer player) =>
            NetworkPlayer.TryGet(playerId, out player) && player.Role == PlayerRole.Runner && player.Status == PlayerStatus.Alive;

        // 노크(기획서 3.2 · 3.3-3 · 14.2 P2): 서버 검증 · 지연 발생은 NetworkRound.Knock.cs(ServerEchoKnock · TickKnocksServer),
        // 요청은 PlayerInteractor.EchoKnock(ServerRpc). 탈출자(Escaped) · 진행 중 난입자(Spectating)는 조용히 버린다.
        // 노크 권한은 EchoBodyRules.CanKnock(status) == NetworkPlayer.IsEcho(Tagged)만. HasEchoBody로 판정하지 않는다.

        // RoundState already drops tagged/escaped players from valves, but not from the drain hatch,
        // and ValvesOnly mode has no RoundState at all.
        private void RemoveFromWork(int playerId)
        {
            valves.RemovePlayerFromAllValves(playerId);
            if (round?.LastSurvivorPhase.ActiveDrainHatchId is DrainHatchId id) drains.EndWork(playerId, id);
        }

        // Raised before FishNet despawns the leaver's objects, so the roster still knows their role.
        private void OnRemoteConnectionState(NetworkConnection conn, RemoteConnectionStateArgs args)
        {
            CancelLobbyCountdown();
            if (args.ConnectionState != RemoteConnectionState.Stopped) return;
            CancelHealingFor(conn.ClientId);
            RemoveSoundCan(conn.ClientId);
            decoyHolders.Remove(conn.ClientId);
            ForgetKnocks(conn.ClientId);
            if (valves == null) return;
            nextTagTimes.Remove(conn.ClientId);
            runnerHalves.Remove(conn.ClientId);
            bandageCounts.Remove(conn.ClientId);
            clickerHoldings.Remove(conn.ClientId);
            RemoveFromWork(conn.ClientId);
            // A spectator never entered RoundState's count; reporting them would count as a tag.
            bool spectating = NetworkPlayer.TryGet(conn.ClientId, out var player) && player.Status == PlayerStatus.Spectating;
            if (round != null && !spectating) round.NotifyPlayerLeft(conn.ClientId);
            AwardPlayerLeft(conn.ClientId);
        }

        // One world pickup at each marked map-design location. Its wrap-and-cross model is generated
        // locally; only this synchronized availability list and the server-owned inventory matter.
        private void ResetBandagePickups(bool available)
        {
            ResolveBandagePositions();
            bandagePickupStates.Clear();
            for (int i = 0; i < bandagePositions.Count; i++) bandagePickupStates.Add(available);
        }

        private void ResolveBandagePositions()
        {
            for (int i = 0; i < BandageSpawnPoints.Length; i++)
            {
                if (resolvedBandageSpawns.Contains(i)) continue;
                bandagePositions.Add(BandageSpawnPoints[i] + Vector3.up * 0.12f);
                resolvedBandageSpawns.Add(i);
            }
        }

        private void ResetClickerPickups(bool available)
        {
            clickerPickupStates.Clear();
            clickerRespawnTimes.Clear();
            for (int i = 0; i < ClickerSpawnPoints.Length; i++) clickerPickupStates.Add(available);
        }

        private void TickClickerRespawns()
        {
            for (int i = 0; i < ClickerSpawnPoints.Length; i++)
            {
                if (!clickerRespawnTimes.TryGetValue(i, out float respawnAt) || Time.time < respawnAt) continue;
                if (i < clickerPickupStates.Count) clickerPickupStates[i] = true;
                clickerRespawnTimes.Remove(i);
            }
        }

        private void EnsureBandageViews()
        {
            ResolveBandagePositions();
            if (bandagePositions.Count == 0) return;
            if (bandageWrapMaterial == null || bandageMarkMaterial == null) CreateBandageMaterials();
            while (bandageViews.Count < bandagePositions.Count)
            {
                int index = bandageViews.Count;
                var root = new GameObject($"붕대 {index + 1}");
                root.transform.position = bandagePositions[index];
                if (bandagePickupModel == null || !TryAttachPickupModel(root.transform, bandagePickupModel,
                    "붕대", Quaternion.Euler(-90f, 0f, 0f), new Vector3(1f, 1f, 2.555f), 0.26f,
                    bandagePickupMaterial))
                {
                    bandagePickupModel = null;
                    CreateBandageCube(root.transform, "붕대 포장", new Vector3(0.34f, 0.12f, 0.25f),
                        new Vector3(0, 0.11f, 0), bandageWrapMaterial);
                    CreateBandageCube(root.transform, "십자 가로", new Vector3(0.18f, 0.018f, 0.055f),
                        new Vector3(0, 0.18f, 0), bandageMarkMaterial);
                    CreateBandageCube(root.transform, "십자 세로", new Vector3(0.055f, 0.018f, 0.18f),
                        new Vector3(0, 0.18f, 0), bandageMarkMaterial);
                }
                bandageViews.Add(root.transform);
            }
        }

        private void EnsureClickerViews()
        {
            if (ClickerSpawnPoints.Length == 0) return;
            if (clickerMaterial == null)
            {
                Shader shader = Shader.Find(RuntimeMarcoSurfaceMaterials.ShaderName);
                if (shader == null) return;
                clickerMaterial = CreateBandageMaterial(shader, new Color(0.82f, 0.9f, 1f));
            }

            while (clickerViews.Count < ClickerSpawnPoints.Length)
            {
                int index = clickerViews.Count;
                var root = new GameObject($"찰칵이 {index + 1}");
                root.transform.position = ClickerSpawnPoints[index];
                if (clickerPickupModel == null || !TryAttachPickupModel(root.transform, clickerPickupModel,
                    "찰칵이", Quaternion.identity, Vector3.one, 0.22f, null))
                {
                    clickerPickupModel = null;
                    CreateBandageCube(root.transform, "본체", new Vector3(0.12f, 0.16f, 0.08f), Vector3.zero, clickerMaterial);
                    CreateBandageCube(root.transform, "렌즈", new Vector3(0.08f, 0.035f, 0.085f), new Vector3(0, 0.055f, -0.045f), clickerMaterial);
                }
                clickerViews.Add(root.transform);
                root.SetActive(index < clickerPickupStates.Count && clickerPickupStates[index]);
            }
        }

        private static bool TryAttachPickupModel(Transform parent, GameObject model, string hierarchyName,
            Quaternion localRotation, Vector3 modelScale, float targetHeight, Material materialOverride)
        {
            GameObject instance;
            try { instance = Instantiate(model, parent, false); }
            catch (InvalidCastException e)
            {
                Debug.LogWarning($"[MARCO][Round] {hierarchyName} 모델 참조가 GameObject가 아닙니다. 기본 모양을 사용합니다: {e.Message}");
                return false;
            }
            instance.name = hierarchyName;
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = localRotation;
            instance.transform.localScale = Vector3.Scale(instance.transform.localScale, modelScale);
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) Destroy(collider);
            var renderers = instance.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return true;
            if (materialOverride != null)
                foreach (var renderer in renderers) renderer.sharedMaterial = materialOverride;
            RuntimeMarcoSurfaceMaterials.ApplyTo(instance);
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            if (bounds.size.y > 0.0001f) instance.transform.localScale *= targetHeight / bounds.size.y;
            bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            Vector3 localBottom = parent.InverseTransformPoint(bounds.min);
            instance.transform.localPosition += Vector3.down * localBottom.y;
            return true;
        }

        private void CreateBandageMaterials()
        {
            // [수정] Generated pickup materials use the MARCO world-space lighting shader.
            var shader = Shader.Find(RuntimeMarcoSurfaceMaterials.ShaderName);
            if (shader == null)
            {
                Debug.LogError("No MARCO- world-space shader is available for bandage pickups.", this);
                return;
            }
            bandageWrapMaterial = CreateBandageMaterial(shader, new Color(0.94f, 0.89f, 0.72f));
            bandageMarkMaterial = CreateBandageMaterial(shader, new Color(0.75f, 0.08f, 0.06f));
        }

        private static Material CreateBandageMaterial(Shader shader, Color color)
        {
            var material = new Material(shader) { name = "붕대 아이템" };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            return material;
        }

        private static void CreateBandageCube(Transform parent, string childName, Vector3 scale, Vector3 position, Material material)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = childName;
            cube.transform.SetParent(parent, false);
            cube.transform.localScale = scale;
            cube.transform.localPosition = position;
            var collider = cube.GetComponent<Collider>();
            if (collider != null) collider.enabled = false;
            var renderer = cube.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        private void ClearBandageViews()
        {
            foreach (var view in bandageViews) if (view != null) Destroy(view.gameObject);
            bandageViews.Clear();
            if (bandageWrapMaterial != null) Destroy(bandageWrapMaterial);
            if (bandageMarkMaterial != null) Destroy(bandageMarkMaterial);
            bandageWrapMaterial = bandageMarkMaterial = null;
        }

        private void ClearClickerViews()
        {
            foreach (Transform view in clickerViews) if (view != null) Destroy(view.gameObject);
            clickerViews.Clear();
            if (clickerMaterial != null) Destroy(clickerMaterial);
            clickerMaterial = null;
        }

        [Server]
        private void ClearClickerHolding(NetworkPlayer player)
        {
            if (player == null) return;
            clickerHoldings[player.PlayerId] = false;
            player.SendClickerCount(0);
        }

        private void OnDestroy()
        {
            ClearSoundCanViews();
            ClearDecoyViews();
            ClearBandageViews();
            ClearClickerViews();
            if (Instance == this) Instance = null;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // Dev cheats for RoundCheats (Host only). They skip range, cooldown and waiting, but every
        // outcome still goes through the Core objects, so the result is whatever Core decides.
        private const int CheatWorkerId = -1;
        // Long enough for any valve state (Closed / Rotating / Reflowing) to finish turning open.
        private const float CheatValveSeconds = 1000f;

        private bool CheatReady
        {
            get
            {
                if (valves != null && result.Value == RoundResult.InProgress) return true;
                Debug.Log("[MARCO][Cheat] 진행 중인 라운드가 없음");
                return false;
            }
        }

        // Master key: a cheat worker turns each unopened active valve; Valve opens it and
        // ValveInteractionService re-evaluates the gate on each status change.
        [Server]
        internal void CheatOpenActiveValves()
        {
            if (!CheatReady) return;
            foreach (var valve in board.Valves.Values)
            {
                if (valve.Status == ValveStatus.Open) continue;
                valve.BeginWork(CheatWorkerId);
                valve.Tick(CheatValveSeconds);
                valve.EndWork(CheatWorkerId);
            }
            Debug.Log($"[MARCO][Cheat] 밸브 개방 {valves.OpenValveCount}개, 게이트 {(gate.IsOpen ? "열림" : "닫힘")}");
        }

        [Server]
        internal void CheatTagRunner()
        {
            if (!CheatReady) return;
            if (!TryGetFirstAliveRunner(out var target)) return;
            Debug.Log(ApplyTag(target) ? $"[MARCO][Cheat] P{target.PlayerId} 태그" : "[MARCO][Cheat] 태그 거부됨");
        }

        [Server]
        internal void CheatEscapeRunner()
        {
            if (!CheatReady) return;
            if (!TryGetFirstAliveRunner(out var player)) return;
            Debug.Log(ApplyEscape(player) ? $"[MARCO][Cheat] P{player.PlayerId} 탈출" : "[MARCO][Cheat] 탈출 거부됨 (게이트 닫힘 → F1 먼저)");
        }

        // One server step with a large dt: valves, round time and the last-survivor timer all advance.
        [Server]
        internal void CheatFastForward(float seconds)
        {
            if (!CheatReady) return;
            Step(seconds);
            Debug.Log($"[MARCO][Cheat] {seconds}초 빨리감기");
        }

        // Core enters the phase by itself once exactly one Runner is undecided, so tag down to one.
        [Server]
        internal void CheatEnterLastSurvivorPhase()
        {
            if (!CheatReady) return;
            if (round == null)
            {
                Debug.Log("[MARCO][Cheat] 밸브 전용 모드(도망자 1명)에는 최후 생존자 페이즈가 없음");
                return;
            }
            if (round.LastSurvivorPhase.HasEntered)
            {
                Debug.Log("[MARCO][Cheat] 이미 최후 생존자 페이즈");
                return;
            }

            int alive = 0;
            foreach (var player in NetworkPlayer.All)
                if (player.Role == PlayerRole.Runner && player.Status == PlayerStatus.Alive) alive++;
            while (alive > 1 && TryGetFirstAliveRunner(out var target) && ApplyTag(target)) alive--;
            Debug.Log("[MARCO][Cheat] 도망자 1명만 남김 → 다음 틱에 최후 생존자 페이즈");
        }

        // Toggle the host between Runner and Seeker. Swap with an alive player of the opposite
        // role when one exists so multiplayer test rounds keep the same number of each role.
        [Server]
        internal void CheatToggleHostRole()
        {
            if (!CheatReady) return;

            NetworkPlayer host = null;
            foreach (var player in NetworkPlayer.All)
            {
                if (!player.IsRoomHost) continue;
                host = player;
                break;
            }

            if (host == null || host.Status != PlayerStatus.Alive ||
                (host.Role != PlayerRole.Runner && host.Role != PlayerRole.Seeker))
            {
                Debug.Log("[MARCO][Cheat] 전환할 수 있는 생존 중인 호스트 플레이어가 없음");
                return;
            }

            PlayerRole oldRole = host.Role;
            PlayerRole newRole = oldRole == PlayerRole.Seeker ? PlayerRole.Runner : PlayerRole.Seeker;
            NetworkPlayer partner = null;
            foreach (var player in NetworkPlayer.All)
            {
                if (player == host || player.Status != PlayerStatus.Alive || player.Role != newRole) continue;
                partner = player;
                break;
            }

            CancelHealingFor(host.PlayerId);
            host.SetCrouching(false);
            host.SetTreatmentLocked(false);
            host.SetRole(newRole);

            if (partner != null)
            {
                CancelHealingFor(partner.PlayerId);
                partner.SetCrouching(false);
                partner.SetTreatmentLocked(false);
                partner.SetRole(oldRole);
            }

            Debug.Log($"[MARCO][Cheat] Host P{host.PlayerId}: {oldRole} → {newRole}" +
                      (partner != null ? $" · P{partner.PlayerId}: {newRole} → {oldRole}" : " · 역할 교환 대상 없음"));
        }

        private static bool TryGetFirstAliveRunner(out NetworkPlayer runner)
        {
            foreach (var player in NetworkPlayer.All)
            {
                if (player.Role != PlayerRole.Runner || player.Status != PlayerStatus.Alive) continue;
                runner = player;
                return true;
            }
            runner = null;
            Debug.Log("[MARCO][Cheat] 살아있는 도망자가 없음");
            return false;
        }
#endif

        [Server]
        internal void MarkGateOpened() => gateOpen.Value = true;

        // No valve id in the payload: the cue must not tell anyone where the valve is (기획서 6.1, 10-26).
        [ObserversRpc]
        internal void ValveOpenedObservers()
        {
            if (valveOpenedClip == null && SoundMap)
                valveOpenedClip = Resources.Load<AudioClip>("MarcoSound/ValveOpened");
            if (valveOpenedClip == null)
            {
                Debug.Log("[MARCO] 밸브 개방 완료음 (에셋 없음)");
                return;
            }
            if (valveOpenedSource == null)
            {
                valveOpenedSource = gameObject.AddComponent<AudioSource>();
                valveOpenedSource.playOnAwake = false;
                valveOpenedSource.spatialBlend = 0f; // 2D: no direction, no distance
            }
            valveOpenedSource.PlayOneShot(valveOpenedClip);
        }

        [Server]
        internal void SetResult(RoundResult value) => result.Value = value;

        [Server]
        internal void MarkLastSurvivorPhase() => lastSurvivorPhase.Value = true;

        [Server]
        internal void MarkDrainHatchActivated(DrainHatchId id)
        {
            activeDrainHatch.Value = id;
            hasDrainHatch.Value = true;
        }
    }
}
