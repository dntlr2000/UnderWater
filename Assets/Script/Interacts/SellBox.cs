using Photon.Pun;
using UnityEngine;

public class SellBox : OpenableStorageBox
{
    [Header("SellBox Options")]
    [Min(1f), Tooltip("첫 입고부터 판매까지의 게임 시간(초)")]
    public float sellDelayGameSeconds = 3600f;

    // 공통 시계가 예정 시각에 도달하면 방장만 판매하며 시간 건너뛰기도 같은 비교로 반영합니다.
    void Update()
    {
        var clock = GameTimeManager.Instance;
        if (!PhotonNetwork.IsMasterClient || !IsStorageReady || clock?.IsClockReady != true || SaleDueGameSeconds <= 0d) return;
        if (clock.ElapsedGameSeconds >= SaleDueGameSeconds) SellItems();
    }

    // 진행 중 거래가 끝난 뒤 보이는 묶음과 숨겨진 재고를 같은 정산으로 일괄 판매합니다.
    public void SellItems()
    {
        var service = RewardDeliveryService.Instance;
        if (!PhotonNetwork.IsMasterClient || service == null || service.HasReservedWithdrawals(boxName) || service.HasPreparedDeposit(boxName) ||
            !service.TryGetBoxState(this, out var state, out int revision)) return;
        var data = state.items;
        if (data.CheckInventoryEmpty()) return;
        int inventoryLength = data.id.Length;
        long proceeds = data.money;
        for (int i = 0; i < inventoryLength; i++)
            if (data.id[i] >= 0) proceeds += (long)ItemDatabase.Instance.getPrice(data.id[i]) * data.quantity[i];
        if (proceeds < 0 || proceeds > int.MaxValue) return;
        data.money = (int)proceeds;
        for (int i = 0; i < inventoryLength; i++)
        {
            if (data.id[i] == -1) continue;

            //슬롯 초기화
            data.id[i] = -1;
            data.quantity[i] = 0;
            data.durability[i] = -1f;
        }

        // 재고·표시 목록·판매 기한을 판매금과 같은 변경에 포함하여 중복 정산을 막습니다.
        state.sellQueue.visible.Clear();
        state.sellQueue.saleDueGameSeconds = 0d;
        if (!service.PublishBoxState(this, revision, state)) return;
        Debug.Log($"[SellBox] 아이템 자동 판매 완료! 현재 창고 돈: {storageData.money}G");
    }
}
