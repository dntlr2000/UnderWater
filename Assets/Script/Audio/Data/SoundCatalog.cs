using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class SoundCatalog
{
    public const string DefaultResourcePath = "Data/TSV/13_Sound";

    readonly Dictionary<string, SoundEntry> _byId = new Dictionary<string, SoundEntry>();
    readonly Dictionary<int, SoundEntry> _byHash = new Dictionary<int, SoundEntry>();

    public int Count => _byId.Count;
    public IEnumerable<SoundEntry> Entries => _byId.Values;

    public static SoundCatalog Load(string resourcePath = DefaultResourcePath)
    {
        var catalog = new SoundCatalog();
        var asset = TSVParser.LoadTSV(resourcePath);
        if (asset == null) return catalog;

        catalog.AddRows(TSVParser.Parse(asset.text));
        Debug.Log($"[SoundCatalog] 로드 완료 사운드:{catalog.Count}");
        return catalog;
    }

    public bool TryGet(string id, out SoundEntry entry)
    {
        entry = null;
        return !string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out entry);
    }

    public bool TryGetByHash(int hash, out SoundEntry entry) =>
        _byHash.TryGetValue(hash, out entry);

    public IEnumerable<SoundEntry> GetPreloadGroup(string group)
    {
        if (string.IsNullOrEmpty(group)) yield break;

        foreach (var entry in _byId.Values)
            if (string.Equals(entry.PreloadGroup, group, StringComparison.OrdinalIgnoreCase))
                yield return entry;
    }

    void AddRows(List<Dictionary<string, string>> rows)
    {
        if (rows == null || rows.Count == 0)
        {
            Debug.LogWarning("[SoundCatalog] 데이터 행이 없습니다.");
            return;
        }

        if (!HasRequiredColumns(rows[0]))
        {
            Debug.LogError($"[SoundCatalog] 필수 열 누락: {SoundEntry.Col.Id}, {SoundEntry.Col.Category}, {SoundEntry.Col.Clips}");
            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (!SoundEntry.TryParse(rows[i], out var entry))
            {
                Debug.LogWarning($"[SoundCatalog] 잘못된 행 무시: 데이터 {i + 1}번째 (id: '{TSVParser.Get(rows[i], SoundEntry.Col.Id)}')");
                continue;
            }
            Add(entry);
        }
    }

    bool Add(SoundEntry entry)
    {
        if (_byId.ContainsKey(entry.Id))
        {
            Debug.LogError($"[SoundCatalog] 중복 ID 무시: {entry.Id}");
            return false;
        }

        if (_byHash.TryGetValue(entry.Hash, out var other))
        {
            Debug.LogError($"[SoundCatalog] 해시 충돌 무시: {entry.Id} / {other.Id}");
            return false;
        }

        _byId.Add(entry.Id, entry);
        _byHash.Add(entry.Hash, entry);
        return true;
    }

    static bool HasRequiredColumns(Dictionary<string, string> row) =>
        row.ContainsKey(SoundEntry.Col.Id) &&
        row.ContainsKey(SoundEntry.Col.Category) &&
        row.ContainsKey(SoundEntry.Col.Clips);
}