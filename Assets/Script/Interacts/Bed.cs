using System;
using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

public class Bed : InteractableObject
{
    public Transform lyingPoint;
    public Transform awakePoint;
    [SerializeField, Min(0.01f)] private float healCooldown = 1f;
    [SerializeField, Min(0f)] private float healAmount = 1f;
    private double lastHealTime;
    private Player sleepingPlayer;
    private string grantId;
    private float approvedInterval;
    private float approvedAmount;
    private static readonly HashSet<Bed> activeBeds = new HashSet<Bed>();
    public static IEnumerable<Bed> ActiveBeds => activeBeds;
    public Player SleepingPlayer => sleepingPlayer;
    public string GrantId => grantId;
    public double PendingHealSeconds => lastHealTime;
    public float HealInterval => Mathf.Max(0.01f, healCooldown);
    public float HealAmount => Mathf.Max(0f, healAmount);
    public int ViewId => pv != null ? pv.ViewID : 0;
    public bool IsConfigured => isActiveAndEnabled && ViewId > 0 && lyingPoint != null && awakePoint != null;
    public bool IsAvailable => IsConfigured && isInteractable;

    // 부모 상호작용 참조를 준비하고 점유는 수면 관리자의 승인 상태로만 변경합니다.
    protected override void Awake()
    {
        base.Awake();
        isInteractable = true;
        usingPlayerID = -1;
    }

    // 활성 침대만 등록하여 매 프레임 씬 전체 검색을 피합니다.
    private void OnEnable() { activeBeds.Add(this); }

    // 비활성 침대의 로컬 잠금과 등록을 정리합니다.
    private void OnDisable()
    {
        ReleaseLocalSleeper();
        activeBeds.Remove(this);
    }

    // PhotonView로 정확한 활성 침대를 찾아 중복 이름과 시선 대상의 영향을 받지 않습니다.
    public static Bed Find(int viewId)
    {
        if (viewId <= 0) return null;
        var bed = PhotonView.Find(viewId)?.GetComponent<Bed>();
        return bed != null && bed.IsConfigured ? bed : null;
    }

    // 소유자의 실제 취침만 회복하며 기상 키는 승인 요청으로 전달합니다.
    public void Update()
    {
        if (sleepingPlayer == null || !sleepingPlayer.photonView.IsMine) return;
        if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.E)) SetAwake();
        HealState();
    }

    // 빈 침대에서만 기존 홀드 상호작용을 진행합니다.
    public override void Interact()
    {
        UpdateGuage(IsAvailable && Input.GetMouseButton(1), holdDuration);
    }

    // 홀드 완료는 취침 승인 요청으로 연결합니다.
    public override void HoldInteract()
    {
        if (player != null && IsAvailable) SetSleep();
    }

    // 승인 전 플레이어 위치나 침대 점유를 변경하지 않습니다.
    public void SetSleep() { SleepManager.Instance?.RequestSleep(this, player); }

    // 시선으로 설정된 player 대신 실제 취침자의 기상을 요청합니다.
    public void SetAwake() { SleepManager.Instance?.RequestWake(this, sleepingPlayer); }

    // 소유자를 한 번 배치하고 물리를 고정하며 동일 승인 재수신은 타이머를 초기화하지 않습니다.
    public void ApplySleep(Player sleeper, SleepEntry entry)
    {
        if (sleeper == null || entry == null || entry.bedView != ViewId) return;
        isInteractable = false;
        usingPlayerID = entry.playerView;
        if (grantId == entry.grantId && sleepingPlayer == sleeper) return;
        sleepingPlayer = sleeper;
        grantId = entry.grantId;
        lastHealTime = 0d;
        approvedInterval = entry.healInterval;
        approvedAmount = entry.healAmount;
        if (!sleeper.photonView.IsMine) return;
        sleeper.TeleportTo(lyingPoint.position);
        sleeper.SetPhysicsLocked(true);
        sleeper.condition.SetIsBusy(true);
    }

    // 물리 제한을 복구한 뒤 기상 위치로 이동하고 잠금·타이머·점유를 함께 해제합니다.
    public void ApplyWake()
    {
        var sleeper = sleepingPlayer;
        if (sleeper != null && sleeper.photonView.IsMine)
        {
            sleeper.SetPhysicsLocked(false);
            if (awakePoint != null) sleeper.TeleportTo(awakePoint.position);
            sleeper.condition.SetIsBusy(false);
        }
        sleepingPlayer = null;
        grantId = null;
        lastHealTime = 0d;
        usingPlayerID = -1;
        isInteractable = true;
        if (sleeper != null && sleeper.photonView.IsMine) sleeper.ForceSyncState();
    }

    // 씬 종료나 침대 비활성화 시 소유자 잠금을 남기지 않습니다.
    public void ReleaseLocalSleeper() { ApplyWake(); }

    // 과거 AllBuffered 점유 메시지가 새 승인 기록을 덮어쓰지 않도록 침대에서는 무시합니다.
    [PunRPC]
    public override void PunRPC_SetUsing(bool value, int viewID) { }

    // 위치를 재설정하지 않고 빈사 검사와 일반 회복만 처리하며 초과 타이머를 보존합니다.
    public void HealState()
    {
        if (sleepingPlayer == null || !sleepingPlayer.photonView.IsMine || isInteractable) return;
        if (!sleepingPlayer.condition.CanAct(false, true, false)) { SetAwake(); return; }
        if (SleepManager.Instance?.IsSettling == true) return;
        // UI를 닫으면서 isBusy가 해제되더라도 실제 취침 중에는 잠금을 복원합니다.
        if (!sleepingPlayer.condition.GetIsBusy()) sleepingPlayer.condition.SetIsBusy(true);
        lastHealTime += Time.deltaTime;
        double interval = Math.Max(0.01d, approvedInterval);
        double ticks = Math.Floor(lastHealTime / interval);
        if (ticks < 1d) return;
        lastHealTime -= ticks * interval;
        sleepingPlayer.condition.RecoverFatigue((float)(ticks * approvedAmount));
    }

    // 일반 회복과 같은 주기로 남은 타이머와 건너뛴 시간을 합산합니다.
    public static float CalculateRecovery(double skippedGameSeconds, double rate, double remainder, double interval, float amount)
    {
        if (rate <= 0d || interval <= 0d || skippedGameSeconds < 0d) return 0f;
        return (float)(Math.Floor((Math.Max(0d, remainder) + skippedGameSeconds / rate) / interval) * amount);
    }
}
