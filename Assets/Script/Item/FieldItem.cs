using Photon.Pun;
using System;
using System.Collections;
using System.Linq;
using UnityEngine;


public class FieldItem : InteractableObject, ISavable
{
    public int itemID; //연관된 아이템 DB의 아이디
    public int amount; //개수
    public float durability = -1; //내구성, 또는 게이지형 장비 및 소모품 전용
    //private Inventory inventory;
    public bool ifPool = true;
    [SerializeField] private string pickupId;
    public string PickupId => pickupId;
    private bool pickupCompleted;
    private bool pickupDestroyRequested;
    [SerializeField, HideInInspector] private bool scenePlaced;
    private bool placementBound;
    private bool placementValid;
    private bool placementReady;
    private bool authoredActive;
    private bool authoredActiveCaptured;
    public bool IsScenePlaced => scenePlaced;
    public bool IsPlacementReady => placementReady;

    // 배치 아이템은 Awake부터 숨겨 공유 상태가 도착하기 전 상호작용과 물리 이동을 막습니다.
    protected override void Awake()
    {
        base.Awake();
        var region = GetComponentInParent<PlacedItemRegion>(true);
        scenePlaced |= region != null && region.Placements.Any(p => p.item == this);
        if (scenePlaced && !placementReady && !pickupCompleted) HoldPlacement();
    }

    // 제작 당시 활성 상태를 한 번만 보관하여 비활성 구역과 비활성 아이템도 그대로 복원합니다.
    private void HoldPlacement()
    {
        if (!authoredActiveCaptured)
        {
            authoredActive = gameObject.activeSelf;
            authoredActiveCaptured = true;
        }
        isInteractable = false;
        gameObject.SetActive(false);
    }

    // 구역이 확정한 ID만 사용하며 중복·누락 배치는 로컬 즉시 지급 경로까지 차단합니다.
    public void BindScenePlacement(string id, bool valid = true)
    {
        scenePlaced = true;
        if (placementBound && pickupId == id && placementValid == valid) return;
        placementBound = true;
        placementValid = valid && IsPlacedPickupId(id);
        placementReady = false;
        pickupId = id;
        pv = GetComponent<PhotonView>();
        HoldPlacement();
        if (!placementValid) Debug.LogError($"[PlacedItem] Invalid or duplicate placement: {id}", this);
    }

    // 저장 완료 기록 적용은 반복 호출해도 재활성화나 추가 지급을 일으키지 않습니다.
    public void ApplySavedPlacementState()
    {
        if (!scenePlaced || !placementBound || !placementValid || RewardDeliveryService.Instance?.IsReady != true) return;
        if (RewardDeliveryService.Instance.IsFieldPickupCompleted(pickupId)) { CompletePickup(); return; }
        if (pickupCompleted || placementReady) return;
        if (!usePhoton || pv == null || pv.sceneViewId <= 0 || amount <= 0 || ItemDatabase.Instance?.GetItem(itemID) == null)
        {
            Debug.LogError($"[PlacedItem] Check scene PhotonView, usePhoton, item data and amount: {pickupId}", this);
            return;
        }
        placementReady = true;
        isInteractable = true;
        gameObject.SetActive(authoredActive);
    }

    // 배치 ID의 예약된 접두사는 일반 월드 드롭 복원과 구별할 때도 사용합니다.
    public static bool IsPlacedPickupId(string id) => id != null && id.StartsWith("placed/", StringComparison.Ordinal);

    // 요청자와 방장이 같은 준비·데이터·씬 View 조건을 확인합니다.
    private bool CanRequestPlacedPickup() => !scenePlaced || (placementBound && placementValid && placementReady &&
        !pickupCompleted && PhotonNetwork.InRoom && usePhoton && pv != null && pv.IsSceneView && pv.ViewID > 0 &&
        PhotonView.Find(pv.ViewID) == pv && FindPickup(pickupId) == this &&
        RewardDeliveryService.Instance?.IsReady == true && amount > 0 && ItemDatabase.Instance?.GetItem(itemID) != null);

    // 중복 또는 미준비 배치를 지급 대상에서 제외하고 저장 복원 이후의 유일한 대상만 반환합니다.
    public static FieldItem FindPickup(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var matches = FindObjectsByType<FieldItem>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(f => f.pickupId == id).Take(2).ToArray();
        if (matches.Length != 1) return null;
        var field = matches[0];
        return field.scenePlaced && (!field.placementBound || !field.placementValid || !field.placementReady) ? null : field;
    }

    // 방장이 생성한 필드 식별자만 받아 이전 방이나 다른 요청자가 바꾸지 못하게 합니다.
    [PunRPC]
    protected void RPC_SetPickupId(string id, PhotonMessageInfo info)
    {
        if (info.Sender != PhotonNetwork.MasterClient || string.IsNullOrEmpty(id)) return;
        if (scenePlaced && (!placementBound || id != pickupId)) return;
        if (!scenePlaced && IsPlacedPickupId(id)) return;
        pickupId = id;
        if (RewardDeliveryService.Instance?.IsFieldPickupCompleted(id) == true) CompletePickup();
    }

    // 방장 변경 후 늦게 입장하는 플레이어도 새 방장이 보낸 최신 식별자를 받습니다.
    public void PublishPickupIdentity()
    {
        // 배치 ID는 모든 클라이언트의 씬에 저장되어 있어 버퍼 RPC를 발행하지 않습니다.
        if (scenePlaced) return;
        if (!PhotonNetwork.InRoom || !PhotonNetwork.IsMasterClient || !usePhoton || pv == null || pv.ViewID == 0 || pickupCompleted) return;
        if (string.IsNullOrEmpty(pickupId)) pickupId = Guid.NewGuid().ToString("N");
        PhotonNetwork.RemoveBufferedRPCs(pv.ViewID, nameof(RPC_SetPickupId));
        pv.RPC(nameof(RPC_SetPickupId), RpcTarget.AllBuffered, pickupId);
    }

    // 수령이 확정된 대상은 저장 대상에서 즉시 제외하고 방장이 네트워크에서 제거합니다.
    public void CompletePickup()
    {
        // 배치는 실제 Delivered 기록이 확정된 경우에만 숨기고 구역 참조를 보존합니다.
        if (scenePlaced && RewardDeliveryService.Instance?.IsFieldPickupCompleted(pickupId) != true) return;
        pickupCompleted = true;
        isInteractable = false;
        gameObject.SetActive(false);
        if (scenePlaced) { placementReady = true; return; }
        // 손님으로서 숨겨 둔 대상도 방장을 넘겨받으면 네트워크 제거를 마칩니다.
        if (pickupDestroyRequested) return;
        if (PhotonNetwork.InRoom && usePhoton && pv != null && pv.ViewID != 0)
        {
            if (!PhotonNetwork.IsMasterClient) return;
            pickupDestroyRequested = true;
            PhotonNetwork.Destroy(gameObject);
        }
        else
        {
            pickupDestroyRequested = true;
            Destroy(gameObject);
        }
    }

    public override InteractionType GetInteractionType() => InteractionType.Gauge; //사실 이 구조면 InteractionType이 필요없을거 같기도

    [Serializable]
    public struct FieldItemSaveStruct
    {
        public int itemID;
        public int amount;
        public float durability;
        public string pickupId;
    }

    // 네트워크 식별자를 준비하고 기존 상호작용 대기 시간을 적용합니다.
    public virtual void Start()
    {
        if (scenePlaced) { holdDuration = 1f; isInteractable = placementReady && !pickupCompleted; return; }
        if (PhotonNetwork.InRoom && usePhoton && pv != null && pv.ViewID != 0) PublishPickupIdentity();
        else if (string.IsNullOrEmpty(pickupId)) pickupId = Guid.NewGuid().ToString("N");
        StartCoroutine(WaitforGetable());
        holdDuration = 1f;
        
    }

    // 실제 인벤토리 획득 결과에 따라 대상 수명을 결정합니다.
    public override void Interact() //카메라가 이 오브젝트를 바라볼 때 호출됨
    {
        //Debug.Log("Item Detected");
        if (GetInteractionType() == InteractionType.Instant)
        {
            if (isInteractable && Input.GetMouseButtonDown(1))
            {
                //Debug.Log("아이템 습득 시도");
                GetItem();

            }

            if (isInteractable && Input.GetKey(KeyCode.E))
            {
                UpdateGuage(true, holdDuration);
            }
            else
            {
                UpdateGuage(false, holdDuration);
            }
        }
        else
        {
            if (isInteractable && Input.GetMouseButton(1))
            {
                UpdateGuage(true, holdDuration);
            }
            else
            {
                UpdateGuage(false, holdDuration);
            }
        }
        
    }

    // 실패한 획득은 다음 상호작용으로 다시 시도할 수 있게 유지합니다.
    public override void HoldInteract()
    {
        GetItem();
    }

    //현재로서는 Instant, Guage만 정의되어있음

    // 네트워크 필드는 방장에게 요청하고 오프라인 필드는 추가 성공 뒤에만 제거합니다.
    public virtual void GetItem()
    {
        if (!gameObject.activeInHierarchy || !isInteractable || !CanRequestPlacedPickup()) return;
        if (PhotonNetwork.InRoom && usePhoton && pv != null && pv.ViewID != 0) { RequestGetItem(); return; }
        inventory = Inventory.Local ?? inventory;
        if (inventory == null || !inventory.TryAddItem(itemID, amount, durability)) return;
        isInteractable = false;
        CompletePickup();
        var item = ItemDatabase.Instance.GetItem(itemID);
        if (item != null) QuestManager.Instance?.ReportObjectiveProgress(ObjectiveType.CollectItem, amount, item.stringID);
    }

    // 씬 UI의 공유 ViewID 대신 실제 요청자 캐릭터의 ViewID를 방장에게 전달합니다.
    public void RequestGetItem()
    {
        if (!CanRequestPlacedPickup() || !gameObject.activeInHierarchy) return;
        var local = Inventory.Local;
        if (!isInteractable || local == null || Player.localPlayer == null || pv == null || string.IsNullOrEmpty(pickupId)) return;
        var requester = Player.localPlayer.photonView;
        if (requester != null && requester.IsMine)
            pv.RPC(nameof(PunRPC_TryToPickup), RpcTarget.MasterClient, requester.ViewID);
    }

    // 생성 직후 즉시 다시 줍지 못하도록 기존 지연을 유지합니다.
    IEnumerator WaitforGetable()
    {
        yield return new WaitForSeconds(2f);
        isInteractable = !pickupCompleted && (!scenePlaced || placementReady);
    }

    // 발신자 소유 캐릭터인지 검사하고 로컬 UI 인벤토리로 전달할 지급을 예약합니다.
    [PunRPC]
    protected void PunRPC_TryToPickup(int requesterViewID, PhotonMessageInfo info)
    {
        if (!PhotonNetwork.IsMasterClient || !gameObject.activeInHierarchy || !isInteractable ||
            !CanRequestPlacedPickup() || string.IsNullOrEmpty(pickupId)) return;
        var requester = PhotonView.Find(requesterViewID);
        if (requester == null || requester.Owner != info.Sender || requester.GetComponent<Player>() == null) return;
        RewardDeliveryService.Instance?.RequestFieldPickup(this, QuestNetworkBridge.PlayerId(info.Sender));
    }

    // 네트워크 생성 정보에서 아이템 ID와 수량을 읽습니다.
    public void OnPhotonInstantiate(PhotonMessageInfo info)
    {
        Debug.Log($"[RECEIVER CHECK] OnPhotonInstantiate called for {this.gameObject.name}.");

        object[] data = info.photonView.InstantiationData;

        // 데이터가 아예 없는지 확인
        if (data == null)
        {
            //Debug.LogError("[RECEIVER CHECK] Instantiation data is NULL! No data was received.");
            return;
        }

        //Debug.Log($"[RECEIVER CHECK] Received data array with length: {data.Length}");

        // 데이터는 있는데 내용물이 부족한지 확인
        if (data.Length >= 2)
        {
            // 데이터가 정상일 경우, 어떤 값을 받았는지 확인
            int receivedID = (int)data[0];
            int receivedAmount = (int)data[1];
            //Debug.Log($"[RECEIVER CHECK] Data received. ID: {receivedID}, Amount: {receivedAmount}");

            this.itemID = receivedID;
            this.amount = receivedAmount;

            //Debug.Log($"[RECEIVER CHECK] Successfully set this item's ID to {this.itemID}");
        }
        else
        {
            Debug.LogError("[RECEIVER CHECK] Instantiation data was received, but it's too short!");
        }
    }

    // 생성·복원 호출이 사용하는 기존 아이템 속성 RPC를 유지합니다.
    [PunRPC]
    public void PunRPC_SetItemProperties(int id, int amt, float durability)
    {
        this.itemID = id;
        this.amount = amt;
        this.durability = durability;
        Debug.Log($"[PROPERTY SET] Item properties received via RPC. ID set to {this.itemID}, Amount to {this.amount}");
    }

    public string PrefabPath
    {
        get
        {
            string path = $"FieldItem/Object{itemID}";
            if (Resources.Load(path) == null)
            {
                Debug.Log("아이템이 존재하지 않습니다! 기본 아이템 경로로 설정합니다.");
                return "FieldItem/Object1";
            }
            return path;
        }
    }

    // 필드 고유 ID도 저장하여 진행 중 습득을 재접속 후 같은 대상으로 복원합니다.
    public string GetSaveDataJson()
    {
        FieldItemSaveStruct data = new FieldItemSaveStruct
        {
            itemID = this.itemID,
            amount = this.amount,
            durability = this.durability,
            pickupId = this.pickupId
        };
        return JsonUtility.ToJson(data);
    }

    // 저장된 식별자와 내용물을 복원하고 모든 참가자에게 같은 값을 알립니다.
    public void RestoreSaveData(string json)
    {
        if (scenePlaced) { ApplySavedPlacementState(); return; }
        FieldItemSaveStruct data = JsonUtility.FromJson<FieldItemSaveStruct>(json);
        if (IsPlacedPickupId(data.pickupId)) return;
        pickupId = string.IsNullOrEmpty(data.pickupId) ? Guid.NewGuid().ToString("N") : data.pickupId;
        // 마스터 클라이언트가 복구하면서 다른 클라이언트에게도 동기화
        if (pv != null && PhotonNetwork.IsMasterClient)
        {
            PublishPickupIdentity();
            pv.RPC(nameof(PunRPC_SetItemProperties), RpcTarget.All, data.itemID, data.amount, data.durability);
        }
    }
}
