using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class RoomEntry : MonoBehaviour
{
    private const string HighlightName = "Highlight";

    [SerializeField] private Button _button;
    [SerializeField] private TMP_Text _nameText;
    [SerializeField] private TMP_Text _createdAtText;
    [SerializeField] private TMP_Text _countText;
    [SerializeField] private Image _lockIcon;
    [SerializeField] private GameObject _highlight;

    public Button Button
    {
        get
        {
            if (_button == null) _button = GetComponent<Button>();
            return _button;
        }
    }

    public void SetEmpty()
    {
        gameObject.SetActive(false);
    }

    public void SetData(string roomName, string createdAt, int current, int max, bool hasPassword)
    {
        gameObject.SetActive(true);

        if (_nameText != null) _nameText.text = roomName;
        if (_createdAtText != null) _createdAtText.text = createdAt;
        if (_countText != null) _countText.text = $"{current} / {max}";
        if (_lockIcon != null) _lockIcon.enabled = hasPassword;
    }

    public void SetSelected(bool selected)
    {
        GameObject highlight = ResolveHighlight();
        if (highlight != null) highlight.SetActive(selected);

    }

    private GameObject ResolveHighlight()
    {
        if (_highlight != null) return _highlight;

        Transform found = transform.Find(HighlightName);
        if (found != null) _highlight = found.gameObject;
        return _highlight;
    }
}