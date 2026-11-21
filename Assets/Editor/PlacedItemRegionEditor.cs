using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

// ID의 원본 소유자를 편집용 GlobalObjectId로 식별하고 런타임에는 문자열 ID만 전달합니다.
[InitializeOnLoad]
public static class PlacedItemRegionAuthoring
{
    private static bool queued;
    private static bool syncing;

    // 계층·프리팹·Undo 변경을 한 번의 지연 갱신으로 합치며 Play 중에는 편집하지 않습니다.
    static PlacedItemRegionAuthoring()
    {
        EditorApplication.hierarchyChanged += Queue;
        Undo.undoRedoPerformed += Queue;
        EditorSceneManager.sceneOpened += (_, __) => Queue();
        EditorSceneManager.sceneSaved += _ => Queue();
        PrefabStage.prefabStageOpened += _ => Queue();
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        Queue();
    }

    // 중복 예약을 합쳐 이름·위치 변경 중 반복적으로 자산을 저장하지 않습니다.
    private static void Queue()
    {
        if (queued || syncing || EditorApplication.isPlayingOrWillChangePlaymode) return;
        queued = true;
        EditorApplication.delayCall += () => { queued = false; SynchronizeLoadedRegions(); };
    }

    // 저장된 씬/프리팹의 편집 식별자만 반환하여 임시 InstanceID가 파일에 남지 않게 합니다.
    private static string Owner(UnityEngine.Object value)
    {
        var id = GlobalObjectId.GetGlobalObjectIdSlow(value);
        return id.assetGUID.ToString() == new string('0', 32) || id.targetObjectId == 0 ? "" : id.ToString();
    }

    // 씬 원본이 삭제되어도 대응 프리팹의 구역 ID로 복제를 확인하며 원본 자산의 ID는 보존합니다.
    private static bool IsKnownCopy(PlacedItemRegion region, string recordedOwner, PlacedItemRegion[] regions)
    {
        if (string.IsNullOrEmpty(recordedOwner)) return false;
        if (regions.Any(r => r != region && Owner(r) == recordedOwner)) return true;
        var source = PrefabUtility.GetCorrespondingObjectFromSource(region);
        return source != null && (Owner(source) == recordedOwner || source.RegionId == region.RegionId);
    }

    // 활성/비활성 자식 모두 등록하고 중첩 구역은 그 구역의 목록으로만 관리합니다.
    public static void SynchronizeLoadedRegions()
    {
        if (syncing || EditorApplication.isPlaying) return;
        syncing = true;
        try
        {
            var regions = Resources.FindObjectsOfTypeAll<PlacedItemRegion>()
                .Where(r => !EditorUtility.IsPersistent(r) && r.gameObject.scene.isLoaded).ToArray();
            foreach (var region in regions)
            {
                string owner = Owner(region);
                if (string.IsNullOrEmpty(owner)) continue; // 새 씬은 첫 저장 후 ID를 확정합니다.
                var so = new SerializedObject(region);
                var id = so.FindProperty("regionId");
                var recorded = so.FindProperty("editorOwner");
                bool duplicate = regions.Count(r => r.RegionId == region.RegionId) > 1;
                if (string.IsNullOrEmpty(id.stringValue) ||
                    (recorded.stringValue != owner && IsKnownCopy(region, recorded.stringValue, regions)))
                    id.stringValue = Guid.NewGuid().ToString("N");
                // 소유자를 판별하지 못한 중복은 원래 정보를 남겨 Inspector/사전 검사에서 차단합니다.
                if (!duplicate || recorded.stringValue == owner || id.stringValue != region.RegionId)
                    recorded.stringValue = owner;

                var children = region.GetComponentsInChildren<FieldItem>(true)
                    .Where(f => f.GetComponentInParent<PlacedItemRegion>(true) == region).ToArray();
                var old = region.Placements.Where(p => p.item != null).ToArray();
                var entries = so.FindProperty("placements");
                entries.arraySize = children.Length;
                for (int i = 0; i < children.Length; i++)
                {
                    var item = children[i];
                    var previous = old.FirstOrDefault(p => p.item == item);
                    string placementId = previous?.placementId;
                    if (string.IsNullOrEmpty(placementId)) placementId = Guid.NewGuid().ToString("N");
                    var entry = entries.GetArrayElementAtIndex(i);
                    entry.FindPropertyRelative("item").objectReferenceValue = item;
                    entry.FindPropertyRelative("placementId").stringValue = placementId;
                    entry.FindPropertyRelative("editorOwner").stringValue = previous?.editorOwner == Owner(item) ||
                        old.Count(p => p.placementId == placementId) <= 1 ? Owner(item) : previous?.editorOwner;
                    SetMarker(item, true);
                }
                foreach (var removed in old.Where(p => !children.Contains(p.item)))
                    if (removed.item.GetComponentInParent<PlacedItemRegion>(true) == null) SetMarker(removed.item, false);
                if (so.ApplyModifiedPropertiesWithoutUndo())
                {
                    EditorUtility.SetDirty(region);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(region);
                    EditorSceneManager.MarkSceneDirty(region.gameObject.scene);
                }
            }
            // 구역 컴포넌트 제거 후 남은 배치 표식도 정리합니다.
            foreach (var item in Resources.FindObjectsOfTypeAll<FieldItem>().Where(f => !EditorUtility.IsPersistent(f) &&
                f.gameObject.scene.isLoaded && f.IsScenePlaced && f.GetComponentInParent<PlacedItemRegion>(true) == null))
                SetMarker(item, false);
        }
        finally { syncing = false; }
    }

    // 프리팹 원본에는 손대지 않고 해당 씬 인스턴스의 배치 표식을 갱신합니다.
    private static void SetMarker(FieldItem item, bool value)
    {
        var so = new SerializedObject(item);
        so.FindProperty("scenePlaced").boolValue = value;
        if (!so.ApplyModifiedPropertiesWithoutUndo()) return;
        EditorUtility.SetDirty(item);
        PrefabUtility.RecordPrefabInstancePropertyModifications(item);
        EditorSceneManager.MarkSceneDirty(item.gameObject.scene);
    }

    // Inspector와 Play/빌드가 동일한 누락·중복·Photon 설정 오류를 표시합니다.
    public static List<string> Validate(IEnumerable<PlacedItemRegion> source)
    {
        var regions = source.ToArray();
        var errors = new List<string>();
        var ids = new HashSet<string>();
        var items = new HashSet<FieldItem>();
        var views = new HashSet<int>();
        var itemIds = new HashSet<int>(AssetDatabase.FindAssets("t:ItemData", new[] { "Assets/Resources/Data/ItemData" })
            .Select(g => AssetDatabase.LoadAssetAtPath<ItemData>(AssetDatabase.GUIDToAssetPath(g)))
            .Where(data => data != null).Select(data => data.itemId));
        foreach (var region in regions)
        {
            if (!Guid.TryParseExact(region.RegionId, "N", out _) || !ids.Add(region.RegionId))
                errors.Add($"{region.name}: 구역 ID 누락/중복. 씬 저장 및 원본 확인이 필요합니다.");
            var localIds = new HashSet<string>();
            var expected = region.GetComponentsInChildren<FieldItem>(true)
                .Where(f => f.GetComponentInParent<PlacedItemRegion>(true) == region).ToArray();
            if (expected.Length != region.Placements.Count || expected.Any(f => !region.Placements.Any(p => p.item == f)))
                errors.Add($"{region.name}: 자식 아이템과 등록 목록이 다릅니다.");
            foreach (var entry in region.Placements)
            {
                var item = entry.item;
                if (item == null || !items.Add(item) || item.GetComponentInParent<PlacedItemRegion>(true) != region ||
                    !Guid.TryParseExact(entry.placementId, "N", out _) || !localIds.Add(entry.placementId))
                { errors.Add($"{region.name}: 아이템 참조 또는 배치 ID 누락/중복 ({entry.placementId})."); continue; }
                var view = item.GetComponent<PhotonView>();
                // 프리팹 편집 단계의 View ID는 0이며 실제 씬에 배치한 인스턴스에서만 고유성을 검사합니다.
                bool prefabStage = PrefabStageUtility.GetPrefabStage(item.gameObject) != null;
                if (!item.IsScenePlaced || !item.usePhoton || view == null ||
                    (!prefabStage && (view.sceneViewId <= 0 || !views.Add(view.sceneViewId))) ||
                    item.amount <= 0 || !itemIds.Contains(item.itemID))
                    errors.Add($"{region.name}/{item.name}: usePhoton, 씬 PhotonView ID, ItemData, 수량을 확인하세요.");
            }
        }
        return errors;
    }

    // 오류가 있는 배치는 Play에 들어가기 전에 차단하여 잘못된 저장 ID로 지급하지 않습니다.
    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.ExitingEditMode) return;
        SynchronizeLoadedRegions();
        var errors = Validate(Resources.FindObjectsOfTypeAll<PlacedItemRegion>()
            .Where(r => !EditorUtility.IsPersistent(r) && r.gameObject.scene.isLoaded));
        if (errors.Count == 0) return;
        EditorApplication.isPlaying = false;
        Debug.LogError("[PlacedItemRegion]\n" + string.Join("\n", errors));
    }
}

[CustomEditor(typeof(PlacedItemRegion))]
public sealed class PlacedItemRegionEditor : Editor
{
    // 목록은 자동 관리되므로 읽기 전용으로 표시하고 오류는 원인을 함께 안내합니다.
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        root.Add(new HelpBox("자식 FieldItem은 비활성 항목까지 자동 등록됩니다. 새 씬은 먼저 저장하세요. 중첩 구역은 별도로 관리합니다.", HelpBoxMessageType.Info));
        var content = new VisualElement();
        root.Add(content);
        Action refresh = () =>
        {
            if (target == null) return;
            var region = (PlacedItemRegion)target;
            content.Clear();
            content.Add(new Label("Region ID: " + region.RegionId));
            content.Add(new Label($"등록 개수: {region.Placements.Count}"));
            foreach (var entry in region.Placements)
            {
                var field = new UnityEditor.UIElements.ObjectField { objectType = typeof(FieldItem), value = entry.item };
                field.SetEnabled(false);
                content.Add(field);
                content.Add(new Label("Placement ID: " + entry.placementId));
            }
            var errors = PlacedItemRegionAuthoring.Validate(Resources.FindObjectsOfTypeAll<PlacedItemRegion>()
                .Where(r => !EditorUtility.IsPersistent(r) && r.gameObject.scene.isLoaded));
            content.Add(new HelpBox(errors.Count == 0 ? "검사 결과: 정상" : string.Join("\n", errors),
                errors.Count == 0 ? HelpBoxMessageType.Info : HelpBoxMessageType.Error));
        };
        refresh();
        root.schedule.Execute(refresh).Every(1000);
        return root;
    }
}

// 저장 시 자동 목록을 먼저 확정하여 재열기 후에도 동일한 ID를 사용합니다.
public sealed class PlacedItemRegionSaveHook : AssetModificationProcessor
{
    // Unity가 저장할 경로 집합은 유지하며 편집 중인 등록 목록만 갱신합니다.
    private static string[] OnWillSaveAssets(string[] paths)
    {
        if (!EditorApplication.isPlaying) PlacedItemRegionAuthoring.SynchronizeLoadedRegions();
        return paths;
    }
}

public sealed class PlacedItemRegionBuildCheck : IPreprocessBuildWithReport, IProcessSceneWithReport
{
    private static readonly HashSet<string> buildRegions = new();
    public int callbackOrder => 0;

    // 이전 빌드 검사 결과가 다음 빌드로 남지 않도록 초기화합니다.
    public void OnPreprocessBuild(BuildReport report) => buildRegions.Clear();

    // 빌드용 씬에서는 ID를 새로 만들지 않고 저장된 ID와 여러 씬 사이의 충돌만 검사합니다.
    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null) return;
        var regions = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<PlacedItemRegion>(true)).ToArray();
        var errors = PlacedItemRegionAuthoring.Validate(regions);
        foreach (var region in regions)
            if (!buildRegions.Add(region.RegionId)) errors.Add($"{scene.path}: 빌드 씬 간 구역 ID 중복 {region.RegionId}");
        if (errors.Count > 0) throw new BuildFailedException(string.Join("\n", errors));
    }
}
