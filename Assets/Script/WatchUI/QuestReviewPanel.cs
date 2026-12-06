using System;
using System.Collections;
using System.Linq;
using TMPro;
using UnityEngine;

public class QuestReviewPanel : WatchPanelBase
{
    [SerializeField] private TMP_Text _descriptionText;
    [SerializeField] private TMP_Text _rewardsText;
    [SerializeField] private UnityEngine.UI.Button _acceptButton;
    [SerializeField] private UnityEngine.UI.Button _backButton;

    public event Action BackRequested;

    private QuestManager manager;
    private Coroutine binding;
    private string selectedQuestId;
    private bool returnRequested;

    // 처음 활성화될 때 버튼을 한 번 연결하며, 미리 전달된 선택 ID는 유지합니다.
    private void Awake()
    {
        if (_acceptButton != null) _acceptButton.onClick.AddListener(CompleteSelectedQuest);
        if (_backButton != null) _backButton.onClick.AddListener(RequestReturn);
    }

    // 비활성 상태에서도 ID를 받아 두고, 실행 객체가 교체되어도 같은 퀘스트를 조회합니다.
    public void SelectQuest(string questId)
    {
        selectedQuestId = questId;
        returnRequested = false;
        ClearDisplay();
        RefreshData();
    }

    // 준비되지 않은 동안 임시 문구를 숨기고 관리자와 로컬 플레이어를 기다립니다.
    private void OnEnable()
    {
        ClearDisplay();
        binding = StartCoroutine(BindWhenReady());
    }

    // 목록이 비활성화된 동안 상세 패널이 직접 최신 퀘스트 변경을 구독합니다.
    private IEnumerator BindWhenReady()
    {
        yield return new WaitUntil(() => QuestManager.Instance != null
            && QuestManager.Instance.IsInitialized && Player.localPlayer != null);

        manager = QuestManager.Instance;
        manager.OnQuestListUpdated += RefreshData;
        binding = null;
        RefreshData();
    }

    // 창 닫기와 씬 종료 시 대기 및 구독을 해제하여 숨은 화면이 갱신되지 않게 합니다.
    private void OnDisable()
    {
        if (binding != null) StopCoroutine(binding);
        binding = null;
        if (manager != null) manager.OnQuestListUpdated -= RefreshData;
        manager = null;
    }

    // 자신이 연결한 버튼 콜백만 제거합니다.
    private void OnDestroy()
    {
        if (_acceptButton != null) _acceptButton.onClick.RemoveListener(CompleteSelectedQuest);
        if (_backButton != null) _backButton.onClick.RemoveListener(RequestReturn);
    }

    // 화면 전환을 완료할 때 이전 선택과 표시를 비워 재열기 시 잔상을 방지합니다.
    public override void OnClose()
    {
        selectedQuestId = null;
        returnRequested = false;
        ClearDisplay();
    }

    // 선택 ID의 최신 설명·목표·보상을 표시하고 기존 완료 UI와 같은 버튼 조건을 적용합니다.
    public override void RefreshData()
    {
        if (!isActiveAndEnabled || manager == null || !manager.IsInitialized
            || Player.localPlayer == null || string.IsNullOrEmpty(selectedQuestId)) return;

        var quest = FindSelectedQuest();
        if (quest == null)
        {
            ClearDisplay();
            RequestReturn();
            return;
        }

        string objectives = string.Join("\n", quest.objectives.Select(o =>
            $"{o.description} ({o.currentAmount}/{o.targetAmount})"));
        if (_descriptionText != null)
            _descriptionText.text = string.IsNullOrEmpty(quest.description) ? objectives
                : string.IsNullOrEmpty(objectives) ? quest.description : quest.description + "\n\n" + objectives;

        string rewards = string.Join("\n", quest.rewards
            .Where(RewardDeliveryService.IsSupported).Select(FormatReward));
        if (_rewardsText != null) _rewardsText.text = string.IsNullOrEmpty(rewards) ? "보상 없음" : rewards;

        if (_acceptButton != null)
        {
            _acceptButton.gameObject.SetActive(!quest.autoComplete);
            _acceptButton.interactable = !quest.autoComplete && QuestManager.AreObjectivesComplete(quest);
        }
    }

    // 현재 플레이어에게 실제로 노출되는 활성 퀘스트에서 선택 항목을 다시 찾습니다.
    private QuestRuntimeData FindSelectedQuest() => manager == null || Player.localPlayer == null
        ? null : manager.GetActiveQuestsForPlayer(Player.localPlayer)
            .FirstOrDefault(q => q.questID == selectedQuestId);

    // 기존 QuestUI와 같은 아이템 이름·수량·지급 위치를 표시합니다.
    private static string FormatReward(QuestReward reward)
    {
        string content = reward.rewardType == RewardType.Money ? $"{reward.amount}G" :
            $"{ItemDatabase.Instance?.GetItemByStringId(reward.itemID)?.itemName ?? reward.itemID} ×{reward.amount}";
        return content + (reward.destination == RewardDestination.Mailbox
            ? " — 공용 우편함 지급" : " — 인벤토리 지급");
    }

    // 클릭 직전 조건을 재확인하고 실제 완료·보상·저장은 기존 관리자에게 맡깁니다.
    private void CompleteSelectedQuest()
    {
        if (!isActiveAndEnabled || manager == null || !manager.IsInitialized) return;
        var quest = FindSelectedQuest();
        if (quest == null || quest.autoComplete || !QuestManager.AreObjectivesComplete(quest))
        {
            RefreshData();
            return;
        }
        manager.CompleteQuest(quest);
    }

    // 넘기기 또는 선택 항목 제거 시 상태 변경 없이 목록 복귀를 한 번 요청합니다.
    private void RequestReturn()
    {
        if (!isActiveAndEnabled || returnRequested) return;
        returnRequested = true;
        BackRequested?.Invoke();
    }

    // 초기 대기·선택 해제 시 샘플 문구와 완료 버튼을 함께 숨깁니다.
    private void ClearDisplay()
    {
        if (_descriptionText != null) _descriptionText.text = string.Empty;
        if (_rewardsText != null) _rewardsText.text = string.Empty;
        if (_acceptButton != null)
        {
            _acceptButton.interactable = false;
            _acceptButton.gameObject.SetActive(false);
        }
    }
}
