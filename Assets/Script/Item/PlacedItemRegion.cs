using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// 편집 시 확정한 배치 목록만 사용하며 런타임 드롭은 등록하지 않습니다.
[DisallowMultipleComponent]
public sealed class PlacedItemRegion : MonoBehaviour
{
    [Serializable]
    public sealed class Placement
    {
        public FieldItem item;
        public string placementId;
        public string editorOwner;
    }

    [SerializeField] private string regionId;
    [SerializeField] private string editorOwner;
    [SerializeField] private List<Placement> placements = new();
    public string RegionId => regionId;
    public IReadOnlyList<Placement> Placements => placements;

    // 씬의 비활성 구역도 포함하여 중복을 먼저 검사하고 모든 배치를 수령 보류 상태로 묶습니다.
    public static void RegisterScenePlacements()
    {
        var regions = FindObjectsByType<PlacedItemRegion>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(r => r.gameObject.scene.isLoaded).ToArray();
        var regionCounts = regions.GroupBy(r => r.regionId ?? "").ToDictionary(g => g.Key, g => g.Count());
        var references = regions.SelectMany(r => r.placements).Where(p => p.item != null)
            .GroupBy(p => p.item).ToDictionary(g => g.Key, g => g.Count());
        foreach (var region in regions)
        {
            var ids = region.placements.GroupBy(p => p.placementId ?? "").ToDictionary(g => g.Key, g => g.Count());
            foreach (var entry in region.placements)
            {
                if (entry.item == null) continue;
                bool valid = Guid.TryParseExact(region.regionId, "N", out _) &&
                    Guid.TryParseExact(entry.placementId, "N", out _) && regionCounts[region.regionId] == 1 &&
                    ids[entry.placementId] == 1 && references[entry.item] == 1 &&
                    entry.item.GetComponentInParent<PlacedItemRegion>(true) == region;
                entry.item.BindScenePlacement($"placed/{region.regionId}/{entry.placementId}", valid);
            }
        }
    }

    // 지급 공유 상태가 준비되면 각 FieldItem이 기존 완료 기록을 조회하여 표시 여부를 결정합니다.
    public static void ApplySavedStates()
    {
        foreach (var region in FindObjectsByType<PlacedItemRegion>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (region.gameObject.scene.isLoaded)
                foreach (var entry in region.placements)
                    if (entry.item != null) entry.item.ApplySavedPlacementState();
    }
}
