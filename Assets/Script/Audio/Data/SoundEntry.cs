using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

[Serializable]
public sealed class SoundEntry
{
    public static class Col
    {
        public const string Id = "id";
        public const string Category = "category";
        public const string Clips = "clips";
        public const string Volume = "volume";
        public const string PitchMin = "pitchMin";
        public const string PitchMax = "pitchMax";
        public const string Loop = "loop";
        public const string Spatial = "spatial";
        public const string MinDist = "minDist";
        public const string MaxDist = "maxDist";
        public const string Cooldown = "cooldown";
        public const string Priority = "priority";
        public const string FadeIn = "fadeIn";
        public const string FadeOut = "fadeOut";
        public const string Preload = "preload";
    }

    const float DefaultMinDistance = 1f;
    const float DefaultMaxDistance = 25f;
    const float MinPositive = 0.01f;

    static readonly char[] ClipSeparator = { '|' };

    public string Id;
    public int Hash;
    public SoundCategory Category;
    public string[] ClipPaths;
    public float Volume = 1f;
    public float PitchMin = 1f;
    public float PitchMax = 1f;
    public bool Loop;
    public bool Spatial;
    public float MinDistance = 1f;
    public float MaxDistance = 25f;
    public float Cooldown;
    public int Priority;
    public float FadeIn;
    public float FadeOut;
    public string PreloadGroup;

    public static bool TryParse(Dictionary<string, string> row, out SoundEntry entry)
    {
        entry = null;
        if (row == null) return false;

        var id = TSVParser.Get(row, Col.Id);
        if (string.IsNullOrEmpty(id)) return false;

        if (!Enum.TryParse(TSVParser.Get(row, Col.Category), true, out SoundCategory category) ||
            !Enum.IsDefined(typeof(SoundCategory), category)) return false;

        var clips = ReadClips(TSVParser.Get(row, Col.Clips));
        if (clips.Length == 0) return false;

        var pitchMin = Mathf.Max(MinPositive, ReadFloat(row, Col.PitchMin, 1f));
        var pitchMax = Mathf.Max(pitchMin, ReadFloat(row, Col.PitchMax, 1f));
        var minDist = Mathf.Max(MinPositive, ReadFloat(row, Col.MinDist, DefaultMinDistance));
        var maxDist = Mathf.Max(minDist, ReadFloat(row, Col.MaxDist, DefaultMaxDistance));

        entry = new SoundEntry
        {
            Id = id,
            Hash = Animator.StringToHash(id),
            Category = category,
            ClipPaths = clips,
            Volume = Mathf.Clamp01(ReadFloat(row, Col.Volume, 1f)),
            PitchMin = pitchMin,
            PitchMax = pitchMax,
            Loop = TSVParser.GetBool(row, Col.Loop),
            Spatial = TSVParser.GetBool(row, Col.Spatial),
            MinDistance = minDist,
            MaxDistance = maxDist,
            Cooldown = Mathf.Max(0f, ReadFloat(row, Col.Cooldown, 0f)),
            Priority = TSVParser.GetInt(row, Col.Priority),
            FadeIn = Mathf.Max(0f, ReadFloat(row, Col.FadeIn, 0f)),
            FadeOut = Mathf.Max(0f, ReadFloat(row, Col.FadeOut, 0f)),
            PreloadGroup = TSVParser.Get(row, Col.Preload)
        };
        return true;
    }

    static string[] ReadClips(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return Array.Empty<string>();

        var parts = raw.Split(ClipSeparator, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var path = part.Trim();
            if (path.Length > 0) result.Add(path);
        }
        return result.ToArray();
    }

    static float ReadFloat(Dictionary<string, string> row, string key, float fallback) =>
        float.TryParse(TSVParser.Get(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}