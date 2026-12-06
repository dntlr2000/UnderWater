using System.Collections.Generic;
using UnityEngine;
using DG.Tweening;

public class WatchUIAnimator : MonoBehaviour
{
    [SerializeField] private float _openDuration = 0.35f;
    [SerializeField] private float _closeDuration = 0.25f;
    [SerializeField] private Ease _openEase = Ease.OutBack;
    [SerializeField] private Ease _closeEase = Ease.InCubic;
    private readonly Dictionary<RectTransform, Sequence> transitions = new();

    // 이 시계가 시작한 전환만 취소하여 다른 UI의 트윈에는 영향을 주지 않습니다.
    public void CancelAll()
    {
        foreach (var sequence in transitions.Values) sequence?.Kill(false);
        transitions.Clear();
    }

    // 비활성화 후 남은 완료 콜백이 화면을 다시 열지 않도록 정리합니다.
    private void OnDisable() => CancelAll();

    // 같은 대상의 이전 애니메이션과 콜백을 완료 처리 없이 취소합니다.
    private void Cancel(RectTransform target)
    {
        if (!transitions.TryGetValue(target, out var previous)) return;
        previous?.Kill(false);
        transitions.Remove(target);
    }

    // 완료된 전환만 등록에서 제거하고 후속 화면 처리를 실행합니다.
    private void Complete(RectTransform target, Sequence sequence, System.Action onComplete)
    {
        if (!transitions.TryGetValue(target, out var current) || current != sequence) return;
        transitions.Remove(target);
        onComplete?.Invoke();
    }

    // 목록과 상세 사이를 즉시 전환할 때 중간 크기·투명도가 남지 않게 합니다.
    public void ShowImmediate(RectTransform target)
    {
        if (target == null) return;
        Cancel(target);
        target.localScale = Vector3.one;
        GetOrAddCanvasGroup(target).alpha = 1f;
        target.gameObject.SetActive(true);
    }

    // 기존 크기·페이드 연출을 대상당 하나만 실행하여 패널을 엽니다.
    public void PlayOpen(RectTransform target, System.Action onComplete = null)
    {
        if (target == null) return;
        Cancel(target);
        target.gameObject.SetActive(true);
        target.localScale = Vector3.one * 0.5f;
        var cg = GetOrAddCanvasGroup(target);
        cg.alpha = 0f;
        var seq = DOTween.Sequence();
        transitions[target] = seq;
        seq.Join(target.DOScale(Vector3.one, _openDuration).SetEase(_openEase));
        seq.Join(cg.DOFade(1f, _openDuration * 0.6f));
        seq.OnComplete(() => Complete(target, seq, onComplete));
    }

    // 최신 닫기 전환이 끝난 경우에만 패널을 숨기고 다음 화면으로 이동합니다.
    public void PlayClose(RectTransform target, System.Action onComplete = null)
    {
        if (target == null) return;
        Cancel(target);
        var cg = GetOrAddCanvasGroup(target);
        var seq = DOTween.Sequence();
        transitions[target] = seq;
        seq.Join(target.DOScale(Vector3.one * 0.5f, _closeDuration).SetEase(_closeEase));
        seq.Join(cg.DOFade(0f, _closeDuration));
        seq.OnComplete(() => Complete(target, seq, () =>
        {
            if (target != null) target.gameObject.SetActive(false);
            onComplete?.Invoke();
        }));
    }

    // 앱 진입 플래시를 추적하여 도중에 닫거나 이동하면 후속 콜백도 취소합니다.
    public void PlayFlash(UnityEngine.UI.Image flashImage, Color color, System.Action onComplete = null)
    {
        if (flashImage == null) return;
        var target = flashImage.rectTransform;
        Cancel(target);
        flashImage.color = new Color(color.r, color.g, color.b, 0f);
        flashImage.gameObject.SetActive(true);
        var seq = DOTween.Sequence();
        transitions[target] = seq;
        seq.Append(flashImage.DOFade(0.7f, 0.08f));
        seq.Append(flashImage.DOFade(0f, 0.2f));
        seq.OnComplete(() => Complete(target, seq, () =>
        {
            if (flashImage != null) flashImage.gameObject.SetActive(false);
            onComplete?.Invoke();
        }));
    }

    // 시계 연출에 필요한 투명도 컴포넌트를 재사용하거나 생성합니다.
    private CanvasGroup GetOrAddCanvasGroup(RectTransform target)
    {
        var cg = target.GetComponent<CanvasGroup>();
        if (cg == null) cg = target.gameObject.AddComponent<CanvasGroup>();
        return cg;
    }
}
