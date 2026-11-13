using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;
using NetPlayer = Photon.Realtime.Player;

// 저장 파일이 아닌 현재 Photon 방에만 보관하는 승인/완료 기록입니다.
[Serializable]
public class SleepSessionState
{
    public List<SleepEntry> sleepers = new List<SleepEntry>();
    public List<SleepRequestResult> requests = new List<SleepRequestResult>();
    public double countdownStarted = -1d;
    public double countdownWakeTarget = -1d; // 전원 취침 확인 때 고정한 기상 시각이며 확인 대기 중에는 다시 계산하지 않습니다.
    public string roster;
    public SleepRound round;
    public bool wakeAtTime = true;
    public double wakeAfterSeconds = 3600d;
    public int wakeHour = 5;
    public int wakeMinute;
}
[Serializable]
public class SleepEntry
{
    public int actor;
    public int playerView;
    public int bedView;
    public string grantId;
    public float healInterval;
    public float healAmount;
    public Vector3 awakePosition;
}
[Serializable]
public class SleepRequestResult
{
    public int actor;
    public string requestId;
    public bool accepted;
}
[Serializable]
public class SleepRound
{
    public string id;
    public double fromSeconds;
    public double toSeconds;
    public float rate;
    public List<SleepEntry> targets = new List<SleepEntry>();
    public List<int> acknowledged = new List<int>();
    public bool completed;
    public bool HasCommittedId => !string.IsNullOrEmpty(id);
}
[Serializable]
internal class SleepPresence
{
    public string sessionId;
    public int playerView;
    public bool canSleep;
    public string appliedGrant;
}
[Serializable]
internal class SleepRequest
{
    public string sessionId;
    public string id;
    public int playerView;
    public int bedView;
    public bool sleep;
}
[Serializable]
internal class SleepReceipt
{
    public string sessionId;
    public string roundId;
    public int playerView;
    public PlayerData player;
}

public class SleepManager : MonoBehaviourPunCallbacks
{
    private const string PresenceKey = "sleep.ready";
    private const string RequestKey = "sleep.request";
    private const string ReceiptKey = "sleep.receipt";
    private const string DeferredSaveKey = "sleep.save.request";
    public static SleepManager Instance { get; private set; }
    [SerializeField, Min(0f)] private float confirmationSeconds = 3f;
    private GameTimeManager clock;
    private Player localPlayer;
    private string presenceJson;
    private SleepRequest pendingRequest;
    private double requestSentAt;
    private string pendingReceiptJson;
    private double receiptSentAt;
    private readonly HashSet<string> appliedRounds = new HashSet<string>();
    private readonly HashSet<string> cachedReceipts = new HashSet<string>();
    private bool resetCountdown;
    private bool restartConfirmation;
    private bool committingRound;
    private bool initialized;
    private string completedSaveRequest;
    public bool IsInitialized => initialized && clock != null && clock.IsClockReady;
    public bool IsSettling => committingRound || (clock?.SharedState?.sleep.round?.HasCommittedId == true && !clock.SharedState.sleep.round.completed);
    public bool HasDeferredSaveRequest => IsInitialized && PhotonNetwork.InRoom &&
        PhotonNetwork.CurrentRoom.CustomProperties[DeferredSaveKey] is string id &&
        id.StartsWith(clock.SessionId + ":", StringComparison.Ordinal) && id != completedSaveRequest;

    // 씬에 하나의 수면 관리자만 유지합니다.
    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    // 시계 준비 이후 로컬 플레이어를 등록하고 확정 수면 상태를 구독합니다.
    public void InitializeForSession(Player player)
    {
        if (player == null || !player.photonView.IsMine || GameTimeManager.Instance?.IsClockReady != true) return;
        if (clock != null) clock.SharedStateChanged -= ApplySharedState;
        clock = GameTimeManager.Instance;
        localPlayer = player;
        initialized = true;
        restartConfirmation = PhotonNetwork.IsMasterClient;
        clock.SharedStateChanged += ApplySharedState;
        PublishPresence();
        ApplySharedState();
    }

    // 준비/요청을 전달하고 방장만 승인·전원 판정·완료 확인을 처리합니다.
    private void Update()
    {
        if (!IsInitialized || !PhotonNetwork.InRoom) return;
        PublishPresence();
        ApplySharedState();
        if (pendingRequest != null && GameTimeManager.NetworkSecondsSince(requestSentAt) >= 1d) SendRequest();
        if (pendingReceiptJson != null && GameTimeManager.NetworkSecondsSince(receiptSentAt) >= 1d) SendReceipt();
        if (!PhotonNetwork.IsMasterClient || clock.IsPublishPending) return;
        committingRound = false;
        ProcessMasterState();
    }

    // 제거 시 구독과 로컬 잠금을 정리하고 다음 씬에는 취침 상태를 남기지 않습니다.
    private void OnDestroy()
    {
        if (Instance != this) return;
        if (clock != null) clock.SharedStateChanged -= ApplySharedState;
        foreach (var bed in Bed.ActiveBeds.ToArray()) if (bed != null) bed.ReleaseLocalSleeper();
        if (Instance == this) Instance = null;
    }

    // 준비 상태와 실제 침대 적용 완료 ID를 변경된 경우에만 서버로 전송합니다.
    private void PublishPresence()
    {
        if (localPlayer == null) return;
        var bed = Bed.ActiveBeds.FirstOrDefault(b => b != null && b.SleepingPlayer == localPlayer);
        var presence = new SleepPresence { sessionId = clock.SessionId, playerView = localPlayer.photonView.ViewID,
            canSleep = localPlayer.condition != null && localPlayer.condition.CanAct(false, true, true),
            appliedGrant = bed != null ? bed.GrantId : null };
        string json = JsonUtility.ToJson(presence);
        if (json == presenceJson) return;
        if (PhotonNetwork.LocalPlayer.SetCustomProperties(new Hashtable { [PresenceKey] = json })) presenceJson = json;
    }

    // 외부 입력은 취침 요청만 작성하며 서버 승인 전에는 이동하거나 잠그지 않습니다.
    public void RequestSleep(Bed bed, Player player)
    {
        QueueRequest(bed, player, true);
    }

    // 수동 기상과 빈사 해제 요청을 같은 승인 경로로 전달합니다.
    public void RequestWake(Bed bed, Player player)
    {
        QueueRequest(bed, player, false);
    }

    // 같은 진행 중 요청을 합치되 기상 요청은 아직 처리 중인 취침 요청을 대체합니다.
    private void QueueRequest(Bed bed, Player player, bool sleep)
    {
        if (!IsInitialized || IsSettling || player == null || player != localPlayer || bed == null || !player.photonView.IsMine) return;
        if (sleep && (!bed.IsAvailable || !player.condition.CanAct(true, true, true))) return;
        if (pendingRequest != null && pendingRequest.bedView == bed.ViewId && pendingRequest.sleep == sleep) return;
        pendingRequest = new SleepRequest { sessionId = clock.SessionId, id = Guid.NewGuid().ToString("N"),
            playerView = player.photonView.ViewID, bedView = bed.ViewId, sleep = sleep };
        SendRequest();
    }

    // 소유자 속성에 요청을 남겨 패킷 재전송이나 방장 교체 후에도 같은 ID로 처리합니다.
    private void SendRequest()
    {
        if (pendingRequest == null || !PhotonNetwork.InRoom) return;
        requestSentAt = PhotonNetwork.Time;
        PhotonNetwork.LocalPlayer.SetCustomProperties(new Hashtable { [RequestKey] = JsonUtility.ToJson(pendingRequest) });
    }

    // JSON 속성을 읽을 때 다른 세션이나 잘못된 형식의 데이터가 예외를 전파하지 않게 합니다.
    private static T ReadProperty<T>(NetPlayer actor, string key) where T : class
    {
        if (!(actor.CustomProperties[key] is string json)) return null;
        try { return JsonUtility.FromJson<T>(json); }
        catch (Exception) { return null; }
    }

    // 현재 접속 중인 참가자만 판정에 포함하고 로딩 중인 참가자는 준비 완료까지 기다립니다.
    private NetPlayer[] ActivePlayers() => PhotonNetwork.PlayerList.Where(p => !p.IsInactive).OrderBy(p => p.ActorNumber).ToArray();

    // 요청의 플레이어 소유권과 현재 세션 준비·빈사 상태를 함께 검증합니다.
    private bool TryGetReadyPlayer(NetPlayer actor, out Player player, out SleepPresence presence)
    {
        presence = ReadProperty<SleepPresence>(actor, PresenceKey);
        player = presence != null ? PhotonView.Find(presence.playerView)?.GetComponent<Player>() : null;
        return presence != null && presence.sessionId == clock.SessionId && presence.canSleep && player != null &&
            player.photonView.OwnerActorNr == actor.ActorNumber && player.condition != null &&
            player.condition.CanAct(false, true, true);
    }

    // 방장만 요청을 승인하고 참가자/침대 변화가 있으면 기존 3초 대기를 무효화합니다.
    private void ProcessMasterState()
    {
        var next = clock.CopyState();
        var sleep = next.sleep;
        var actors = ActivePlayers();
        // Unity의 인라인 직렬화가 null을 빈 객체로 복원해도 처리 ID가 없는 정산은 무시합니다.
        if (sleep.round?.HasCommittedId == true)
        {
            CollectReceipts(next, actors);
            if (!sleep.round.completed || clock.IsPublishPending) return;
        }
        string roster = string.Join(",", actors.Select(p => p.ActorNumber));
        bool changed = false;
        bool cancel = resetCountdown || sleep.roster != roster;
        resetCountdown = false;
        bool restart = restartConfirmation;
        restartConfirmation = false;
        if (sleep.roster != roster) { sleep.roster = roster; changed = true; }
        int removed = sleep.sleepers.RemoveAll(entry => !actors.Any(a => a.ActorNumber == entry.actor &&
            TryGetReadyPlayer(a, out var p, out _) && p.photonView.ViewID == entry.playerView) ||
            Bed.Find(entry.bedView) == null);
        if (removed > 0) { cancel = true; changed = true; }
        sleep.requests.RemoveAll(r => !actors.Any(a => a.ActorNumber == r.actor));

        foreach (var actor in actors)
        {
            var request = ReadProperty<SleepRequest>(actor, RequestKey);
            if (request == null || request.sessionId != clock.SessionId || string.IsNullOrEmpty(request.id) ||
                sleep.requests.Any(r => r.actor == actor.ActorNumber && r.requestId == request.id)) continue;
            bool accepted = false;
            var entry = sleep.sleepers.FirstOrDefault(e => e.actor == actor.ActorNumber);
            if (!request.sleep)
            {
                // 기상은 빈사 중에도 허용하되 다른 플레이어의 침대 점유를 해제하지 못합니다.
                if (entry != null && entry.playerView == request.playerView && entry.bedView == request.bedView)
                { sleep.sleepers.Remove(entry); accepted = true; cancel = true; }
            }
            else if (entry == null && TryGetReadyPlayer(actor, out var player, out _) &&
                player.photonView.ViewID == request.playerView)
            {
                Bed bed = Bed.Find(request.bedView);
                if (bed != null && bed.IsConfigured && !sleep.sleepers.Any(e => e.bedView == request.bedView))
                {
                    sleep.sleepers.Add(new SleepEntry { actor = actor.ActorNumber, playerView = request.playerView,
                        bedView = request.bedView, grantId = request.id, healInterval = bed.HealInterval,
                        healAmount = bed.HealAmount, awakePosition = bed.awakePoint.position });
                    accepted = true;
                }
            }
            sleep.requests.RemoveAll(r => r.actor == actor.ActorNumber);
            sleep.requests.Add(new SleepRequestResult { actor = actor.ActorNumber, requestId = request.id, accepted = accepted });
            changed = true;
        }

        bool allSleeping = actors.Length > 0 && actors.All(a =>
            TryGetReadyPlayer(a, out var p, out var presence) &&
            sleep.sleepers.Any(e => e.actor == a.ActorNumber && e.playerView == p.photonView.ViewID && e.grantId == presence.appliedGrant));
        if (cancel || !allSleeping)
        {
            if (sleep.countdownStarted >= 0d || sleep.countdownWakeTarget >= 0d)
            { ClearCountdown(sleep); changed = true; }
        }
        else if (sleep.countdownStarted < 0d)
        {
            sleep.countdownStarted = PhotonNetwork.Time;
            sleep.countdownWakeTarget = sleep.wakeAtTime
                ? CalculateWakeTarget(clock.ElapsedGameSeconds, true, 0d, sleep.wakeHour, sleep.wakeMinute) : -1d;
            changed = true;
        }
        else
        {
            double current = clock.ElapsedGameSeconds;
            // 목표에 먼저 도달했다면 3초 확인이나 방장 교체의 재확인을 기다리지 않고 자연 기상합니다.
            if (sleep.wakeAtTime && sleep.countdownWakeTarget >= 0d && current >= sleep.countdownWakeTarget)
            { CommitWakeRound(next, current, current); return; }
            if (restart)
            { sleep.countdownStarted = PhotonNetwork.Time; changed = true; }
            else if (GameTimeManager.NetworkSecondsSince(sleep.countdownStarted) >= confirmationSeconds)
            {
                // 기간 지정은 확정 시각부터 계산하고 시각 지정은 취침 시작 때 고정한 목표를 사용합니다.
                double target = sleep.wakeAtTime ? sleep.countdownWakeTarget
                    : CalculateWakeTarget(current, false, sleep.wakeAfterSeconds, 0, 0);
                CommitWakeRound(next, current, target);
                return;
            }
        }
        if (changed) clock.TryPublish(next);
    }

    // 취침 조건이 해제되거나 설정이 바뀌면 확인 대기와 해당 대기의 목표 시각을 함께 지웁니다.
    private static void ClearCountdown(SleepSessionState sleep)
    {
        sleep.countdownStarted = -1d;
        sleep.countdownWakeTarget = -1d;
    }

    // 시간 이동과 기상을 같은 처리 ID로 확정하며 자연 기상 때는 공통 시계 기준을 그대로 유지합니다.
    private void CommitWakeRound(GameClockState next, double from, double target)
    {
        target = Math.Max(from, target);
        var sleep = next.sleep;
        sleep.round = new SleepRound { id = Guid.NewGuid().ToString("N"), fromSeconds = from, toSeconds = target,
            rate = next.rate, targets = new List<SleepEntry>(sleep.sleepers) };
        sleep.sleepers.Clear();
        ClearCountdown(sleep);
        if (target > from)
        {
            next.baseGameSeconds = target;
            next.baseNetworkTime = PhotonNetwork.Time;
        }
        committingRound = true;
        if (!clock.TryPublish(next)) committingRound = false;
    }

    // 확정 취침/기상만 실제 침대에 적용하며 처리 ID별로 회복은 한 번만 실행합니다.
    private void ApplySharedState()
    {
        if (!IsInitialized) return;
        var sleep = clock.SharedState.sleep;
        if (pendingRequest != null && sleep.requests.Any(r => r.actor == PhotonNetwork.LocalPlayer.ActorNumber && r.requestId == pendingRequest.id))
            pendingRequest = null;
        var round = sleep.round;
        var target = round?.targets.FirstOrDefault(e => e.actor == PhotonNetwork.LocalPlayer.ActorNumber &&
            localPlayer != null && e.playerView == localPlayer.photonView.ViewID);
        if (target != null && !appliedRounds.Contains(round.id))
        {
            var receipt = ReadProperty<SleepReceipt>(PhotonNetwork.LocalPlayer, ReceiptKey);
            if (receipt != null && receipt.sessionId == clock.SessionId && receipt.roundId == round.id && receipt.playerView == target.playerView)
                appliedRounds.Add(round.id);
            else if (!round.completed)
            {
                var bed = Bed.Find(target.bedView);
                // 원격 상호작용으로 player가 바뀌어도 승인된 취침자의 타이머만 정산합니다.
                double remainder = bed != null && bed.SleepingPlayer == localPlayer ? bed.PendingHealSeconds : 0d;
                // 자연 기상에는 건너뛴 시간이 없으므로 이미 수행한 일반 회복 외에 추가 회복을 지급하지 않습니다.
                float heal = round.toSeconds > round.fromSeconds
                    ? Bed.CalculateRecovery(round.toSeconds - round.fromSeconds, round.rate, remainder, target.healInterval, target.healAmount) : 0f;
                appliedRounds.Add(round.id);
                localPlayer.condition.RecoverFatigue(heal);
                if (bed != null) bed.ApplyWake();
                else
                {
                    // 침대를 찾지 못해도 수면 중 걸었던 물리 잠금을 남기지 않습니다.
                    localPlayer.SetPhysicsLocked(false);
                    localPlayer.TeleportTo(target.awakePosition);
                    localPlayer.condition.SetIsBusy(false);
                    localPlayer.ForceSyncState();
                }
                var completed = new SleepReceipt { sessionId = clock.SessionId, roundId = round.id,
                    playerView = target.playerView, player = localPlayer.ToPlayerData() };
                pendingReceiptJson = JsonUtility.ToJson(completed);
                SendReceipt();
            }
        }
        foreach (var bed in Bed.ActiveBeds.ToArray())
        {
            if (bed == null) continue;
            var entry = sleep.sleepers.FirstOrDefault(e => e.bedView == bed.ViewId);
            if (entry != null)
            {
                var owner = PhotonView.Find(entry.playerView)?.GetComponent<Player>();
                if (owner != null) bed.ApplySleep(owner, entry);
            }
            else if (bed.SleepingPlayer != null || !bed.IsAvailable) bed.ApplyWake();
        }
        if (round?.HasCommittedId != true || round.completed) committingRound = false;
        if (round?.acknowledged.Contains(PhotonNetwork.LocalPlayer.ActorNumber) == true) pendingReceiptJson = null;
    }

    // 완료 확인이 방 공유 상태에 기록될 때까지 같은 영수증만 재전송합니다.
    private void SendReceipt()
    {
        receiptSentAt = PhotonNetwork.Time;
        PhotonNetwork.LocalPlayer.SetCustomProperties(new Hashtable { [ReceiptKey] = pendingReceiptJson });
    }

    // 저장 보류 요청도 방에 남겨 정산 중 방장이 나가도 새 방장이 이어서 저장합니다.
    public void DeferSaveRequest()
    {
        if (!IsInitialized || !PhotonNetwork.IsMasterClient || HasDeferredSaveRequest) return;
        PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable
            { [DeferredSaveKey] = clock.SessionId + ":" + Guid.NewGuid().ToString("N") });
    }

    // 실제 저장 성공 후에만 보류 요청을 해제하며 서버 응답 대기 중 재저장을 막습니다.
    public void CompleteDeferredSave()
    {
        if (!IsInitialized || !PhotonNetwork.IsMasterClient) return;
        completedSaveRequest = PhotonNetwork.CurrentRoom.CustomProperties[DeferredSaveKey] as string;
        if (completedSaveRequest != null)
            PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { [DeferredSaveKey] = null });
    }

    // 소유자의 기상 후 상태를 저장 캐시에 반영한 뒤 같은 처리 ID의 완료를 기록합니다.
    private void CollectReceipts(GameClockState next, NetPlayer[] actors)
    {
        bool changed = false;
        var round = next.sleep.round;
        foreach (var target in round.targets)
        {
            var actor = actors.FirstOrDefault(a => a.ActorNumber == target.actor);
            if (actor == null) continue;
            var receipt = ReadProperty<SleepReceipt>(actor, ReceiptKey);
            if (receipt == null || receipt.sessionId != next.sessionId || receipt.roundId != round.id ||
                receipt.playerView != target.playerView || receipt.player == null) continue;
            var view = PhotonView.Find(target.playerView);
            if (view == null || view.OwnerActorNr != actor.ActorNumber || receipt.player.playerId != QuestNetworkBridge.PlayerId(actor)) continue;
            string key = round.id + ":" + actor.ActorNumber;
            if (cachedReceipts.Add(key)) SaveManager.Instance.UpdatePlayerCache(receipt.player);
            if (!round.acknowledged.Contains(actor.ActorNumber))
            { round.acknowledged.Add(actor.ActorNumber); changed = true; }
        }
        if (!round.completed && round.targets.All(t => !actors.Any(a => a.ActorNumber == t.actor) || round.acknowledged.Contains(t.actor)))
        { round.completed = true; changed = true; }
        if (changed) clock.TryPublish(next);
    }

    // 기간 지정과 시각 지정의 목표를 계산하며 기본 수면 정책은 앞으로 다가오는 오전 5시를 사용합니다.
    public static double CalculateWakeTarget(double current, bool atTime, double seconds, int hour, int minute)
    {
        if (atTime) return GameTimeManager.CalculateNextTime(current, hour, minute);
        if (seconds <= 0d || double.IsNaN(seconds) || double.IsInfinity(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        return current + seconds;
    }

    // 방장이 이후 취침 정산의 기간을 설정하며 진행 중 정산은 바꾸지 않습니다.
    public void ConfigureWakeAfterGameSeconds(double seconds)
    {
        CalculateWakeTarget(0d, false, seconds, 0, 0);
        if (!IsInitialized || IsSettling) return;
        var next = clock.CopyState();
        next.sleep.wakeAtTime = false; next.sleep.wakeAfterSeconds = seconds;
        ClearCountdown(next.sleep);
        clock.TryPublish(next);
    }

    // 방장이 이후 취침 정산의 기상 시각을 지정합니다.
    public void ConfigureWakeAtNextTime(int hour, int minute)
    {
        GameTimeManager.CalculateNextTime(0d, hour, minute);
        if (!IsInitialized || IsSettling) return;
        var next = clock.CopyState();
        next.sleep.wakeAtTime = true; next.sleep.wakeHour = hour; next.sleep.wakeMinute = minute;
        ClearCountdown(next.sleep);
        clock.TryPublish(next);
    }

    // 참가자 변경이 같은 프레임에 되돌아와도 기존 확인 대기를 취소합니다.
    public override void OnPlayerEnteredRoom(NetPlayer newPlayer) { resetCountdown = true; }
    // 비활성 참가자도 전원 대상에서 제거하고 남은 참가자 기준으로 다시 셉니다.
    public override void OnPlayerLeftRoom(NetPlayer otherPlayer) { resetCountdown = true; }
    // 한 프레임 안의 빈사·기상 요청도 기존 대기 시간을 무효화합니다.
    public override void OnPlayerPropertiesUpdate(NetPlayer targetPlayer, Hashtable changedProps)
    {
        if (changedProps.ContainsKey(PresenceKey) && ReadProperty<SleepPresence>(targetPlayer, PresenceKey)?.canSleep == false)
            resetCountdown = true;
        if (changedProps.ContainsKey(RequestKey) && ReadProperty<SleepRequest>(targetPlayer, RequestKey)?.sleep == false)
            resetCountdown = true;
    }
    // 방장만 교체되면 같은 취침 대상의 목표 시각을 보존하고 확인 대기만 다시 시작합니다.
    public override void OnMasterClientSwitched(NetPlayer newMasterClient)
    {
        restartConfirmation = true;
        committingRound = false;
        cachedReceipts.Clear();
    }
    // 퇴장 시 로컬 잠금과 세션 연결을 해제합니다.
    public override void OnLeftRoom()
    {
        foreach (var bed in Bed.ActiveBeds.ToArray()) if (bed != null) bed.ReleaseLocalSleeper();
        initialized = false; pendingRequest = null; pendingReceiptJson = null; presenceJson = null; committingRound = false;
        resetCountdown = false; restartConfirmation = false;
        appliedRounds.Clear(); cachedReceipts.Clear();
    }
}
