using System;
using System.Collections;
using TMPro;
using UnityEngine;

public class QuestPanel : WatchPanelBase
{
    [SerializeField] private Transform _listContainer;
    [SerializeField] private GameObject _entryPrefab;

    public event Action<string> QuestSelected;

    private QuestManager manager;
    private Coroutine binding;

    // 실제 패널이 켜진 뒤 이전 표시를 지우고 퀘스트 초기화 완료를 기다립니다.
    private void OnEnable()
    {
        ClearList();
        binding = StartCoroutine(BindWhenReady());
    }

    // 관리자와 로컬 플레이어가 준비되면 변경 알림을 한 번 구독하고 현재 목록을 표시합니다.
    private IEnumerator BindWhenReady()
    {
        yield return new WaitUntil(() => QuestManager.Instance != null
            && QuestManager.Instance.IsInitialized && Player.localPlayer != null);

        manager = QuestManager.Instance;
        manager.OnQuestListUpdated += RefreshData;
        binding = null;
        RefreshData();
    }

    // 뒤로 가기·시계 닫기·씬 종료 시 대기와 이벤트 구독을 해제합니다.
    private void OnDisable()
    {
        if (binding != null) StopCoroutine(binding);
        binding = null;
        if (manager != null) manager.OnQuestListUpdated -= RefreshData;
        manager = null;
    }

    // 기존 퀘스트 창과 같은 대상·정렬 기준으로 실제 제목과 목표 달성 상태를 갱신합니다.
    public override void RefreshData()
    {
        // WatchUIController는 활성화 전에도 호출하므로 구독 준비 전에는 표시를 보류합니다.
        if (!isActiveAndEnabled || manager == null || !manager.IsInitialized
            || Player.localPlayer == null || _listContainer == null || _entryPrefab == null)
            return;

        ClearList();
        var active = manager.GetActiveQuestsForPlayer(Player.localPlayer);
        var ordered = QuestReminderUI.SelectVisibleQuests(active, active.Count);

        foreach (var quest in ordered)
        {
            var row = Instantiate(_entryPrefab, _listContainer);
            var titleText = row.transform.Find("Title")?.GetComponent<TextMeshProUGUI>();
            var statusText = row.transform.Find("Status")?.GetComponent<TextMeshProUGUI>();

            if (titleText != null) titleText.text = quest.title;
            if (statusText != null) statusText.text = GetStatusText(quest);
            string questId = quest.questID;
            var button = row.GetComponent<UnityEngine.UI.Button>();
            if (button != null) button.onClick.AddListener(() => SelectQuest(questId));
        }
    }

    // 보이는 목록의 선택 ID만 전달하여 오래된 실행 데이터를 상세 화면에 넘기지 않습니다.
    private void SelectQuest(string questId)
    {
        if (isActiveAndEnabled) QuestSelected?.Invoke(questId);
    }

    // 목표 달성과 실제 완료 처리를 구분하며 완료 여부는 기존 관리자 판정을 재사용합니다.
    private static string GetStatusText(QuestRuntimeData quest)
    {
        if (!QuestManager.AreObjectivesComplete(quest)) return "진행 중";
        return quest.autoComplete ? "목표 달성" : "완료 가능";
    }

    // 지연 삭제 전에 행을 숨겨 같은 프레임의 연속 갱신에서도 이전 목록이 겹치지 않게 합니다.
    private void ClearList()
    {
        if (_listContainer == null) return;
        foreach (Transform child in _listContainer)
        {
            child.gameObject.SetActive(false);
            Destroy(child.gameObject);
        }
    }
}
