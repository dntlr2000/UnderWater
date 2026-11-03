using System;
using Photon.Pun;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

// 시계와 취침 정산을 한 속성으로 확정하여 시간만 이동하는 부분 적용을 방지합니다.
[Serializable]
public class GameClockState
{
    public string sessionId;
    public int revision;
    public double baseGameSeconds;
    public double baseNetworkTime;
    public float rate = 60f;
    public SleepSessionState sleep = new SleepSessionState();
}

public class GameTimeManager : MonoBehaviourPunCallbacks
{
    public const string RoomClockKey = "game.clock.sleep.v1";
    public const double SecondsPerDay = 86400d;
    private const double PhotonTimePeriod = 4294967.296d;
    public static GameTimeManager Instance { get; private set; }
    public event Action SharedStateChanged;
    private TimeSaveData timeData;
    private GameClockState state;
    private string confirmedJson;
    private string pendingJson;
    private double pendingSince;
    public bool IsInitialized => timeData != null;
    public bool IsClockReady => IsInitialized && state != null && PhotonNetwork.InRoom;
    public bool IsPublishPending => pendingJson != null;
    public string SessionId => state?.sessionId;
    public float GameSecondsPerRealSecond => state?.rate ?? 60f;
    public double ElapsedGameSeconds => IsClockReady
        ? state.baseGameSeconds + Math.Max(0d, NetworkSecondsSince(state.baseNetworkTime)) * state.rate
        : timeData?.elapsedGameSeconds ?? 0d;
    internal GameClockState SharedState => state;

    // 씬의 시계 인스턴스를 하나만 유지합니다.
    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    // 공유 기준으로 저장 객체를 갱신하고 미확인 발행은 같은 내용으로 재전송합니다.
    private void Update()
    {
        if (!IsInitialized || !PhotonNetwork.InRoom) return;
        if (pendingJson != null && NetworkSecondsSince(pendingSince) >= 1d)
        {
            ReadRoomState();
            if (pendingJson != null && PhotonNetwork.IsMasterClient) SendPendingState();
        }
        if (state == null && pendingJson == null) EnsureClock();
        SynchronizeSaveData();
    }

    // 씬 종료 시 전역 참조만 해제하며 방의 확정 시계는 보존합니다.
    private void OnDestroy() { if (Instance == this) Instance = null; }

    // 저장 시각은 최초 기준 생성 때만 사용하고 참가자는 기존 방 시계를 받습니다.
    public void InitializeForSession(TimeSaveData data)
    {
        timeData = data;
        if (data == null) { Debug.LogError("[GameTimeManager] 시간 저장 데이터가 없습니다."); return; }
        EnsureClock();
        SynchronizeSaveData();
    }

    // 저장 객체가 교체되어도 확정된 세션 시각을 새 객체에 연결합니다.
    public void RebindSaveData(TimeSaveData data)
    {
        if (!IsInitialized || data == null) return;
        timeData = data;
        SynchronizeSaveData();
    }

    // DateBar와 저장 파일이 같은 경과 시간·배율·일차를 읽도록 맞춥니다.
    public void SynchronizeSaveData()
    {
        if (!IsClockReady) return;
        timeData.elapsedGameSeconds = ElapsedGameSeconds;
        timeData.gameSecondsPerRealSecond = state.rate;
        timeData.dayCount = (int)Math.Floor(timeData.elapsedGameSeconds / SecondsPerDay) + 1;
    }

    // Photon 타임스탬프의 약 49.7일 주기 래핑을 처리합니다.
    public static double NetworkSecondsSince(double baseline)
    {
        double delta = PhotonNetwork.Time - baseline;
        if (delta < -PhotonTimePeriod / 2d) delta += PhotonTimePeriod;
        if (delta > PhotonTimePeriod / 2d) delta -= PhotonTimePeriod;
        return delta;
    }

    // 기존 시계가 없을 때에만 방장이 새 세션 기준을 생성합니다.
    private void EnsureClock()
    {
        if (!IsInitialized || !PhotonNetwork.InRoom) return;
        ReadRoomState();
        if (state != null || pendingJson != null || !PhotonNetwork.IsMasterClient) return;
        TryPublish(new GameClockState { sessionId = Guid.NewGuid().ToString("N"),
            baseGameSeconds = Math.Max(0d, timeData.elapsedGameSeconds), baseNetworkTime = PhotonNetwork.Time });
    }

    // 호출자가 확인 전 확정 원본을 변경하지 못하도록 복제합니다.
    internal GameClockState CopyState() => state == null ? null : JsonUtility.FromJson<GameClockState>(confirmedJson);

    // 방장만 동일 기준 버전의 시계/수면 상태를 CAS로 함께 확정합니다.
    internal bool TryPublish(GameClockState next)
    {
        if (next == null || !PhotonNetwork.InRoom || !PhotonNetwork.IsMasterClient || pendingJson != null) return false;
        if (state != null && (next.sessionId != state.sessionId || next.revision != state.revision)) return false;
        next.revision = (state?.revision ?? 0) + 1;
        pendingJson = JsonUtility.ToJson(next);
        return SendPendingState();
    }

    // 온라인에서는 서버 응답을 기다리고 오프라인에서도 같은 확정 읽기 경로를 사용합니다.
    private bool SendPendingState()
    {
        pendingSince = PhotonNetwork.Time;
        var expected = confirmedJson == null ? null : new Hashtable { [RoomClockKey] = confirmedJson };
        bool sent = PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { [RoomClockKey] = pendingJson }, expected);
        if (!sent) pendingJson = null;
        if (PhotonNetwork.OfflineMode) ReadRoomState();
        return sent;
    }

    // 서버가 확인한 JSON만 적용하여 늦은 참가와 중복 콜백에도 기준을 유지합니다.
    private void ReadRoomState()
    {
        if (!PhotonNetwork.InRoom || !(PhotonNetwork.CurrentRoom.CustomProperties[RoomClockKey] is string json)) return;
        if (json == confirmedJson) return;
        GameClockState incoming;
        try { incoming = JsonUtility.FromJson<GameClockState>(json); }
        catch (Exception e) { Debug.LogError("[GameTimeManager] 잘못된 공유 시계: " + e.Message); return; }
        if (incoming == null || string.IsNullOrEmpty(incoming.sessionId) || incoming.sleep == null ||
            incoming.rate <= 0f || float.IsNaN(incoming.rate) || float.IsInfinity(incoming.rate) ||
            double.IsNaN(incoming.baseGameSeconds) || double.IsInfinity(incoming.baseGameSeconds)) return;
        if (state != null && incoming.sessionId == state.sessionId && incoming.revision <= state.revision) return;
        state = incoming;
        confirmedJson = json;
        pendingJson = null;
        SynchronizeSaveData();
        SharedStateChanged?.Invoke();
    }

    // 서버 확정 속성 변경을 구독합니다.
    public override void OnRoomPropertiesUpdate(Hashtable changed)
    {
        if (changed.ContainsKey(RoomClockKey)) ReadRoomState();
    }

    // 새 방장은 미확인 발행을 버리고 공유 기준을 이어받습니다.
    public override void OnMasterClientSwitched(Photon.Realtime.Player newMasterClient)
    {
        pendingJson = null;
        if (IsInitialized) EnsureClock();
    }

    // 방을 나갈 때 이전 방의 시계와 저장 연결을 제거합니다.
    public override void OnLeftRoom()
    {
        state = null; confirmedJson = null; pendingJson = null; timeData = null;
    }

    // 같은 시각이거나 지난 시각이면 내일의 지정 시각을 계산합니다.
    public static double CalculateNextTime(double current, int hour, int minute, bool nextDay = false)
    {
        if (hour < 0 || hour > 23 || minute < 0 || minute > 59) throw new ArgumentOutOfRangeException(nameof(hour));
        double target = Math.Floor(current / SecondsPerDay) * SecondsPerDay + hour * 3600d + minute * 60d;
        if (nextDay || target <= current) target += SecondsPerDay;
        return target;
    }

    // 일반 시간 이동도 방장 승인 경로를 사용하며 취침 정산 중에는 새 이동을 막습니다.
    private bool CommitTime(double target)
    {
        if (!IsClockReady || SleepManager.Instance?.IsSettling == true) return false;
        var next = CopyState();
        next.baseGameSeconds = target;
        next.baseNetworkTime = PhotonNetwork.Time;
        return TryPublish(next);
    }

    // 기존 호출부를 유지하면서 다음 날 지정 시각을 공통 시계에 확정합니다.
    public void SkipToNextDay(int hour = 0, int minute = 0)
    {
        if (!IsClockReady || hour < 0 || hour > 23 || minute < 0 || minute > 59) return;
        CommitTime(CalculateNextTime(ElapsedGameSeconds, hour, minute, true));
    }

    // 기존 호출부를 유지하면서 앞으로 다가오는 지정 시각을 공통 시계에 확정합니다.
    public bool SkipToTime(int hour, int minute)
    {
        if (!IsClockReady || hour < 0 || hour > 23 || minute < 0 || minute > 59) return false;
        return CommitTime(CalculateNextTime(ElapsedGameSeconds, hour, minute));
    }
}
