using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class WatchUIController : MonoBehaviour
{
    [Header("Root")]
    [SerializeField] private GameObject _watchRoot;
    [SerializeField] private KeyCode _toggleKey = KeyCode.Backspace;
    [Header("Game Integration")]
    [SerializeField] private UIController _uiController;
    [Header("Screens")]
    [SerializeField] private GameObject _homeScreen;
    [SerializeField] private GameObject _appGridScreen;
    [Header("Flash")]
    [SerializeField] private Image _flashImage;
    [Header("Panels")]
    [SerializeField] private List<WatchPanelBase> _panels;
    [Header("Buttons - Home")]
    [SerializeField] private Button _homeToGridButton;
    [SerializeField] private Button _centerHomeButton;
    [Header("Buttons - Apps")]
    [SerializeField] private Button _btnQuest;
    [Header("Buttons - Back")]
    [SerializeField] private Button _backQuest;
    [Header("App Icon Colors")]
    [SerializeField] private Color _questColor = new Color(1f, 0.42f, 0.21f);
    [SerializeField] private Color _marketColor = new Color(0f, 0.78f, 0.59f);
    [SerializeField] private Color _journalColor = new Color(0.75f, 0.51f, 0.99f);
    [SerializeField] private Color _codexColor = new Color(0.98f, 0.75f, 0.14f);
    [SerializeField] private Color _statusColor = new Color(0.22f, 0.74f, 0.98f);

    private WatchUIAnimator _animator;
    private WatchPanelBase _currentPanel;
    private QuestPanel _questPanel;
    private QuestReviewPanel _questReviewPanel;
    private bool _isOpen;
    private int navigationVersion;
    public bool IsOpen => _isOpen;
    private readonly Dictionary<WatchPanelType, Color> _panelColors = new();

    // 비활성 패널의 참조를 먼저 연결하고 시계의 시작 화면을 초기화합니다.
    private void Awake()
    {
        _animator = GetComponent<WatchUIAnimator>();
        if (_animator == null && _watchRoot != null) _animator = _watchRoot.GetComponent<WatchUIAnimator>();
        if (_animator == null) _animator = gameObject.AddComponent<WatchUIAnimator>();
        _questPanel = FindPanel(WatchPanelType.Quest) as QuestPanel;
        _questReviewPanel = FindPanel(WatchPanelType.QuestReview) as QuestReviewPanel;
        BuildPanelColorMap();
        BindAllButtons();
        CloseAllPanelsImmediate();
        if (_watchRoot != null) _watchRoot.SetActive(false);
    }

    // 씬 종료 시 이 컨트롤러가 등록한 이벤트와 버튼 리스너만 해제합니다.
    private void OnDestroy()
    {
        if (_homeToGridButton != null) _homeToGridButton.onClick.RemoveListener(ShowAppGrid);
        if (_centerHomeButton != null) _centerHomeButton.onClick.RemoveListener(ShowHome);
        if (_btnQuest != null) _btnQuest.onClick.RemoveListener(OpenQuestList);
        if (_backQuest != null) _backQuest.onClick.RemoveListener(CloseCurrentPanel);
        if (_questPanel != null) _questPanel.QuestSelected -= OpenQuestReview;
        if (_questReviewPanel != null) _questReviewPanel.BackRequested -= ReturnToQuestList;
        if (_animator != null) _animator.CancelAll();
    }

    // 기존 앱별 진입 플래시 색상을 유지합니다.
    private void BuildPanelColorMap()
    {
        _panelColors[WatchPanelType.Quest] = _questColor;
        _panelColors[WatchPanelType.Market] = _marketColor;
        _panelColors[WatchPanelType.Journal] = _journalColor;
        _panelColors[WatchPanelType.Codex] = _codexColor;
        _panelColors[WatchPanelType.Status] = _statusColor;
    }

    // 홈·앱·목록·상세의 이동 요청을 한 컨트롤러에서 처리하도록 연결합니다.
    private void BindAllButtons()
    {
        _homeToGridButton?.onClick.AddListener(ShowAppGrid);
        _centerHomeButton?.onClick.AddListener(ShowHome);
        _btnQuest?.onClick.AddListener(OpenQuestList);
        _backQuest?.onClick.AddListener(CloseCurrentPanel);
        if (_questPanel != null) _questPanel.QuestSelected += OpenQuestReview;
        if (_questReviewPanel != null) _questReviewPanel.BackRequested += ReturnToQuestList;
    }

    // 설정된 키로 시계를 토글하며 다른 UI가 열려 있으면 신규 열기를 보류합니다.
    private void Update()
    {
        if (Input.GetKeyDown(_toggleKey) && (_isOpen || CanOpenWatch())) ToggleWatch();
    }

    // 기존 UIController의 창 중복 열기 정책을 따릅니다.
    private bool CanOpenWatch() => _uiController == null || _uiController.IsAllUIClosed();

    // 현재 시계 상태에 맞는 열기 또는 닫기 경로를 실행합니다.
    public void ToggleWatch()
    {
        if (_isOpen) CloseWatch(); else OpenWatch();
    }

    // 시계를 열 때 커서와 조작 잠금을 적용하고 홈부터 표시합니다.
    public void OpenWatch()
    {
        if (_watchRoot == null) return;
        _isOpen = true;
        _watchRoot.SetActive(true);
        if (_uiController != null)
        {
            _uiController.LockCursor(false);
            _uiController.SetPlayerControl(false);
        }
        ShowHome();
    }

    // 전환·상세 선택을 정리한 뒤 시계를 닫고 기존 조작 잠금을 해제합니다.
    public void CloseWatch()
    {
        BeginNavigation();
        _isOpen = false;
        CloseAllPanelsImmediate();
        if (_watchRoot != null) _watchRoot.SetActive(false);
        if (_uiController != null)
        {
            _uiController.LockCursor(true);
            _uiController.SetPlayerControl(true);
        }
    }

    // 홈 이동 시 상세 화면까지 정리하고 최신 전환의 완료 콜백만 허용합니다.
    public void ShowHome()
    {
        if (!_isOpen) return;
        int version = BeginNavigation();
        CloseAllPanelsImmediate();
        if (_appGridScreen != null && _appGridScreen.activeSelf)
            _animator.PlayClose(_appGridScreen.GetComponent<RectTransform>(), () =>
            {
                if (IsCurrentNavigation(version) && _homeScreen != null) _homeScreen.SetActive(true);
            });
        else if (_homeScreen != null) _homeScreen.SetActive(true);
    }

    // 앱 목록을 열기 전에 남아 있는 상세 선택과 이전 플래시를 정리합니다.
    public void ShowAppGrid()
    {
        if (!_isOpen) return;
        BeginNavigation();
        CloseAllPanelsImmediate();
        if (_homeScreen != null) _homeScreen.SetActive(false);
        if (_appGridScreen != null) _animator.PlayOpen(_appGridScreen.GetComponent<RectTransform>());
    }

    // 앱의 퀘스트 버튼은 항상 목록 화면부터 엽니다.
    private void OpenQuestList() => OpenPanel(WatchPanelType.Quest);

    // 등록된 패널을 null 항목에 영향받지 않고 조회합니다.
    private WatchPanelBase FindPanel(WatchPanelType type) => _panels?.Find(p => p != null && p.PanelType == type);

    // 앱 진입 연출을 한 번만 실행하고 취소된 플래시의 후속 호출을 무시합니다.
    public void OpenPanel(WatchPanelType type)
    {
        if (!_isOpen) return;
        var panel = FindPanel(type);
        if (panel == null) return;
        int version = BeginNavigation();
        CloseAllPanelsImmediate();
        HideNavigationScreens();
        Color color = _panelColors.TryGetValue(type, out var value) ? value : Color.white;
        if (_flashImage != null)
            _animator.PlayFlash(_flashImage, color, () => ActivatePanel(panel, version, true));
        else ActivatePanel(panel, version, true);
    }

    // 목록에서 받은 ID를 비활성 상세 패널에 전달한 뒤 별도 연출 없이 전환합니다.
    public void OpenQuestReview(string questId)
    {
        if (!_isOpen || _currentPanel != _questPanel || _questReviewPanel == null
            || string.IsNullOrEmpty(questId)) return;
        int version = BeginNavigation();
        CloseAllPanelsImmediate();
        HideNavigationScreens();
        _questReviewPanel.SelectQuest(questId);
        ActivatePanel(_questReviewPanel, version, false);
    }

    // 넘기기 또는 완료 결과 반영 시 상태를 건드리지 않고 최신 목록으로 돌아갑니다.
    public void ReturnToQuestList()
    {
        if (!_isOpen || _currentPanel != _questReviewPanel || _questPanel == null) return;
        int version = BeginNavigation();
        CloseAllPanelsImmediate();
        HideNavigationScreens();
        ActivatePanel(_questPanel, version, false);
    }

    // 활성화 중 다른 화면으로 이동했다면 오래된 패널 갱신을 실행하지 않습니다.
    private void ActivatePanel(WatchPanelBase panel, int version, bool animated)
    {
        if (!IsCurrentNavigation(version) || panel == null) return;
        _currentPanel = panel;
        panel.OnOpen();
        var rt = panel.GetComponent<RectTransform>();
        if (animated) _animator.PlayOpen(rt); else _animator.ShowImmediate(rt);
        if (IsCurrentNavigation(version) && _currentPanel == panel) panel.RefreshData();
    }

    // 상세의 뒤로 가기는 목록으로, 일반 앱 패널의 뒤로 가기는 앱 목록으로 연결합니다.
    public void CloseCurrentPanel()
    {
        if (!_isOpen || _currentPanel == null) return;
        if (_currentPanel == _questReviewPanel) { ReturnToQuestList(); return; }
        int version = BeginNavigation();
        var closing = _currentPanel;
        _currentPanel = null;
        closing.OnClose();
        _animator.PlayClose(closing.GetComponent<RectTransform>(), () =>
        {
            if (IsCurrentNavigation(version) && _appGridScreen != null)
                _animator.ShowImmediate(_appGridScreen.GetComponent<RectTransform>());
        });
    }

    // 새 이동을 시작할 때 이 시계의 연출과 이전 콜백 세대를 취소합니다.
    private int BeginNavigation()
    {
        navigationVersion++;
        _animator.CancelAll();
        if (_flashImage != null) _flashImage.gameObject.SetActive(false);
        return navigationVersion;
    }

    // 닫힌 시계 또는 더 최신 이동 요청 뒤에 도착한 콜백을 차단합니다.
    private bool IsCurrentNavigation(int version) => _isOpen && version == navigationVersion;

    // 앱 패널 뒤로 홈이나 앱 목록이 겹쳐 보이지 않게 합니다.
    private void HideNavigationScreens()
    {
        if (_homeScreen != null) _homeScreen.SetActive(false);
        if (_appGridScreen != null) _appGridScreen.SetActive(false);
    }

    // 모든 패널의 선택·구독 수명 주기를 종료하고 현재 패널 참조를 해제합니다.
    private void CloseAllPanelsImmediate()
    {
        _currentPanel = null;
        if (_panels == null) return;
        foreach (var panel in _panels)
        {
            if (panel == null) continue;
            panel.OnClose();
            panel.gameObject.SetActive(false);
        }
    }
}
