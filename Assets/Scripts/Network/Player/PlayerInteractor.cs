using FishNet.Connection;
using FishNet.Object;
using Marco.Core.WinCondition;
using Marco.Network.Character;
using Marco.Network.Escape;
using Marco.Network.Round;
using Marco.Network.Valves;
using Marco.Network.Vision;
using UnityEngine;

namespace Marco.Network.Player
{
    // On the player prefab. The owner's input becomes ServerRpcs; the server re-checks range, role
    // and status (NetworkRound / WinCondition via IPlayerRoster). Clients decide nothing.
    // E: Runner pickup/treatment, exit, drain hatch or valve. G starts a bandage channel; Q/right-click uses Clicker.
    // Left click: swing (Seeker); the server decides the tag and all clients play the attack.
    [RequireComponent(typeof(NetworkPlayer))]
    public sealed partial class PlayerInteractor : NetworkBehaviour
    {
        private NetworkPlayer player;
        private ValveId? workingValve;
        internal ValveId? WorkingValve => workingValve;
        private DrainHatchId? workingDrain;
        private bool workingTreatment;
        private bool workingBandage;
        private bool patientCancelSent;
        private int selectedItemSlot = 1;
        private bool aimingDecoy;
        private DecoyTrajectoryPreview decoyPreview;
        // [12-02 플레이테스트 D] 출구에서 E 길게 누르기. 본인(owner)은 진행 게이지만, 확정은 서버(serverEscapeHoldStart)가 한다.
        private float localEscapeHoldStart = -1f;
        private float serverEscapeHoldStart = -1f;
        private bool escapeZone;   // 이번 프레임에 탈출 구역(상자 안 · 게이트 열림 · 가능 상태)이라 E가 탈출용
        public bool IsHoldingEscape => localEscapeHoldStart >= 0f;
        public float EscapeHoldFraction
        {
            get
            {
                var round = NetworkRound.Instance;
                return localEscapeHoldStart < 0f || round == null ? 0f
                    : Mathf.Clamp01((Time.time - localEscapeHoldStart) / Mathf.Max(0.1f, round.EscapeHoldSeconds));
            }
        }
        // Owner-side swing cooldown. It starts when the server's answer arrives, so it always ends
        // after the server's own cooldown and never sends a request the server would reject.
        private bool swingPending;
        private float nextSwingTime;
        private float swingCooldownDuration;
        private const float ValveDiveHintSeconds = 2.5f;
        private float valveDiveHintUntil;

        // Seeker only: seconds left on the swing cooldown, for the HUD.
        public float SwingCooldownRemaining => Mathf.Max(0, nextSwingTime - Time.time);
        public float SwingCooldownFraction => Mathf.Clamp01(SwingCooldownRemaining / Mathf.Max(0.01f, swingCooldownDuration));
        public bool SwingPending => swingPending;
        // 연출 15.3 · 4.2: the server confirmed this owner's swing (Missed / Wounded / Echoed). Presentation only.
        public event System.Action<SwingResult> LocalSwingConfirmed;
        // Owner only: the server just turned down an underwater valve (B · E) because we were not diving.
        public bool ShowsValveDiveHint => Time.time < valveDiveHintUntil;
        public int SelectedItemSlot => selectedItemSlot;
        public bool IsAimingDecoy => aimingDecoy;

        public bool CanEscape(NetworkRound round) =>
            IsOwner && Cursor.lockState == CursorLockMode.Locked && round != null &&
            round.GateOpen && round.Result == RoundResult.InProgress && player.Role == PlayerRole.Runner &&
            player.Status == PlayerStatus.Alive && !player.HasHealingAction && !player.IsPlacingSoundCan &&
            !workingBandage && !workingTreatment && workingValve == null && workingDrain == null &&
            ExitView.AnyInEscapeBox(transform.position, round.InteractRange);

        public bool CanTreatNearbyRunner
        {
            get
            {
                var round = NetworkRound.Instance;
                return IsOwner && player != null && player.Role == PlayerRole.Runner &&
                    player.Status == PlayerStatus.Alive && !player.HasHealingAction && round != null &&
                    (player.SoundCanStage != SoundCanStage.None || !round.TryFindSoundCanPickup(transform.position, out _)) &&
                    (player.DecoyCount > 0 || !round.TryFindDecoyPickup(transform.position, out _)) &&
                    (player.ClickerCount > 0 || !round.TryFindClickerPickup(transform.position, round.ClickerInteractRange, out _)) &&
                    (!round.HasBandageCapacity(player) || !round.TryFindBandagePickup(transform.position, round.InteractRange, out _)) &&
                    round.TryFindInjuredRunner(player, round.InteractRange, out _);
            }
        }

        internal string NearbyPickupHint(NetworkRound round)
        {
            if (!IsOwner || player.Role != PlayerRole.Runner || player.Status != PlayerStatus.Alive ||
                Cursor.lockState != CursorLockMode.Locked || round.Result != RoundResult.InProgress ||
                round.IsStartLocked(player.Role) || player.HasHealingAction || player.IsPlacingSoundCan ||
                workingBandage || workingTreatment || workingValve != null || workingDrain != null) return null;

            var position = transform.position;
            if (player.SoundCanStage == SoundCanStage.None && round.TryFindSoundCanPickup(position, out int can))
                return !GetComponent<PlayerMovement>().IsSwimming && HasPickupPath(position, SoundCanConfig.PickupPositions[can])
                    ? "[E] 소리통 획득" : null;
            if (player.DecoyCount == 0 && round.TryFindDecoyPickup(position, out int duck))
                return HasPickupPath(position, DecoyConfig.PickupPositions[duck]) ? "[E] 오리 획득" : null;
            if (player.ClickerCount == 0 && round.TryFindClickerPickup(position, round.ClickerInteractRange, out _))
                return "[E] 찰칵이 획득";
            return round.HasBandageCapacity(player) && round.TryFindBandagePickup(position, round.InteractRange, out _)
                ? "[E] 붕대 획득" : null;
        }

        private static bool HasPickupPath(Vector3 position, Vector3 pickup) =>
            !DecoyBallistics.Cast(position + Vector3.up * .5f, pickup - position, out _);

        private void Awake() => player = GetComponent<NetworkPlayer>();

        private void Update()
        {
            if (IsServerInitialized) TickServerEscapeHold();
            if (!IsOwner) return;
            var round = NetworkRound.Instance;
            if (round == null) { aimingDecoy = false; return; }

            // §3.2 노크 (G): only an eliminated Echo asks — escapees and mid-round joiners never send it. The HUD
            // values are display only; the server re-checks everything (NetworkRound.ServerEchoKnock).
            EchoKnockLocal.Observe(player.IsEcho && round.Result == RoundResult.InProgress, Time.time);
            if (player.IsEcho && Cursor.lockState == CursorLockMode.Locked && Input.GetKeyDown(KeyCode.G) &&
                EchoKnockLocal.TryRequest(Time.time))
                EchoKnock();
            // Every other Echo body input is ignored: escapees and mid-round joiners have no valve,
            // drain, item, tag, treatment or knock (3.3-3). The server rejects them too (TryGetAliveRunner).
            if (player.HasEchoBody)
            {
                DropLocalWork();
                ResetLocalEscapeHold(send: false);
                return;
            }
            TickLocalEscapeHold(round);

            bool locked = Cursor.lockState == CursorLockMode.Locked;
            bool held = Input.GetKey(KeyCode.E) && locked;
            float range = round.InteractRange;

            if (locked && player.Role == PlayerRole.Runner && player.Status == PlayerStatus.Alive)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1)) selectedItemSlot = 1;
                else if (Input.GetKeyDown(KeyCode.Alpha2)) selectedItemSlot = 2;
                else if (Input.GetKeyDown(KeyCode.Alpha3)) selectedItemSlot = 3;
                else if (Input.GetKeyDown(KeyCode.Alpha4)) selectedItemSlot = 4;
            }

            if (!player.HasHealingAction) patientCancelSent = false;
            bool inWater = GetComponent<PlayerMovement>().IsSwimming;
            if (workingBandage)
            {
                // 7절 · 부록 A [붕대]: 질주하면 취소. 8절 "수중 붕대 불가" → 사용 중 물에 들어가도 취소(스펙 해석, 11-14).
                if (!Input.GetKey(KeyCode.G) || !locked || Input.GetKey(KeyCode.LeftShift) || inWater)
                {
                    CancelHealingServer();
                    workingBandage = false;
                }
            }
            else if (locked && selectedItemSlot == 1 && Input.GetKeyDown(KeyCode.G) && !workingTreatment &&
                     workingValve == null && workingDrain == null && player.Role == PlayerRole.Runner &&
                     player.Status == PlayerStatus.Alive && !inWater && !Input.GetKey(KeyCode.LeftShift))
            {
                BeginBandageServer();
                workingBandage = true;
            }

            if (workingBandage)
            {
                // G must remain held for the entire six second bandage channel.
            }
            else if (workingValve is ValveId valve)
            {
                // Releasing E or walking away both end the work.
                if (!held || ((valve == ValveId.B || valve == ValveId.E) && GetComponent<PlayerMovement>().IsSwimming && !GetComponent<PlayerMovement>().IsDiving) || !ValveView.TryGet(valve, out var view) || !view.IsInRange(transform.position, range))
                {
                    EndWorkServer(valve);
                    workingValve = null;
                }
            }
            else if (workingDrain is DrainHatchId drain)
            {
                if (!held || (GetComponent<PlayerMovement>().IsSwimming && !GetComponent<PlayerMovement>().IsDiving) || !DrainHatchView.TryGet(drain, out var view) || !view.IsInRange(transform.position, range))
                {
                    EndDrainWorkServer(drain);
                    workingDrain = null;
                }
            }
            else if (workingTreatment)
            {
                if (!held)
                {
                    CancelHealingServer();
                    workingTreatment = false;
                }
            }
            // 3.3-2 · 부록 A [동료 치료]: 대상(환자)이 이동 키를 누르면 치료가 취소된다. The lock stays — the press cancels,
            // and movement starts the frame the server releases the lock (11-14). Once per treatment.
            else if (player.HasHealingAction && !player.HealingActionIsBandage && player.IsTreatmentLocked)
            {
                if (!patientCancelSent && locked && (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) ||
                    Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D)))
                {
                    CancelHealingServer();
                    patientCancelSent = true;
                }
            }
            else if (Input.GetKeyDown(KeyCode.E) && held && !escapeZone && player.Status == PlayerStatus.Alive && !player.IsPlacingSoundCan)
            {
                // Only on a fresh press: an opened valve drops its workers, and INTERFACES.md §4
                // expects a new TryBeginWork (release and press again) to rework it.
                BeginInteraction(round, range);
            }

            if (locked && Input.GetMouseButtonDown(0) && player.Role == PlayerRole.Seeker) Swing(round);
            bool useClickerPressed = Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Q);
            HandleDecoyThrow(round, locked, Input.GetKeyDown(KeyCode.G), Input.GetKeyUp(KeyCode.G));
            TickSoundCanInput(round, locked);
            if (locked && useClickerPressed && !workingBandage && player.Role == PlayerRole.Runner &&
                player.Status == PlayerStatus.Alive && player.ClickerCount > 0 && !player.IsPlacingSoundCan)
                UseClickerServer();
        }

        // Escaped (or tagged) mid-action: the server already dropped the work, so only forget it here.
        // No release RPCs — the server ignores them for a player who is no longer alive anyway.
        private void DropLocalWork()
        {
            workingValve = null;
            workingDrain = null;
            workingTreatment = false;
            workingBandage = false;
            aimingDecoy = false;
            CancelSoundCanCapture();
        }

        private bool CanAimDecoy(NetworkRound round, bool locked) => locked && selectedItemSlot == 3 &&
            !workingBandage && !workingTreatment && workingValve == null && workingDrain == null &&
            player.Role == PlayerRole.Runner && player.Status == PlayerStatus.Alive && player.DecoyCount > 0 &&
            !player.HasHealingAction && !player.IsTreatmentLocked &&
            round.Mode != RoundMode.NotStarted && round.Result == RoundResult.InProgress &&
            !round.IsStartLocked(player.Role) && !GetComponent<PlayerMovement>().IsSwimming;

        private void HandleDecoyThrow(NetworkRound round, bool locked, bool pressed, bool released)
        {
            // Losing eligibility cancels without consuming an item or sending a throw request.
            if (!CanAimDecoy(round, locked)) { aimingDecoy = false; return; }
            if (pressed) aimingDecoy = true;
            if (!released || !aimingDecoy) return;
            aimingDecoy = false;
            var camera = GetComponentInChildren<Camera>();
            if (camera != null) ThrowDecoyServer(camera.transform.forward);
        }

        private void LateUpdate()
        {
            if (!IsOwner || !aimingDecoy) return;
            var round = NetworkRound.Instance;
            if (round == null || !CanAimDecoy(round, Cursor.lockState == CursorLockMode.Locked))
            { aimingDecoy = false; return; }
            var camera = GetComponentInChildren<Camera>();
            var rings = GetComponentInChildren<WalkingFootRings>();
            if (camera == null || rings == null) return;
            decoyPreview ??= new DecoyTrajectoryPreview();
            decoyPreview.Draw(camera, DecoyBallistics.Origin(transform.position, player.IsCrouching),
                camera.transform.forward, rings.RingShader);
        }

        private void OnApplicationFocus(bool focused) { if (!focused) { aimingDecoy = false; CancelSoundCanCapture(); } }
        private void OnApplicationPause(bool paused) { if (paused) { aimingDecoy = false; CancelSoundCanCapture(); } }
        private void OnDisable() { aimingDecoy = false; decoyPreview?.Dispose(); decoyPreview = null; CancelSoundCanCapture(); }
        private void OnDestroy() { decoyPreview?.Dispose(); decoyPreview = null; StopSoundCanCapture(); }

        // Clicks during the cooldown (or while the last swing is unanswered) send nothing (기획서 3.1-2).
        private void Swing(NetworkRound round)
        {
            if (swingPending || Time.time < nextSwingTime)
            {
                NetworkRound.LogTagFail("client", swingPending ? "pending" : "cooldown", $"seeker=P{player.PlayerId} left={nextSwingTime - Time.time:0.00}");
                return;
            }
            swingPending = true;
            bool inReach = round.TryFindTagTarget(transform, round.TagRadius, out _);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!inReach) NetworkRound.LogTagFail("client", null, $"seeker=P{player.PlayerId} " + round.DescribeTagMiss(transform, round.TagRadius));
#endif
            SwingServer(inReach);
        }

        private void BeginInteraction(NetworkRound round, float range)
        {
            if (player.Role == PlayerRole.Runner && player.SoundCanStage == SoundCanStage.None &&
                round.TryFindSoundCanPickup(transform.position, out int soundCanIndex))
            {
                PickupSoundCanServer(soundCanIndex);
            }
            else if (player.Role == PlayerRole.Runner && player.DecoyCount == 0 &&
                round.TryFindDecoyPickup(transform.position, out int decoyIndex))
            {
                PickupDecoyServer(decoyIndex);
            }
            else if (player.Role == PlayerRole.Runner && player.ClickerCount == 0 &&
                round.TryFindClickerPickup(transform.position, round.ClickerInteractRange, out int clickerIndex))
            {
                PickupClickerServer(clickerIndex);
            }
            else if (player.Role == PlayerRole.Runner && round.HasBandageCapacity(player) &&
                round.TryFindBandagePickup(transform.position, range, out int pickupIndex))
            {
                PickupBandageServer(pickupIndex);
            }
            else if (player.Role == PlayerRole.Runner && round.TryFindInjuredRunner(player, range, out _))
            {
                BeginTreatmentServer();
                workingTreatment = true;
            }
            else if (round.TryGetActiveDrainHatch(out var drain) &&
                     DrainHatchView.TryGet(drain, out var view) && view.IsInRange(transform.position, range))
            {
                BeginDrainWorkServer(drain);
                workingDrain = drain;
            }
            else if (TryFindNearestValve(range, out var valve))
            {
                BeginWorkServer(valve);
                workingValve = valve;
            }
        }

        public override void OnStopClient()
        {
            StopSoundCanCapture();
            base.OnStopClient();
            workingValve = null;
            workingDrain = null;
            workingTreatment = false;
            workingBandage = false;
            swingPending = false;
            nextSwingTime = 0;
            swingCooldownDuration = 0;
            aimingDecoy = false;
            decoyPreview?.Dispose();
            decoyPreview = null;
        }

        private bool TryFindNearestValve(float range, out ValveId nearest)
        {
            nearest = default;
            float best = float.MaxValue;
            foreach (var view in ValveView.All)
            {
                float distance = (view.transform.position - transform.position).sqrMagnitude;
                if (distance >= best || !view.IsInRange(transform.position, range)) continue;
                best = distance;
                nearest = view.Id;
            }
            return best < float.MaxValue;
        }

        // Any rejection (inactive, already open, not a Runner, out of range) gets the same jam cue, so the
        // reply never tells the Seeker or anyone else which valves are active (기획서 6.1-0, 10-26).
        // B · E pressed without diving get a dive hint instead of the jam; the server decides it before the
        // active set, the same for every B · E, so it reveals nothing either.
        [ServerRpc]
        private void BeginWorkServer(ValveId valveId)
        {
            var round = NetworkRound.Instance;
            var reply = round != null ? round.TryBeginWork(OwnerId, valveId, transform.position) : ValveWorkReply.Jammed;
            if (reply == ValveWorkReply.Jammed) ValveJamTarget(Owner, valveId);
            else if (reply == ValveWorkReply.NeedsDive) ValveNeedsDiveTarget(Owner, valveId);
        }

        [TargetRpc]
        private void ValveNeedsDiveTarget(NetworkConnection conn, ValveId valveId)
        {
            if (workingValve == valveId) workingValve = null;
            valveDiveHintUntil = Time.time + ValveDiveHintSeconds;
        }

        // Local only: just the presser hears it, and it makes no pulse (기획서 6.1-0).
        [TargetRpc]
        private void ValveJamTarget(NetworkConnection conn, ValveId valveId)
        {
            if (workingValve == valveId) workingValve = null;
            if (ValveView.TryGet(valveId, out var view)) view.PlayJam();
        }

        [ServerRpc]
        private void EndWorkServer(ValveId valveId) => NetworkRound.Instance?.EndWork(OwnerId, valveId);

        [ServerRpc]
        private void BeginDrainWorkServer(DrainHatchId drainHatchId) =>
            NetworkRound.Instance?.TryBeginDrainWork(OwnerId, drainHatchId, transform.position);

        [ServerRpc]
        private void EndDrainWorkServer(DrainHatchId drainHatchId) => NetworkRound.Instance?.EndDrainWork(OwnerId, drainHatchId);

        // [12-02 플레이테스트 D] 탈출은 E 길게 누르기: 즉시 탈출 RPC(EscapeServer)는 없앴다. 본인은 시작 · 취소만 알리고,
        // 서버가 시작 시각부터 EscapeHoldSeconds가 지나는 동안 조건이 유지되는지 매 프레임 보고 확정(TryEscape)한다.
        [ServerRpc]
        private void BeginEscapeHoldServer()
        {
            var round = NetworkRound.Instance;
            serverEscapeHoldStart = round != null && ServerEscapeEligible(round) ? Time.time : -1f;
        }

        [ServerRpc]
        private void CancelEscapeHoldServer() => serverEscapeHoldStart = -1f;

        internal void ServerCancelEscapeHold() => serverEscapeHoldStart = -1f;

        private bool ServerEscapeEligible(NetworkRound round) =>
            round.GateOpen && round.Result == RoundResult.InProgress && player.Role == PlayerRole.Runner &&
            player.Status == PlayerStatus.Alive && !player.HasHealingAction &&
            ExitView.AnyInEscapeBox(transform.position, round.InteractRange);

        private void TickServerEscapeHold()
        {
            if (serverEscapeHoldStart < 0f) return;
            var round = NetworkRound.Instance;
            if (round == null || !ServerEscapeEligible(round)) { serverEscapeHoldStart = -1f; return; }   // 범위 이탈 · 상태 변화 → 초기화
            if (Time.time - serverEscapeHoldStart < round.EscapeHoldSeconds) return;
            serverEscapeHoldStart = -1f;
            round.TryEscape(OwnerId, transform.position);
        }

        // Owner side: the E key + the gauge only. A fresh E press inside the zone starts the hold (and takes priority over every other E
        // interaction there — the E branch of Update skips BeginInteraction while escapeZone); releasing E, leaving the zone
        // (or any state that makes CanEscape false, such as a hit that wounds nothing but the server cancels anyway) ends it.
        private void TickLocalEscapeHold(NetworkRound round)
        {
            escapeZone = CanEscape(round);
            bool e = Input.GetKey(KeyCode.E) && Cursor.lockState == CursorLockMode.Locked;
            if (localEscapeHoldStart >= 0f)
            {
                if (!escapeZone || !e) { localEscapeHoldStart = -1f; CancelEscapeHoldServer(); }
                return;
            }
            if (escapeZone && e && Input.GetKeyDown(KeyCode.E))
            {
                localEscapeHoldStart = Time.time;
                BeginEscapeHoldServer();
            }
        }

        private void ResetLocalEscapeHold(bool send)
        {
            escapeZone = false;
            localEscapeHoldStart = -1f;   // the server drops its own hold the moment the player stops being an eligible alive Runner
        }

        // §3.2 · 14.3 EchoKnock: no payload; the server takes the requester from the connection and re-checks everything.
        [ServerRpc]
        private void EchoKnock() => NetworkRound.Instance?.ServerEchoKnock(OwnerId);

        [ServerRpc]
        private void PickupBandageServer(int pickupIndex) =>
            NetworkRound.Instance?.TryPickupBandage(OwnerId, pickupIndex, transform.position);

        [ServerRpc]
        private void PickupClickerServer(int pickupIndex) =>
            NetworkRound.Instance?.TryPickupClicker(OwnerId, pickupIndex);

        [ServerRpc]
        private void UseClickerServer() => NetworkRound.Instance?.TryUseClicker(OwnerId);

        [ServerRpc]
        private void PickupDecoyServer(int index) => NetworkRound.Instance?.TryPickupDecoy(OwnerId, index);

        [ServerRpc]
        private void ThrowDecoyServer(Vector3 aim) => NetworkRound.Instance?.TryThrowDecoy(OwnerId, aim);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public void RequestClickerFlashTest() => ClickerFlashTestServer();

        [ServerRpc]
        private void ClickerFlashTestServer() => NetworkRound.Instance?.TryClickerFlashTest(OwnerId);
#endif

        [ServerRpc]
        private void BeginBandageServer() => NetworkRound.Instance?.TryBeginBandage(OwnerId);

        [ServerRpc]
        private void BeginTreatmentServer() => NetworkRound.Instance?.TryBeginTreatment(OwnerId);

        [ServerRpc]
        private void CancelHealingServer() => NetworkRound.Instance?.CancelHealingAction(OwnerId);

        [ServerRpc]
        private void SwingServer(bool targetInReach)
        {
            var round = NetworkRound.Instance;
            var result = round != null ? round.TrySwing(OwnerId, transform, targetInReach) : SwingResult.Rejected;
            if (result != SwingResult.Rejected) SwingObservers();
            SwingResultTarget(Owner, result);
        }

        // Hit or miss, every client (owner included) plays the accepted swing — the same motion for both.
        [ObserversRpc]
        private void SwingObservers()
        {
            if (TryGetComponent(out CharacterMotion motion)) motion.PlayAttack();
        }

        [TargetRpc]
        private void SwingResultTarget(NetworkConnection conn, SwingResult result)
        {
            swingPending = false;
            var round = NetworkRound.Instance;
            if (round == null || result == SwingResult.Rejected) return;
            swingCooldownDuration = result == SwingResult.Missed ? round.TagMissCooldown : round.TagHitCooldown;
            nextSwingTime = Time.time + swingCooldownDuration;
            if (result == SwingResult.Missed) round.PlaySeekerSwingAudio();
            else round.PlaySeekerAttackAudio();
            LocalSwingConfirmed?.Invoke(result);
        }
    }
}
