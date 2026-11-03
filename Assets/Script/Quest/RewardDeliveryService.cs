using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;

public class RewardDeliveryService : MonoBehaviour
{
    public static RewardDeliveryService Instance { get; private set; }
    public static event Action<string> OnNotice;
    private QuestManager manager;
    private QuestNetworkBridge bridge;
    private float nextScan;
    private bool processingRequested = true;
    private bool processing;
    private bool wasMaster;
    private int processedFrame = -1;
    private readonly Dictionary<string, float> retryAt = new();
    private readonly Dictionary<string, float> depositRetryAt = new();
    private string localDepositRequest;
    private static readonly HashSet<string> duplicateBoxWarnings = new();
    private string observedSaveId;
    private readonly HashSet<string> announced = new();
    private readonly HashSet<string> blockedNotices = new();
    public bool IsReady => manager != null && manager.IsInitialized && manager.HasSharedState;
    private RewardDeliveryState State => manager.DeliveryState;
    private string SaveId => SaveManager.Instance?.GetCurrentSave()?.saveId ?? "";

    // 퀘스트 관리자와 전달자를 연결하며 씬 설정을 추가로 요구하지 않습니다.
    private void Awake()
    {
        Configure(GetComponent<QuestManager>(), GetComponent<QuestNetworkBridge>());
    }

    // 컴포넌트 Awake 순서와 관계없이 관리자가 준비된 참조를 전달할 수 있게 합니다.
    public void Configure(QuestManager questManager, QuestNetworkBridge networkBridge)
    {
        Instance = this;
        manager = questManager;
        bridge = networkBridge;
        RequestProcessing();
    }

    // 씬 종료 후 정적 서비스 참조를 정리합니다.
    private void OnDestroy()
    {
        if (Instance != this) return;
        Instance = null;
        duplicateBoxWarnings.Clear();
    }

    // 최초 지급은 다음 프레임에 처리하고, 응답이 없는 지급만 각자의 재시도 시각까지 기다립니다.
    private void Update()
    {
        bool master = IsReady && manager.CanWriteMain;
        if (master != wasMaster)
        {
            wasMaster = master;
            retryAt.Clear();
            depositRetryAt.Clear();
            RequestProcessing();
        }
        if (!master || bridge.IsRecoveringPlayerStates) return;
        if (!processingRequested && Time.unscaledTime < nextScan) return;
        ProcessPending();
    }

    // 같은 프레임의 변경 알림을 합치며 콜백 안에서 지급 처리를 재귀 호출하지 않습니다.
    public void RequestProcessing() => processingRequested = true;

    // 확정된 지급 건만 실행하며 다른 변경의 공유 버전이나 다른 지급의 재시도에 막히지 않게 합니다.
    public void ProcessPending()
    {
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates) return;
        if (processing || processedFrame == Time.frameCount) { RequestProcessing(); return; }
        processing = true;
        processedFrame = Time.frameCount;
        processingRequested = false;
        float now = Time.unscaledTime;
        nextScan = now + 1f;
        try
        {
            if (RegisterJobClaims()) manager.CommitDeliveryChanges();
            ProcessSellBoxDeposits(now);
            var confirmed = bridge.ReadRoomState(SaveId)?.rewards?.deliveries;
            if (confirmed == null) return;
            foreach (string id in State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending).Select(d => d.deliveryId).ToList())
            {
                var delivery = FindDelivery(id);
                if (!MatchesConfirmedDelivery(delivery, confirmed.FirstOrDefault(d => d.deliveryId == id))) continue;
                if (retryAt.TryGetValue(id, out float retry) && now < retry)
                {
                    nextScan = Math.Min(nextScan, retry);
                    continue;
                }
                // 재시도 기한은 실제 전달을 시도할 때만 설정하므로 새 공유 확인을 지연시키지 않습니다.
                retryAt[id] = now + 1f;
                if (!string.IsNullOrEmpty(delivery.sourceFieldId) && FieldItem.FindPickup(delivery.sourceFieldId) == null) continue;
                if (delivery.destination == RewardDestination.Mailbox) TryMailboxDelivery(delivery);
                else
                {
                    var recipient = PhotonNetwork.PlayerList.FirstOrDefault(p => QuestNetworkBridge.PlayerId(p) == delivery.recipientPlayerId);
                    if (recipient != null && !recipient.IsInactive) bridge.SendDeliveryOffer(recipient.ActorNumber, id);
                }
            }
            foreach (string id in retryAt.Keys.ToList())
                if (FindDelivery(id)?.status != RewardDeliveryStatus.Pending) retryAt.Remove(id);
        }
        finally { processing = false; }
    }

    // JSON의 null/빈 문자열 차이는 허용하되 지급 대상·수량·원본이 서버 확정 내용과 같은지 검사합니다.
    private static bool MatchesConfirmedDelivery(RewardDelivery local, RewardDelivery confirmed) =>
        local != null && confirmed != null && local.status == RewardDeliveryStatus.Pending && confirmed.status == RewardDeliveryStatus.Pending &&
        SameText(local.deliveryId, confirmed.deliveryId) && SameText(local.questId, confirmed.questId) &&
        SameText(local.recipientPlayerId, confirmed.recipientPlayerId) && SameText(local.mailboxId, confirmed.mailboxId) &&
        SameText(local.sourceBoxId, confirmed.sourceBoxId) && SameText(local.sourceFieldId, confirmed.sourceFieldId) &&
        SameText(local.sourceEntryId, confirmed.sourceEntryId) &&
        local.sourceSlot == confirmed.sourceSlot && local.rewardType == confirmed.rewardType && local.destination == confirmed.destination &&
        local.itemId == confirmed.itemId && local.amount == confirmed.amount && local.durability.Equals(confirmed.durability);

    // Unity JSON에서 빈 값으로 복원되는 문자열을 동일한 값으로 비교합니다.
    private static bool SameText(string left, string right) => string.Equals(left ?? "", right ?? "", StringComparison.Ordinal);

    // 유효한 보상만 완료 시점에 등록하며 완료된 옛 저장에는 소급 생성하지 않습니다.
    public void RegisterMainRewards(QuestRuntimeData quest, string completingPlayerId)
    {
        if (!IsReady || !manager.CanWriteMain) return;
        foreach (var reward in quest.rewards.Where(IsSupported))
            AddQuestDelivery(quest, reward, "team", completingPlayerId);
    }

    // 직업 완료 요청은 소유자의 직업 및 완료 기록과 함께 확인합니다.
    private bool RegisterJobClaims()
    {
        bool changed = false;
        var players = SaveManager.Instance.GetCurrentSave()?.players;
        if (players == null) return false;
        foreach (var player in players.ToList())
        {
            if (player.rewardClaims == null || player.completedQuestIds == null) continue;
            foreach (var claim in player.rewardClaims)
            {
                var quest = manager.allQuests.FirstOrDefault(q => q.questID == claim.questId && q.questType == QuestType.Job);
                if (quest == null || !player.completedQuestIds.Contains(quest.questID) ||
                    !string.Equals(quest.requiredJob.ToString(), player.jobType, StringComparison.OrdinalIgnoreCase)) continue;
                var reward = quest.rewards.FirstOrDefault(r => r.rewardID == claim.rewardId && IsSupported(r));
                if (reward != null) changed |= AddQuestDelivery(quest, reward, player.playerId, player.playerId);
            }
        }
        return changed;
    }

    // 퀘스트·보상·완료 주체로 고정 키를 만들어 재요청에도 한 건만 생성합니다.
    private bool AddQuestDelivery(QuestRuntimeData quest, QuestReward reward, string scope, string playerId)
    {
        int itemId = -1;
        if (reward.rewardType == RewardType.Item)
        {
            var item = ItemDatabase.Instance?.GetItemByStringId(reward.itemID);
            if (item == null) return false;
            itemId = item.itemId;
        }
        string id = $"{SaveId}/quest/{quest.questID}/{scope}/{reward.rewardID}";
        return AddDelivery(new RewardDelivery {
            deliveryId = id, questId = quest.questID, rewardType = reward.rewardType,
            destination = reward.destination, recipientPlayerId = playerId, mailboxId = reward.mailboxID,
            itemId = itemId, amount = reward.amount,
            durability = itemId >= 0 ? ItemDatabase.Instance.GetItem(itemId).durability : -1f
        });
    }

    // 퀘스트 밖에서도 방장이 특정 플레이어 또는 공용 우편함에 아이템 지급을 등록합니다.
    public bool QueueItem(string sourceId, int itemId, int amount, RewardDestination destination,
        string recipientPlayerId = "", string mailboxId = "Mailbox")
    {
        var item = ItemDatabase.Instance?.GetItem(itemId);
        if (item == null) return false;
        return QueueExternal(sourceId, new RewardDelivery { rewardType = RewardType.Item, itemId = itemId,
            amount = amount, durability = item.durability, destination = destination,
            recipientPlayerId = recipientPlayerId, mailboxId = mailboxId });
    }

    // 퀘스트 밖에서도 동일한 중복 방지 경로로 돈 지급을 등록합니다.
    public bool QueueMoney(string sourceId, int amount, RewardDestination destination,
        string recipientPlayerId = "", string mailboxId = "Mailbox")
    {
        return QueueExternal(sourceId, new RewardDelivery { rewardType = RewardType.Money, amount = amount,
            destination = destination, recipientPlayerId = recipientPlayerId, mailboxId = mailboxId });
    }

    // 호출자가 유지하는 업무 ID를 저장 세션과 결합하여 한 번만 지급하도록 확정합니다.
    private bool QueueExternal(string sourceId, RewardDelivery delivery)
    {
        if (!IsReady || !manager.CanWriteMain || string.IsNullOrWhiteSpace(sourceId)) return false;
        delivery.deliveryId = SaveId + "/external/" + sourceId;
        var existing = FindDelivery(delivery.deliveryId);
        if (existing != null) return existing.rewardType == delivery.rewardType && existing.itemId == delivery.itemId &&
            existing.amount == delivery.amount && existing.destination == delivery.destination &&
            existing.recipientPlayerId == delivery.recipientPlayerId && existing.mailboxId == delivery.mailboxId;
        if (!AddDelivery(delivery)) return false;
        manager.CommitDeliveryChanges();
        return true;
    }

    // 잘못된 지급 대상이나 수량은 대기열에 넣지 않습니다.
    private bool AddDelivery(RewardDelivery delivery)
    {
        if (delivery.amount <= 0 || string.IsNullOrEmpty(delivery.deliveryId) || FindDelivery(delivery.deliveryId) != null) return false;
        if (!Enum.IsDefined(typeof(RewardDestination), delivery.destination) ||
            (delivery.rewardType != RewardType.Item && delivery.rewardType != RewardType.Money)) return false;
        if (delivery.destination == RewardDestination.PlayerInventory && string.IsNullOrEmpty(delivery.recipientPlayerId)) return false;
        if (delivery.destination == RewardDestination.Mailbox && string.IsNullOrEmpty(delivery.mailboxId)) return false;
        State.deliveries.Add(delivery);
        return true;
    }

    // 켜져 있는 아이템/돈만 실제 지급 대상으로 사용합니다.
    public static bool IsSupported(QuestReward reward) => reward != null && reward.enabled &&
        !string.IsNullOrEmpty(reward.rewardID) && reward.amount > 0 &&
        Enum.IsDefined(typeof(RewardDestination), reward.destination) &&
        (reward.rewardType == RewardType.Money || (reward.rewardType == RewardType.Item && !string.IsNullOrEmpty(reward.itemID))) &&
        (reward.destination == RewardDestination.PlayerInventory || !string.IsNullOrEmpty(reward.mailboxID));

    // 우편함 내용·수령 영수증·지급 완료를 동일한 공유 스냅샷으로 확정합니다.
    private void TryMailboxDelivery(RewardDelivery delivery)
    {
        var box = FindBox(delivery.mailboxId);
        if (box == null || !box.IsStorageReady || !box.CompareTag("Mailbox")) return;
        if (!TryGetBoxSnapshot(box, out var data, out int revision)) return;
        if (!RewardInventory.TryCredit(data, data.id.Length, delivery, out var updated))
        {
            NoticeOnce(delivery.deliveryId, "우편함이 가득 차 보상 배송을 기다리고 있습니다.");
            return;
        }
        if (!TryStageBoxChange(box, revision, updated)) return;
        delivery.status = RewardDeliveryStatus.Delivered;
        manager.CommitDeliveryChanges();
    }

    // 방장의 전달 요청을 로컬 인벤토리에 적용하고 수령 직후 스냅샷으로 응답합니다.
    public void ReceiveOffer(string deliveryId)
    {
        if (!IsReady) return;
        var delivery = FindDelivery(deliveryId);
        var confirmed = bridge.ReadRoomState(SaveId)?.rewards?.deliveries?.FirstOrDefault(d => d.deliveryId == deliveryId);
        if (!MatchesConfirmedDelivery(delivery, confirmed)) return;
        if (delivery == null || delivery.destination != RewardDestination.PlayerInventory ||
            delivery.recipientPlayerId != QuestNetworkBridge.LocalPlayerId || delivery.status != RewardDeliveryStatus.Pending) return;
        var inventory = FindObjectsByType<Inventory>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(i => i.player == Player.localPlayer);
        if (inventory == null || Player.localPlayer == null) return;
        bool alreadyReceived = inventory.CaptureInventorySnapshot()?.receivedDeliveryIds?.Contains(deliveryId) == true;
        var result = inventory.TryReceiveDelivery(delivery);
        if (result == RewardReceiveResult.NotReady) return;
        if (result == RewardReceiveResult.Full)
            NoticeOnce(deliveryId, string.IsNullOrEmpty(delivery.sourceBoxId) && string.IsNullOrEmpty(delivery.sourceFieldId)
                ? "인벤토리 공간이 부족해 보상을 기다리고 있습니다." : "인벤토리 공간이 부족해 꺼내지 못했습니다.");
        bridge.SendDeliveryResult(deliveryId, result, Player.localPlayer.CaptureQuestPlayerState(inventory));
        if (result == RewardReceiveResult.Success && !alreadyReceived && !string.IsNullOrEmpty(delivery.sourceFieldId))
        {
            var item = ItemDatabase.Instance.GetItem(delivery.itemId);
            if (item != null) manager.ReportLocalJobProgress(ObjectiveType.CollectItem, delivery.amount, item.stringID);
        }
    }

    // 수령자와 영수증을 확인한 응답만 반영하며 지연된 중복 응답은 무시합니다.
    public void AcceptResult(string deliveryId, RewardReceiveResult result, PlayerData player, string senderId)
    {
        if (!IsReady || !manager.CanWriteMain || player?.items == null) return;
        var delivery = FindDelivery(deliveryId);
        if (delivery == null || delivery.destination != RewardDestination.PlayerInventory ||
            delivery.status != RewardDeliveryStatus.Pending || delivery.recipientPlayerId != senderId) return;
        bool received = player.items.receivedDeliveryIds?.Contains(deliveryId) == true;
        bool rejected = player.items.rejectedDeliveryIds?.Contains(deliveryId) == true;
        if (result == RewardReceiveResult.Success && received)
        {
            if (!string.IsNullOrEmpty(delivery.sourceBoxId) && !CommitWithdrawal(delivery)) return;
            delivery.status = RewardDeliveryStatus.Delivered;
        }
        else if (result == RewardReceiveResult.Full && rejected &&
            (!string.IsNullOrEmpty(delivery.sourceBoxId) || !string.IsNullOrEmpty(delivery.sourceFieldId)))
            delivery.status = RewardDeliveryStatus.Cancelled;
        else return;
        retryAt.Remove(deliveryId);
        player.playerId = senderId;
        SaveManager.Instance.UpdatePlayerCache(player);
        PutRecipient(player);
        if (delivery.status == RewardDeliveryStatus.Delivered && !string.IsNullOrEmpty(delivery.sourceFieldId))
        {
            FieldItem.FindPickup(delivery.sourceFieldId)?.CompletePickup();
            var item = ItemDatabase.Instance.GetItem(delivery.itemId);
            if (item != null) manager.ApplyMainProgress("pickup/" + delivery.deliveryId, ObjectiveType.CollectItem,
                delivery.amount, item.stringID, player, senderId);
        }
        manager.CommitDeliveryChanges();
    }

    // 공유 상태보다 필드 식별자가 늦게 도착해도 이미 수령한 대상을 다시 숨깁니다.
    public bool IsFieldPickupCompleted(string pickupId) => IsReady && !string.IsNullOrEmpty(pickupId) &&
        State.deliveries.Any(d => d.sourceFieldId == pickupId && d.status == RewardDeliveryStatus.Delivered);

    // 필드 대상을 한 명에게 예약하고 실제 수령 영수증이 올 때까지 원본을 보존합니다.
    public bool RequestFieldPickup(FieldItem field, string recipientId)
    {
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || field == null ||
            !field.gameObject.activeSelf || string.IsNullOrEmpty(field.PickupId) || string.IsNullOrEmpty(recipientId) ||
            field.amount <= 0 || ItemDatabase.Instance.GetItem(field.itemID) == null) return false;
        if (State.deliveries.Any(d => d.sourceFieldId == field.PickupId && d.status != RewardDeliveryStatus.Cancelled)) return false;
        State.deliveries.Add(new RewardDelivery { deliveryId = SaveId + "/pickup/" + Guid.NewGuid().ToString("N"),
            sourceFieldId = field.PickupId, recipientPlayerId = recipientId, destination = RewardDestination.PlayerInventory,
            rewardType = RewardType.Item, itemId = field.itemID, amount = field.amount, durability = field.durability });
        manager.CommitDeliveryChanges();
        return true;
    }

    // 출고 수량을 예약하고 동일 플레이어의 중복 클릭을 진행 중 한 건으로 제한합니다.
    public bool RequestWithdrawal(OpenableStorageBox box, string recipientId, int slot, int amount, bool money)
    {
        // 판매 상자 아이템은 표시 기록 ID를 확인하는 전용 요청으로만 꺼낼 수 있습니다.
        if (!money && box is SellBox) return false;
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || amount <= 0 || string.IsNullOrEmpty(recipientId) ||
            !TryGetBoxSnapshot(box, out var data, out _)) return false;
        if (State.deliveries.Any(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == box.boxName &&
            d.recipientPlayerId == recipientId && d.sourceSlot == (money ? -1 : slot))) return false;
        if (money)
        {
            long reserved = State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == box.boxName && d.rewardType == RewardType.Money).Sum(d => (long)d.amount);
            if ((long)data.money - reserved < amount) return false;
        }
        else
        {
            if (slot < 0 || slot >= data.id.Length || data.id[slot] < 0) return false;
            long reserved = State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == box.boxName && d.sourceSlot == slot).Sum(d => (long)d.amount);
            if ((long)data.quantity[slot] - reserved < amount) return false;
        }
        State.deliveries.Add(new RewardDelivery {
            deliveryId = SaveId + "/withdraw/" + Guid.NewGuid().ToString("N"), sourceBoxId = box.boxName,
            sourceSlot = money ? -1 : slot, recipientPlayerId = recipientId, amount = amount,
            destination = RewardDestination.PlayerInventory, rewardType = money ? RewardType.Money : RewardType.Item,
            itemId = money ? -1 : data.id[slot], durability = money ? -1f : data.durability[slot]
        });
        manager.CommitDeliveryChanges();
        return true;
    }

    // 성공 출고만 원본에서 차감하고 마지막 아이템을 회수하면 판매 기한도 함께 지웁니다.
    private bool CommitWithdrawal(RewardDelivery delivery)
    {
        var savedBox = State.boxes.FirstOrDefault(b => b.boxId == delivery.sourceBoxId);
        if (savedBox?.items == null) return false;
        var updated = JsonUtility.FromJson<BoxSaveData>(JsonUtility.ToJson(savedBox));
        var data = updated.items;
        if (delivery.rewardType == RewardType.Money)
        {
            if (data.money < delivery.amount) return false;
            data.money -= delivery.amount;
        }
        else
        {
            int slot = delivery.sourceSlot;
            if (slot < 0 || slot >= data.id.Length || data.id[slot] != delivery.itemId || data.quantity[slot] < delivery.amount) return false;
            data.RemoveItem(slot, delivery.amount);
            if (data.id[slot] == -1) data.durability[slot] = -1f;
            updated.sellQueue?.CompleteWithdrawal(delivery.sourceEntryId, slot, delivery.amount);
        }
        if (updated.sellQueue != null && !updated.sellQueue.IsValid(data)) return false;
        if (updated.sellQueue != null && data.CheckInventoryEmpty()) updated.sellQueue.saleDueGameSeconds = 0d;
        PutBoxState(updated);
        return true;
    }

    // 진행 중 출고가 있는 상자를 자동 판매가 변경하지 않도록 조회합니다.
    public bool HasReservedWithdrawals(string boxId) => IsReady && State.deliveries.Any(d =>
        d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == boxId);

    // 미확정 입고가 확보한 공간은 다른 입고와 판매가 사용하지 않습니다.
    public bool HasPreparedDeposit(string boxId) => IsReady && State.sellBoxDeposits != null &&
        State.sellBoxDeposits.Any(d => d.boxId == boxId && d.status == SellBoxDepositStatus.Prepared);

    // 현재 인벤토리 스냅샷으로 입고를 요청하고 승인 전에는 아이템을 차감하지 않습니다.
    public bool RequestSellBoxDeposit(SellBox box, int sourceSlot, int amount)
    {
        var inventory = Inventory.Local;
        if (!IsReady || !PhotonNetwork.InRoom || inventory == null || Player.localPlayer == null ||
            FindBox(box?.boxName) != box || box == null || !string.IsNullOrEmpty(localDepositRequest) ||
            State.sellBoxDeposits.Any(d => d.playerId == QuestNetworkBridge.LocalPlayerId && d.status == SellBoxDepositStatus.Prepared))
        { OnNotice?.Invoke("판매 상자가 준비 중이거나 입고를 처리하고 있습니다."); return false; }
        if (sourceSlot < 0 || sourceSlot >= inventory.NormalSlotCount || amount <= 0 ||
            inventory.GetItemID(sourceSlot) < 0 || inventory.GetQuantity(sourceSlot) < amount) return false;
        localDepositRequest = SaveId + "/sell-deposit/" + Guid.NewGuid().ToString("N");
        bridge.RequestSellBoxDeposit(localDepositRequest, box.boxName, sourceSlot, amount,
            Player.localPlayer.CaptureQuestPlayerState(inventory));
        return true;
    }

    // 방장은 재고 공간을 먼저 예약하며 같은 상자의 미완료 입고와 공간 경합을 막습니다.
    public void AcceptSellBoxDeposit(string requestId, string boxId, int sourceSlot, int amount, PlayerData sender)
    {
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || sender?.items == null ||
            string.IsNullOrEmpty(sender.playerId) || string.IsNullOrEmpty(requestId)) return;
        if (State.sellBoxDeposits.Any(d => d.requestId == requestId)) { RequestProcessing(); return; }
        var record = new SellBoxDepositRecord { requestId = requestId, boxId = boxId, playerId = sender.playerId,
            sourceSlot = sourceSlot, amount = amount, status = SellBoxDepositStatus.Rejected,
            message = "상자 또는 입고할 아이템 상태가 변경되었습니다. 다시 시도해 주세요." };
        var source = sender.items;
        var box = FindBox(boxId) as SellBox;
        if (HasPreparedDeposit(boxId) || State.sellBoxDeposits.Any(d => d.playerId == sender.playerId && d.status == SellBoxDepositStatus.Prepared))
            record.message = "다른 입고를 처리 중입니다. 잠시 후 다시 시도해 주세요.";
        else if (box != null && source.id != null && source.quantity?.Length == source.id.Length &&
            source.durability?.Length == source.id.Length && sourceSlot >= 0 && sourceSlot < Math.Min(25, source.id.Length) &&
            amount > 0 && source.quantity[sourceSlot] >= amount &&
            TryGetBoxState(box, out var target, out _) && target.sellQueue?.IsValid(target.items) == true)
        {
            record.itemId = source.id[sourceSlot];
            record.durability = source.durability[sourceSlot];
            var item = ItemDatabase.Instance?.GetItem(record.itemId);
            record.boxSlot = item == null ? -1 : SellBoxQueueData.FindDepositSlot(target.items, record.itemId, amount, record.durability, item.sigularity);
            if (record.boxSlot >= 0) { record.status = SellBoxDepositStatus.Prepared; record.message = ""; }
            else record.message = "판매 상자의 실제 보관 공간이 부족하거나 수량이 올바르지 않습니다.";
        }
        State.sellBoxDeposits.Add(record);
        manager.CommitDeliveryChanges();
    }

    // 방에 확정된 예약만 전달하고 기존 차감 영수증이 있으면 재차감 없이 복구합니다.
    private void ProcessSellBoxDeposits(float now)
    {
        var confirmed = bridge.ReadRoomState(SaveId)?.rewards?.sellBoxDeposits;
        if (confirmed == null) return;
        foreach (string id in State.sellBoxDeposits.Where(d => d.status == SellBoxDepositStatus.Prepared).Select(d => d.requestId).ToList())
        {
            var deposit = State.sellBoxDeposits.First(d => d.requestId == id);
            if (!MatchesConfirmedDeposit(deposit, confirmed.FirstOrDefault(d => d.requestId == id))) continue;
            var cached = SaveManager.Instance.GetCurrentSave()?.players?.FirstOrDefault(p => p.playerId == deposit.playerId);
            if (cached?.items?.appliedSellBoxDepositIds?.Contains(id) == true)
            { AcceptSellBoxDepositResult(id, RewardReceiveResult.Success, cached, deposit.playerId); continue; }
            if (cached?.items?.rejectedSellBoxDepositIds?.Contains(id) == true)
            { AcceptSellBoxDepositResult(id, RewardReceiveResult.Rejected, cached, deposit.playerId); continue; }
            if (depositRetryAt.TryGetValue(id, out float retry) && now < retry) { nextScan = Math.Min(nextScan, retry); continue; }
            depositRetryAt[id] = now + 1f;
            var player = PhotonNetwork.PlayerList.FirstOrDefault(p => QuestNetworkBridge.PlayerId(p) == deposit.playerId && !p.IsInactive);
            if (player != null) bridge.SendSellBoxDepositOffer(player.ActorNumber, id);
        }
        foreach (string id in depositRetryAt.Keys.ToList())
            if (!State.sellBoxDeposits.Any(d => d.requestId == id && d.status == SellBoxDepositStatus.Prepared)) depositRetryAt.Remove(id);
    }

    // 최신 공유 버전 번호 대신 해당 입고의 예약 내용이 확정되었는지 비교합니다.
    private static bool MatchesConfirmedDeposit(SellBoxDepositRecord local, SellBoxDepositRecord confirmed) =>
        local != null && confirmed != null && local.status == SellBoxDepositStatus.Prepared && confirmed.status == SellBoxDepositStatus.Prepared &&
        SameText(local.requestId, confirmed.requestId) && SameText(local.boxId, confirmed.boxId) && SameText(local.playerId, confirmed.playerId) &&
        local.sourceSlot == confirmed.sourceSlot && local.boxSlot == confirmed.boxSlot && local.itemId == confirmed.itemId &&
        local.amount == confirmed.amount && local.durability.Equals(confirmed.durability);

    // 승인된 원본 슬롯을 현재 상태와 다시 비교한 뒤 차감 결과와 영수증을 전송합니다.
    public void ReceiveSellBoxDepositOffer(string requestId)
    {
        if (!IsReady || Inventory.Local == null || Player.localPlayer == null) return;
        var local = State.sellBoxDeposits.FirstOrDefault(d => d.requestId == requestId);
        var confirmed = bridge.ReadRoomState(SaveId)?.rewards?.sellBoxDeposits?.FirstOrDefault(d => d.requestId == requestId);
        if (!MatchesConfirmedDeposit(local, confirmed) || local.playerId != QuestNetworkBridge.LocalPlayerId) return;
        var result = Inventory.Local.TryApplySellBoxDebit(local);
        if (result != RewardReceiveResult.NotReady)
            bridge.SendSellBoxDepositResult(requestId, result, Player.localPlayer.CaptureQuestPlayerState(Inventory.Local));
    }

    // 차감 영수증을 확인한 뒤 첫 판매 기한과 재고·표시 순서·완료 기록을 함께 확정합니다.
    public void AcceptSellBoxDepositResult(string requestId, RewardReceiveResult result, PlayerData player, string senderId)
    {
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || player?.items == null) return;
        var record = State.sellBoxDeposits.FirstOrDefault(d => d.requestId == requestId);
        if (record == null || record.status != SellBoxDepositStatus.Prepared || record.playerId != senderId) return;
        if (result == RewardReceiveResult.Success && player.items.appliedSellBoxDepositIds?.Contains(requestId) == true)
        {
            var clock = GameTimeManager.Instance;
            var box = FindBox(record.boxId) as SellBox;
            if (clock?.IsClockReady != true || box == null) return;
            var current = State.boxes.FirstOrDefault(b => b.boxId == record.boxId);
            var updated = current == null ? null : JsonUtility.FromJson<BoxSaveData>(JsonUtility.ToJson(current));
            if (!SellBoxQueueData.ApplyDeposit(updated, record)) return;
            updated.sellQueue.UpdateSaleDeadline(updated.items, clock.ElapsedGameSeconds, box.sellDelayGameSeconds);
            PutBoxState(updated);
            record.status = SellBoxDepositStatus.Committed;
            record.message = "판매 상자에 아이템을 넣었습니다.";
        }
        else if (result == RewardReceiveResult.Rejected && player.items.rejectedSellBoxDepositIds?.Contains(requestId) == true)
        {
            record.status = SellBoxDepositStatus.Rejected;
            record.message = "입고할 아이템이 변경되어 취소했습니다.";
        }
        else return;
        depositRetryAt.Remove(requestId);
        // 캐시에 저장된 객체를 다시 병합할 수 있으므로 공유 참조를 먼저 분리합니다.
        var snapshot = JsonUtility.FromJson<PlayerData>(JsonUtility.ToJson(player));
        snapshot.playerId = senderId;
        SaveManager.Instance.UpdatePlayerCache(snapshot);
        PutRecipient(snapshot);
        manager.CommitDeliveryChanges();
    }

    // 완료가 방에 확정된 뒤에만 로컬 중복 클릭 잠금을 풀고 결과를 알립니다.
    public void ObserveConfirmedSellBoxDeposits(RewardDeliveryState confirmed)
    {
        if (string.IsNullOrEmpty(localDepositRequest)) return;
        var record = confirmed?.sellBoxDeposits?.FirstOrDefault(d => d.requestId == localDepositRequest && d.playerId == QuestNetworkBridge.LocalPlayerId);
        if (record == null || record.status == SellBoxDepositStatus.Prepared) return;
        localDepositRequest = null;
        OnNotice?.Invoke(record.message);
    }

    // 판매 상자 출고는 화면 인덱스가 아닌 고정 입고 ID를 같은 요청 ID로 전달합니다.
    public bool RequestSellBoxWithdrawal(SellBox box, string entryId, int amount)
    {
        if (!IsReady || !PhotonNetwork.InRoom || box == null || FindBox(box.boxName) != box || string.IsNullOrEmpty(entryId) || amount <= 0) return false;
        bridge.RequestSellBoxWithdrawal(SaveId + "/sell-withdraw/" + Guid.NewGuid().ToString("N"), box.boxName, entryId, amount);
        return true;
    }

    // 현재 보이는 입고만 예약하되 승인 뒤 밀려 숨겨져도 기존 회수는 끝까지 완료합니다.
    public bool AcceptSellBoxWithdrawal(string requestId, string boxId, string entryId, int amount, string playerId)
    {
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || string.IsNullOrEmpty(requestId) || amount <= 0) return false;
        var existing = FindDelivery(requestId);
        if (existing != null) return existing.recipientPlayerId == playerId && existing.sourceBoxId == boxId && existing.sourceEntryId == entryId;
        var box = FindBox(boxId) as SellBox;
        if (!TryGetBoxState(box, out var state, out _) || state.sellQueue?.IsValid(state.items) != true) return false;
        var entry = state.sellQueue.visible.FirstOrDefault(e => e.entryId == entryId);
        if (entry == null || string.IsNullOrEmpty(playerId)) return false;
        var reserved = State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == boxId && d.rewardType == RewardType.Item).ToList();
        if (reserved.Any(d => d.sourceEntryId == entryId && d.recipientPlayerId == playerId) ||
            (long)entry.amount - reserved.Where(d => d.sourceEntryId == entryId || (string.IsNullOrEmpty(d.sourceEntryId) && d.sourceSlot == entry.sourceSlot)).Sum(d => (long)d.amount) < amount ||
            (long)state.items.quantity[entry.sourceSlot] - reserved.Where(d => d.sourceSlot == entry.sourceSlot).Sum(d => (long)d.amount) < amount) return false;
        State.deliveries.Add(new RewardDelivery { deliveryId = requestId, sourceBoxId = boxId, sourceEntryId = entryId,
            sourceSlot = entry.sourceSlot, itemId = entry.itemId, amount = amount, durability = entry.durability,
            recipientPlayerId = playerId, rewardType = RewardType.Item, destination = RewardDestination.PlayerInventory });
        manager.CommitDeliveryChanges();
        return true;
    }

    // 네 개의 표시 묶음을 유지하면서 예약된 수량만 회수 가능 수량에서 제외합니다.
    public List<SellBoxQueueEntry> GetVisibleSellBoxEntries(string boxId)
    {
        var queue = IsReady ? State.boxes.FirstOrDefault(b => b.boxId == boxId)?.sellQueue : null;
        if (queue?.visible == null) return new();
        var result = JsonUtility.FromJson<SellBoxQueueData>(JsonUtility.ToJson(queue)).visible;
        foreach (var entry in result)
        {
            long reserved = State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == boxId &&
                d.rewardType == RewardType.Item && (d.sourceEntryId == entry.entryId || (string.IsNullOrEmpty(d.sourceEntryId) && d.sourceSlot == entry.sourceSlot))).Sum(d => (long)d.amount);
            entry.amount = (int)Math.Max(0L, entry.amount - reserved);
        }
        return result;
    }

    // 공유 상태를 우선 복원하고 판매 기한이 없는 옛 재고만 준비된 공통 시각부터 대기시킵니다.
    public bool InitializeBox(OpenableStorageBox box)
    {
        if (!IsReady || box == null || FindBox(box.boxName, false) != box) return false;
        var sellBox = box as SellBox;
        var clock = GameTimeManager.Instance;
        if (sellBox != null && clock?.IsClockReady != true) return false;
        var entry = State.boxes.FirstOrDefault(b => b.boxId == box.boxName);
        if (entry?.items?.id != null)
        {
            if (sellBox != null)
            {
                var updated = JsonUtility.FromJson<BoxSaveData>(JsonUtility.ToJson(entry));
                bool changed = updated.sellQueue == null;
                updated.sellQueue ??= SellBoxQueueData.FromLegacy(box.boxName, updated.items);
                changed |= updated.sellQueue.UpdateSaleDeadline(updated.items, clock.ElapsedGameSeconds, sellBox.sellDelayGameSeconds);
                if (changed)
                {
                    if (!manager.CanWriteMain || bridge.IsRecoveringPlayerStates) return false;
                    PutBoxState(updated);
                    manager.CommitDeliveryChanges();
                    entry = updated;
                }
            }
            box.ApplySharedStorage(entry);
            return true;
        }
        if (!manager.CanWriteMain || bridge.IsRecoveringPlayerStates) return false;
        var initial = SaveManager.Instance.GetBoxState(box.boxName) ?? new BoxSaveData { boxId = box.boxName };
        if (initial.items?.id == null) { initial.items = new InventoryData(); initial.items.GenerateData(); }
        if (sellBox != null)
        {
            initial.sellQueue ??= SellBoxQueueData.FromLegacy(box.boxName, initial.items);
            initial.sellQueue.UpdateSaleDeadline(initial.items, clock.ElapsedGameSeconds, sellBox.sellDelayGameSeconds);
        }
        PutBoxState(initial);
        manager.CommitDeliveryChanges();
        return true;
    }

    // 변경 계산에 사용할 공유 원본 복사본과 기준 버전을 함께 반환합니다.
    public bool TryGetBoxSnapshot(OpenableStorageBox box, out InventoryData data, out int revision)
    {
        data = null;
        revision = -1;
        if (!IsReady || box == null || FindBox(box.boxName) != box) return false;
        var entry = State.boxes.FirstOrDefault(b => b.boxId == box.boxName);
        if (entry?.items?.id == null) return false;
        data = JsonUtility.FromJson<InventoryData>(JsonUtility.ToJson(entry.items));
        revision = manager.SharedRevision;
        return true;
    }

    // 상점의 잔액·거래 기록과 같은 Commit에 묶을 수 있도록 검증된 변경만 공유 상태에 준비합니다.
    public bool TryStageBoxChange(OpenableStorageBox box, int expectedRevision, InventoryData data)
    {
        if (!TryGetBoxState(box, out var updated, out _)) return false;
        updated.items = data;
        return TryStageBoxState(box, expectedRevision, updated);
    }

    // 전체 상태 복사본을 반환하여 재고와 표시 순서가 같은 기준 버전을 사용하게 합니다.
    public bool TryGetBoxState(OpenableStorageBox box, out BoxSaveData data, out int revision)
    {
        data = null;
        revision = -1;
        if (!IsReady || box == null || FindBox(box.boxName) != box) return false;
        var source = State.boxes.FirstOrDefault(b => b.boxId == box.boxName);
        if (source?.items?.id == null) return false;
        data = JsonUtility.FromJson<BoxSaveData>(JsonUtility.ToJson(source));
        revision = manager.SharedRevision;
        return true;
    }

    // 출고 예약과 FIFO 수량을 검사한 뒤 전체 상자를 같은 공유 변경에 준비합니다.
    private bool TryStageBoxState(OpenableStorageBox box, int expectedRevision, BoxSaveData updated)
    {
        var data = updated?.items;
        if (!IsReady || !manager.CanWriteMain || bridge.IsRecoveringPlayerStates || expectedRevision != manager.SharedRevision ||
            box == null || updated?.boxId != box.boxName ||
            data?.id == null || data.quantity?.Length != data.id.Length || data.durability?.Length != data.id.Length ||
            !TryGetBoxSnapshot(box, out var current, out _) || current.id.Length != data.id.Length) return false;
        if (box is SellBox && (updated.sellQueue == null || !updated.sellQueue.IsValid(data))) return false;
        // 돈만 바뀌는 기존 입출금은 예약 공간에 영향이 없어 허용합니다.
        if (HasPreparedDeposit(box.boxName) && (!data.id.SequenceEqual(current.id) || !data.quantity.SequenceEqual(current.quantity) ||
            !data.durability.SequenceEqual(current.durability) ||
            JsonUtility.ToJson(updated.sellQueue) != JsonUtility.ToJson(State.boxes.First(b => b.boxId == box.boxName).sellQueue))) return false;
        var reserved = State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == box.boxName).ToList();
        if (reserved.Where(d => d.rewardType == RewardType.Money).Sum(d => (long)d.amount) > data.money) return false;
        foreach (var group in reserved.Where(d => d.rewardType == RewardType.Item).GroupBy(d => d.sourceSlot))
        {
            int slot = group.Key;
            if (slot < 0 || slot >= data.id.Length || group.Any(d => d.itemId != data.id[slot] || !d.durability.Equals(data.durability[slot])) ||
                group.Sum(d => (long)d.amount) > data.quantity[slot]) return false;
        }
        PutBoxState(updated);
        return true;
    }

    // 판매와 FIFO 변경을 재고·금액과 함께 발행합니다.
    public bool PublishBoxState(OpenableStorageBox box, int expectedRevision, BoxSaveData data)
    {
        if (!TryStageBoxState(box, expectedRevision, data)) return false;
        manager.CommitDeliveryChanges();
        return true;
    }

    // 실제 대상과 계산 기준 버전이 유효한 변경만 발행해 오래된 물리 스냅샷의 덮어쓰기를 막습니다.
    public bool PublishBox(OpenableStorageBox box, int expectedRevision, InventoryData data)
    {
        if (!TryStageBoxChange(box, expectedRevision, data)) return false;
        manager.CommitDeliveryChanges();
        return true;
    }

    // 원본 참조를 공유하지 않고 전체 상자 상태를 교체합니다.
    private void PutBoxState(BoxSaveData data)
    {
        int index = State.boxes.FindIndex(b => b.boxId == data.boxId);
        var copy = JsonUtility.FromJson<BoxSaveData>(JsonUtility.ToJson(data));
        if (index < 0) State.boxes.Add(copy); else State.boxes[index] = copy;
    }

    // 수령 직후 스냅샷보다 오래된 응답이 복원 자료를 덮지 않게 합니다.
    private void PutRecipient(PlayerData player)
    {
        var old = State.recipients.FirstOrDefault(p => p.playerId == player.playerId);
        if (old != null && old.inventoryActor == player.inventoryActor && old.inventorySequence > player.inventorySequence) return;
        if (old != null) State.recipients.Remove(old);
        State.recipients.Add(JsonUtility.FromJson<PlayerData>(JsonUtility.ToJson(player)));
    }

    // 모든 참가자와 새 방장의 저장 캐시를 확정된 지급/상자 상태로 맞춥니다.
    public void ApplySharedState()
    {
        if (!IsReady) return;
        State.deliveries ??= new(); State.boxes ??= new(); State.recipients ??= new(); State.purchases ??= new();
        State.sellBoxDeposits ??= new();
        bool initial = observedSaveId != SaveId;
        if (initial) { observedSaveId = SaveId; announced.Clear(); blockedNotices.Clear(); retryAt.Clear(); depositRetryAt.Clear(); localDepositRequest = null; }
        foreach (var entry in State.boxes)
        {
            SaveManager.Instance.UpdateBoxCache(entry);
            FindBox(entry.boxId, false)?.ApplySharedStorage(entry);
        }
        foreach (var recipient in State.recipients)
        {
            var connected = PhotonNetwork.PlayerList.FirstOrDefault(p => QuestNetworkBridge.PlayerId(p) == recipient.playerId);
            // 재입장 이전 Actor의 지급 스냅샷이 현재 세션의 인벤토리를 덮지 않게 합니다.
            if (connected != null && connected.ActorNumber != recipient.inventoryActor) continue;
            SaveManager.Instance.UpdatePlayerCache(recipient);
        }
        foreach (var delivery in State.deliveries.Where(d => d.status == RewardDeliveryStatus.Delivered))
        {
            if (!string.IsNullOrEmpty(delivery.sourceFieldId))
            {
                FieldItem.FindPickup(delivery.sourceFieldId)?.CompletePickup();
                continue;
            }
            if (!announced.Add(delivery.deliveryId) || initial || !string.IsNullOrEmpty(delivery.sourceBoxId)) continue;
            if (delivery.destination == RewardDestination.PlayerInventory && delivery.recipientPlayerId != QuestNetworkBridge.LocalPlayerId) continue;
            string content = delivery.rewardType == RewardType.Money ? $"{delivery.amount}G" :
                $"{ItemDatabase.Instance?.GetItem(delivery.itemId)?.itemName ?? "아이템"} ×{delivery.amount}";
            OnNotice?.Invoke(delivery.destination == RewardDestination.Mailbox ? $"공용 우편함에 {content} 보상이 도착했습니다." : $"{content} 보상을 받았습니다.");
        }
        RequestProcessing();
    }

    // UI에는 예약한 수량을 제외해 추가 출고 가능한 수량만 보여 줍니다.
    public InventoryData GetVisibleBoxData(string boxId, InventoryData original)
    {
        if (!IsReady || original == null) return original;
        var visible = JsonUtility.FromJson<InventoryData>(JsonUtility.ToJson(original));
        foreach (var pending in State.deliveries.Where(d => d.status == RewardDeliveryStatus.Pending && d.sourceBoxId == boxId))
        {
            if (pending.rewardType == RewardType.Money) visible.money = Math.Max(0, visible.money - pending.amount);
            else if (pending.sourceSlot >= 0 && pending.sourceSlot < visible.id.Length)
            {
                visible.RemoveItem(pending.sourceSlot, pending.amount);
                if (visible.id[pending.sourceSlot] == -1) visible.durability[pending.sourceSlot] = -1f;
            }
        }
        return visible;
    }

    // 같은 지급의 대기 알림은 세션 동안 한 번만 표시합니다.
    private void NoticeOnce(string id, string message) { if (blockedNotices.Add(id)) OnNotice?.Invoke(message); }

    // 공유 상태가 교체될 수 있으므로 항상 ID로 현재 지급 기록을 조회합니다.
    public RewardDelivery FindDelivery(string id) => IsReady ? State.deliveries.FirstOrDefault(d => d.deliveryId == id) : null;

    // 활성 네트워크 상자의 ID가 유일할 때만 반환하며 준비 전 중복도 임의로 선택하지 않습니다.
    public static OpenableStorageBox FindBox(string boxId, bool requireReady = true)
    {
        if (string.IsNullOrWhiteSpace(boxId)) return null;
        var matches = FindObjectsByType<OpenableStorageBox>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
            .Where(b => b.isActiveAndEnabled && b.boxName == boxId && b.GetComponent<PhotonView>() != null && b.GetComponent<PhotonView>().ViewID != 0).ToArray();
        if (matches.Length > 1)
        {
            if (duplicateBoxWarnings.Add(boxId)) Debug.LogError($"[Storage] 중복된 상자 ID '{boxId}'의 거래를 차단합니다: {string.Join(", ", matches.Select(b => b.name))}");
            return null;
        }
        duplicateBoxWarnings.Remove(boxId);
        return matches.Length == 1 && (!requireReady || matches[0].IsStorageReady) ? matches[0] : null;
    }
}
