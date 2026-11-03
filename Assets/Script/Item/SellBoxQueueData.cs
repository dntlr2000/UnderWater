using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

[Serializable]
public class SellBoxQueueEntry
{
    public string entryId;
    public int sourceSlot, itemId, amount;
    public float durability;
}

[Serializable]
public class SellBoxQueueData
{
    public const int VisibleCapacity = 4;
    public List<SellBoxQueueEntry> visible = new();
    public double saleDueGameSeconds; // 공통 게임 시계 기준 판매 예정 시각. 0이면 대기 중인 판매가 없습니다.

    // 첫 입고/옛 저장에는 기한을 부여하고 추가 입고는 유지하며 재고가 비면 기한을 지웁니다.
    public bool UpdateSaleDeadline(InventoryData items, double now, double delay)
    {
        double previous = saleDueGameSeconds;
        if (items.CheckInventoryEmpty()) saleDueGameSeconds = 0d;
        else if (saleDueGameSeconds <= 0d) saleDueGameSeconds = now + Math.Max(1d, delay);
        return saleDueGameSeconds != previous;
    }

    // 표시 기록이 없는 저장만 슬롯 순서로 전환하며 실제 재고는 변경하지 않습니다.
    public static SellBoxQueueData FromLegacy(string boxId, InventoryData items)
    {
        var result = new SellBoxQueueData();
        if (items?.id == null) return result;
        for (int slot = 0; slot < items.id.Length && result.visible.Count < VisibleCapacity; slot++)
            if (items.id[slot] >= 0 && items.quantity[slot] > 0)
                result.visible.Add(new SellBoxQueueEntry { entryId = boxId + "/legacy/" + slot,
                    sourceSlot = slot, itemId = items.id[slot], amount = items.quantity[slot], durability = items.durability[slot] });
        return result;
    }

    // 표시 목록은 실제 재고의 일부만 가리키며 같은 저장 슬롯을 공유하는 묶음도 합산 검증합니다.
    public bool IsValid(InventoryData items)
    {
        if (items?.id == null || items.quantity?.Length != items.id.Length || items.durability?.Length != items.id.Length ||
            visible == null || visible.Count > VisibleCapacity) return false;
        var ids = new HashSet<string>();
        foreach (var entry in visible)
            if (entry == null || string.IsNullOrEmpty(entry.entryId) || !ids.Add(entry.entryId) || entry.amount <= 0 ||
                entry.sourceSlot < 0 || entry.sourceSlot >= items.id.Length || items.id[entry.sourceSlot] != entry.itemId ||
                !items.durability[entry.sourceSlot].Equals(entry.durability)) return false;
        return visible.GroupBy(e => e.sourceSlot).All(g => g.Sum(e => (long)e.amount) <= items.quantity[g.Key]);
    }

    // 새 입고를 맨 앞에 추가하고 넘친 기록만 숨겨 실제 재고를 이중으로 옮기지 않습니다.
    public void Enqueue(SellBoxQueueEntry entry)
    {
        visible.Insert(0, entry);
        if (visible.Count > VisibleCapacity) visible.RemoveAt(VisibleCapacity);
    }

    // 승인된 회수의 표시 수량을 줄이며 이미 숨겨진 기록은 다시 올리지 않습니다.
    public void CompleteWithdrawal(string entryId, int sourceSlot, int amount)
    {
        var entry = string.IsNullOrEmpty(entryId) ? visible.FirstOrDefault(e => e.sourceSlot == sourceSlot) :
            visible.FirstOrDefault(e => e.entryId == entryId);
        if (entry == null) return;
        entry.amount -= amount;
        if (entry.amount <= 0) visible.Remove(entry);
    }

    // 입고 공간을 실제 재고에서 선정하고 내구도가 다른 물건을 같은 스택에 섞지 않습니다.
    public static int FindDepositSlot(InventoryData items, int itemId, int amount, float durability, bool singular)
    {
        if (items?.id == null || amount <= 0 || (singular && amount != 1) ||
            items.quantity?.Length != items.id.Length || items.durability?.Length != items.id.Length) return -1;
        if (!singular)
            for (int i = 0; i < items.id.Length; i++)
                if (items.id[i] == itemId && items.durability[i].Equals(durability) &&
                    items.quantity[i] >= 0 && (long)items.quantity[i] + amount <= int.MaxValue) return i;
        return Array.FindIndex(items.id, id => id == -1);
    }

    // 예약된 입고를 실제 재고와 표시 목록에 함께 반영합니다. 호출자는 복사본을 전달합니다.
    public static bool ApplyDeposit(BoxSaveData box, SellBoxDepositRecord deposit)
    {
        if (box?.sellQueue == null || !box.sellQueue.IsValid(box.items) || deposit == null || deposit.amount <= 0 ||
            box.boxId != deposit.boxId || deposit.boxSlot < 0 || deposit.boxSlot >= box.items.id.Length ||
            box.sellQueue.visible.Any(e => e.entryId == deposit.requestId)) return false;
        int slot = deposit.boxSlot;
        if (box.items.id[slot] != -1 && (box.items.id[slot] != deposit.itemId ||
            !box.items.durability[slot].Equals(deposit.durability))) return false;
        long quantity = (box.items.id[slot] == -1 ? 0L : box.items.quantity[slot]) + deposit.amount;
        if (quantity > int.MaxValue) return false;
        box.items.id[slot] = deposit.itemId;
        box.items.quantity[slot] = (int)quantity;
        box.items.durability[slot] = deposit.durability;
        box.sellQueue.Enqueue(new SellBoxQueueEntry { entryId = deposit.requestId, sourceSlot = slot,
            itemId = deposit.itemId, amount = deposit.amount, durability = deposit.durability });
        return true;
    }

    // 원본을 재검사한 뒤 차감과 영수증을 함께 만들며 재전송은 이전 결과를 돌려줍니다.
    public static RewardReceiveResult TryDebit(InventoryData source, int slots, SellBoxDepositRecord deposit, out InventoryData updated)
    {
        updated = null;
        if (source?.id == null || source.quantity?.Length != source.id.Length || source.durability?.Length != source.id.Length ||
            deposit == null || string.IsNullOrEmpty(deposit.requestId)) return RewardReceiveResult.NotReady;
        updated = JsonUtility.FromJson<InventoryData>(JsonUtility.ToJson(source));
        updated.appliedSellBoxDepositIds ??= new();
        updated.rejectedSellBoxDepositIds ??= new();
        if (updated.appliedSellBoxDepositIds.Contains(deposit.requestId)) return RewardReceiveResult.Success;
        if (updated.rejectedSellBoxDepositIds.Contains(deposit.requestId)) return RewardReceiveResult.Rejected;
        int slot = deposit.sourceSlot;
        if (deposit.amount <= 0 || slot < 0 || slot >= Math.Min(slots, updated.id.Length) ||
            updated.id[slot] != deposit.itemId || updated.quantity[slot] < deposit.amount ||
            !updated.durability[slot].Equals(deposit.durability))
        {
            updated.rejectedSellBoxDepositIds.Add(deposit.requestId);
            return RewardReceiveResult.Rejected;
        }
        updated.RemoveItem(slot, deposit.amount);
        if (updated.id[slot] == -1) updated.durability[slot] = -1f;
        updated.appliedSellBoxDepositIds.Add(deposit.requestId);
        return RewardReceiveResult.Success;
    }
}
