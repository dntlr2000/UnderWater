using UnityEngine;

public class SoundCatalogSmokeTest : MonoBehaviour
{
    void Start()
    {
        var catalog = SoundCatalog.Load();
        var clips = new ClipLibrary();

        foreach (var id in new[] { "ui.button.click", "player.swim.stroke", "bgm.lobby" })
        {
            if (!catalog.TryGet(id, out var e)) { Debug.LogWarning($"{id} 없음"); continue; }
            var clip = clips.Pick(e);
            Debug.Log($"확인: {e.Id} / {e.Category} / 클립 {(clip != null ? clip.name : "없음")}");
        }

        Invoke(nameof(RunPlayTest), 1f);
    }

    void RunPlayTest()
    {
        var manager = AudioManager.Instance;
        if (manager == null)
        {
            Debug.LogError("AudioManager가 씬에 없습니다.");
            return;
        }

        manager.Play("ui.button.click");

        int played = 0;
        for (int i = 0; i < 10; i++)
            if (manager.Play("player.swim.stroke").IsValid) played++;

        Debug.Log($"stroke 10회 호출 중 재생 {played}회 (쿨다운 0.4초 기준 1회가 정상)");
    }
}