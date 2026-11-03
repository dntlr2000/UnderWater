using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;


public class InventoryFrame : MonoBehaviour
{
    protected InventoryData inventoryData;
    public ItemUIManager ItemUI;

    protected string inventoryName;
    protected int INVENTORY_SIZE = 25;

    public int NormalSlotCount => inventoryData?.id == null ? 0 : Math.Min(INVENTORY_SIZE, inventoryData.id.Length);
    public bool IsInventoryReady => inventoryData?.id != null;

    public virtual void GenerateData(int slots = 25, int equipSlots = 0)
    {
        inventoryData = new InventoryData();
        INVENTORY_SIZE = slots;
        inventoryData.GenerateData(slots + equipSlots);
        //GetItem(0, 1);
        Debug.Log("Inventory data generated");
        Debug.Log($"Generated InventorySize = {inventoryData.id.Length}");
    }

    // 아이템 추가 전후의 실제 수량을 비교해 획득 성공 여부를 반환
    public bool TryAddItem(int id, int quantity = 1, float durability = -1f)
    {
        if (quantity <= 0 ||
            inventoryData == null ||
            inventoryData.id == null ||
            ItemUI == null ||
            ItemDatabase.Instance == null ||
            ItemDatabase.Instance.GetItem(id) == null)
        {
            return false;
        }

        int beforeCount = GetOwnedItemCount(id);

        GetItem(id, quantity, durability);

        return GetOwnedItemCount(id) == beforeCount + quantity;
    }

    // 획득 직후의 인벤토리 데이터를 저장·전송용 복사본으로 반환합니다.
    public InventoryData CaptureInventorySnapshot()
    {
        if (inventoryData == null)
            return null;

        string json = JsonUtility.ToJson(inventoryData);
        return JsonUtility.FromJson<InventoryData>(json);
    }


    public void GetItem(int id, int quantitiy = 1, float durability = -1)
    {
        Debug.Log($"InventorySIze = {INVENTORY_SIZE}, {inventoryData.id.Length}");
        //같은 아이템이 이미 존재하는지 확인 먼저 한 후 빈 슬롯을 찾기
        for (int i = 0; i < INVENTORY_SIZE; i++)
        {
            if (inventoryData.id[i] == id)
            {
                if (GetSingularity(i) == true) break;

                inventoryData.quantity[i] += quantitiy;
                Debug.Log($"Item added in slot{i}. current quantity = {inventoryData.quantity[i]}");
                ItemUI.SetQuantity(i, inventoryData.quantity[i], GetSingularity(i));
                return;
            }
        }

        for (int i = 0; i < INVENTORY_SIZE; i++) //비어있는 경우. 임시로 -1로 설정c
        {
            if (inventoryData.id[i] == -1)
            {
                Debug.Log($"Found empty slots. Slot index = {i}");
                inventoryData.quantity[i] = quantitiy;
                inventoryData.id[i] = id;
                //if (durability != -1) inventoryData.durability[i] = durability;
                SetDurability(i, durability);

                //inventoryData.item.LoadIcons(inventoryData.id[i]);

                Sprite ItemSprite = ItemDatabase.Instance.GetIcons(id);
                if (ItemSprite == null)
                {
                    Debug.LogWarning($"ID가 {id}인 아이템 아이콘을 찾을 수 없습니다.");
                    return;
                }
                if (ItemUI == null)
                {
                    Debug.LogWarning("ItemUI가 할당되지 않았습니다.");
                }

                ItemUI.LoadIcons(i, ItemSprite);
                ItemUI.SetQuantity(i, quantitiy, GetSingularity(i));
                return;
            }
        }
    }

    public void RemoveItem(int index, int amount)
    {
        if (inventoryData.id[index] == -1)
        {
            return;
        }
        else
        {
            inventoryData.quantity[index] -= amount;
            ItemUI.SetQuantity(index, inventoryData.quantity[index], GetSingularity(index));

            if (inventoryData.quantity[index] <= 0)
            {
                inventoryData.id[index] = -1;
                ItemUI.ResetIcons(index);
            }
        }
    }

    public void RemoveAllItem(int index)
    {
        if (inventoryData.id[index] == -1)
        {
            return;
        }
        else
        {
            inventoryData.id[index] = -1;
            inventoryData.quantity[index] = 0;
            inventoryData.durability[index] = -1;
            Debug.Log($"Removed Item in slot {index}");

            ItemUI.ResetIcons(index);
        }
    }

    public virtual void MoveItemSlot(int before, int after)
    {
        if (inventoryData.id[before] == -1) return;
        Sprite ItemSpriteAfter;
        if (inventoryData.id[after] == -1) //옮기는 자리가 빈 자리임
        {
            if (after > INVENTORY_SIZE - 1 && !CheckEquipableItem(inventoryData.id[before])) return; //장비칸에다 착용 불가능한 장비를 착용하려 시도할 때

            inventoryData.id[after] = inventoryData.id[before];
            inventoryData.quantity[after] = inventoryData.quantity[before];
            //inventoryData.durability[after] = inventoryData.durability[before];
            SetDurability(after, inventoryData.durability[before]); //내구도 UI 작업은 여기에 포함되어 있음

            ItemSpriteAfter = ItemDatabase.Instance.GetIcons(inventoryData.id[after]);

            ItemUI.LoadIcons(after, ItemSpriteAfter);
            ItemUI.SetQuantity(after, inventoryData.quantity[after], GetSingularity(after));
            ItemUI.SetDurability(after, inventoryData.durability[after], ItemDatabase.Instance.getMaxDurability(inventoryData.id[after]));

            RemoveAllItem(before);
        }
        //각 위치에 아이템이 존재할 때
        else
        {
            if (after > INVENTORY_SIZE - 1 && !CheckEquipableItem(inventoryData.id[before])) return;
            if (before > INVENTORY_SIZE - 1 && !CheckEquipableItem(inventoryData.id[after])) return;

            int tempID = inventoryData.id[after];
            int tempQuantity = inventoryData.quantity[after];
            float tempDurability = inventoryData.durability[after];

            inventoryData.id[after] = inventoryData.id[before];
            inventoryData.quantity[after] = inventoryData.quantity[before];
            inventoryData.durability[after] = inventoryData.durability[before];

            inventoryData.id[before] = tempID;
            inventoryData.quantity[before] = tempQuantity;
            inventoryData.durability[before] = tempDurability;

            ItemSpriteAfter = ItemDatabase.Instance.GetIcons(inventoryData.id[after]);
            Sprite ItemSpriteBefore = ItemDatabase.Instance.GetIcons(inventoryData.id[before]);
            ItemUI.LoadIcons(after, ItemSpriteAfter);
            ItemUI.SetQuantity(after, inventoryData.quantity[after], GetSingularity(after));
            ItemUI.SetDurability(after, inventoryData.durability[after], ItemDatabase.Instance.getMaxDurability(inventoryData.id[after]));

            ItemUI.LoadIcons(before, ItemSpriteBefore);
            ItemUI.SetQuantity(before, inventoryData.quantity[before], GetSingularity(before));
            ItemUI.SetDurability(before, inventoryData.durability[before], ItemDatabase.Instance.getMaxDurability(inventoryData.id[before]));
        }

        Debug.Log($"Switched Items Slot {before} <-> Slot {after}");

    }

    // 구매 확인 중에는 같은 개인 잔액의 중복 지출을 막습니다.
    public void GetMoney(int value)
    {
        if (value < 0 && this is Inventory && ShopPurchaseService.Instance?.IsBusy == true) return;
        if (inventoryData.money < 0 && value <= 0) return;
        inventoryData.money += value;
        if (inventoryData.money < 0) inventoryData.money = 0;
        ItemUI.UpdateMoney(inventoryData.money);
    }

    public int GetMoneyData()
    {
        return inventoryData.money;
    }

    public int GetItemID(int index)
    {
        //Debug.Log($"GetItemID가 호출되었습니다 : {inventoryData.id[index]}");
        return inventoryData.id[index];
    }

    public int GetQuantity(int index)
    {
        return inventoryData.quantity[index];
    }

    public string GetName(int index)
    {
        return inventoryData.GetItemName(index);
    }

    public Sprite GetIcon(int index)
    {
        return ItemDatabase.Instance.GetIcons(index);
    }

    public bool GetSingularity(int index)
    {
        return ItemDatabase.Instance.getSingularity(inventoryData.id[index]);
    }

    public void SetDurability(int index, float durability)
    {
        inventoryData.durability[index] = durability;

        int itemId = inventoryData.id[index];
        float maxDurability = -1;
        if (itemId != -1) maxDurability = ItemDatabase.Instance.getMaxDurability(itemId);
        if (itemId == -1 || maxDurability == -1)
        {
            ItemUI.itemSlots[index].durabilityRoot.gameObject.SetActive(false);
            return;
        }
        
        ItemUI.SetDurability(index, inventoryData.durability[index], maxDurability);
    }

    public float GetDurability(int index)
    {
        return inventoryData.durability[index];
    }

    public bool CheckEquipableItem(int itemId)
    {
        if (itemId == -1) return false;
        if (ItemDatabase.Instance.ifEquipable(itemId)) return true;
        else return false;
    }

    public virtual void LoadData()
    {
        inventoryData.LoadInventory(inventoryName);
    }

    public virtual void SaveData()
    {
        inventoryData.SaveInventory(inventoryName);
    }

    public bool CheckInventoryEmpty()
    {
        for (int i = 0; i < INVENTORY_SIZE; i++)
        {
            if (inventoryData.id[i] == -1)
            {
                return true;
            }
        }
        return false;
    }

    // 작업대 연결하려고 수정함
    public int GetOwnedItemCount(int itemID)
    {
        int count = 0;
        // 장비창(INVENTORY_SIZE 이후)은 제외하고 순수 인벤토리 슬롯만 검사
        if (inventoryData != null && inventoryData.id != null)
        {
            for (int i = 0; i < inventoryData.id.Length; i++)
            {
                if (inventoryData.id[i] == itemID)
                {
                    count += inventoryData.quantity[i];
                }
            }
        }
        return count;
    }

    public void ConsumeItemByID(int itemID, int amount)
    {
        int remainingAmount = amount;

        if (inventoryData == null || inventoryData.id == null) return;

        for (int i = 0; i < inventoryData.id.Length; i++)
        {
            if (inventoryData.id[i] == itemID)
            {
                int currentSlotAmount = inventoryData.quantity[i];

                if (currentSlotAmount >= remainingAmount)
                {
                    // 이 슬롯에서 필요한 만큼 전부 뺄 수 있으면 완료!
                    RemoveItem(i, remainingAmount);
                    return;
                }
                else
                {
                    // 이 슬롯의 개수가 부족하면 있는 거라도 다 빼고 다음 슬롯 계속 검색
                    remainingAmount -= currentSlotAmount;
                    RemoveItem(i, currentSlotAmount);
                }
            }
        }

        if (remainingAmount > 0)
        {
            Debug.LogWarning($"[경고] 아이템(ID: {itemID})이 {remainingAmount}개 부족해서 덜 뺐습니다!");
        }
    }
    // 작업대 연결하려고 수정함
}


[Serializable]
public class InventoryData
{
    public int[] quantity;
    public int[] id;
    public float[] durability;
    //[NonSerialized] // 명시적으로 직렬화에서 제외
    //public ItemDatabase item; //Serializable이 아니므로 이 값이 json으로 저장되진 않음

    public int money;
    // 잔액/아이템과 같은 스냅샷으로 저장해 응답 유실 뒤에도 다시 지급하지 않습니다.
    public List<string> receivedDeliveryIds = new();
    public List<string> rejectedDeliveryIds = new();
    public List<string> appliedPurchaseIds = new();
    public List<string> appliedSellBoxDepositIds = new();
    public List<string> rejectedSellBoxDepositIds = new();

    public void GenerateData(int slots = 25)
    {
        quantity = new int[slots];
        id = new int[slots];
        durability = new float[slots];
        //item = new ItemDatabase();
        //item.GenerateData();

        for (int i = 0; i < quantity.Length; i++)
        {
            quantity[i] = 0;
            id[i] = -1;
            durability[i] = -1;
        }

        money = 0;

        //Debug.Log("InventoryData data generated");

    }

    public void GetItem(int slot, int id, int quantity = -1, float durability = -1)
    {
        this.id[slot] = id;
        this.quantity[slot] = quantity;
        this.durability[slot] = durability;
    }

    public void AddItem(int slot, int amount)
    {
        quantity[slot] += amount;
    }

    public void RemoveItem(int slot, int amount)
    {
        quantity[slot] -= amount;
        if (quantity[slot] <= 0) //아이템이 비워짐
        {
            quantity[slot] = 0;
            id[slot] = -1;
        }
    }

    public string GetItemName(int slot)
    {
        int itemId = id[slot];
        return ItemDatabase.Instance.getItemName(itemId);
    }

    //id는 그냥 id[slot]의 값

    //public int UseItem() //이 부분은 다른 스크립트에서 구현해야 할 내용인듯
    public void SaveInventory(string dataName = "inventory") //추후 멀티플레이어를 고려하여 경로를 고쳐야할듯
    {
        string path = Application.persistentDataPath + $"/{dataName}.json";
        InventoryData data = this;

        string json = JsonUtility.ToJson(data);
        File.WriteAllText(path, json);

        Debug.Log($"인벤토리 데이터 저장 경로: {path}");
    }
    
    // 구형 개별 인벤토리 파일에서도 지급 영수증을 아이템/잔액과 함께 복원합니다.
    public void LoadInventory(string dataName)
    {
        string path = Application.persistentDataPath + $"/{dataName}.json";
        if (!File.Exists(path))
        {
            Debug.LogWarning("저장된 인벤토리 정보가 없습니다.");
            return;
        }
        string json = File.ReadAllText(path);
        InventoryData data = JsonUtility.FromJson<InventoryData>(json);
        RestoreData(data);
    }

    // 불러오기 경로에 관계없이 보유 데이터와 중복 지급 방지 기록을 함께 교체합니다.
    public void RestoreData(InventoryData data)
    {
        if (data == null) return;
        if (data.quantity != null) quantity = data.quantity;
        money = data.money;
        id = data.id;
        if (data.durability != null) durability= data.durability;
        receivedDeliveryIds = data.receivedDeliveryIds ?? new List<string>();
        rejectedDeliveryIds = data.rejectedDeliveryIds ?? new List<string>();
        appliedPurchaseIds = data.appliedPurchaseIds ?? new List<string>();
    }

    // 기존 호출은 로컬 소유자에게 전달하며 새 호출은 인벤토리 소유자를 명시합니다.
    public void useItem(int index) => useItem(index, Player.localPlayer);

    // 소비 효과가 임의의 플레이어에게 적용되지 않도록 소유자를 전달합니다.
    public void useItem(int index, Player owner)
    {
        if (id == null || index < 0 || index >= id.Length || quantity[index] <= 0) return;
        quantity[index] = ItemDatabase.Instance.UseItem(id[index], quantity[index], owner);
    }


    /* 버그의 원인이라 기존의 저장 시스템으로 롤백
    public void SaveToFile(string dataName)
    {
        string path = Application.persistentDataPath + $"/{dataName}.json";
        string json = JsonUtility.ToJson(this, true); // true를 넣어주면 보기 좋게 포맷팅됩니다.
        File.WriteAllText(path, json);
        Debug.Log($"인벤토리 데이터 저장 완료: {path}");
    }

    public static InventoryData LoadFromFile(string dataName)
    {
        string path = Application.persistentDataPath + $"/{dataName}.json";
        if (File.Exists(path))
        {
            string json = File.ReadAllText(path);
            InventoryData data = JsonUtility.FromJson<InventoryData>(json);
            Debug.Log($"인벤토리 데이터 로드 완료: {path}");
            return data;
        }
        return null;
    }
    */

    public bool CheckEquipableItem(int itemId)
    {
        return true;
    }

    public bool CheckInventoryEmpty()
    {
        for (int i = 0; i < id.Length; i++)
        {
            if (id[i] != -1)
            {
                return false;
            }
        }
        return true;
    }

}
