using System.Collections;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

[RequireComponent(typeof(BoxCollider))]
public class VRMenuButton : MonoBehaviour
{
    [Header("Visual Feedback")]
    [SerializeField] private Image targetImage;
    [SerializeField] private Color normalColor = new Color(0.18f, 0.22f, 0.28f, 0.95f);
    [SerializeField] private Color hoverColor = new Color(0.28f, 0.55f, 0.95f, 1f);
    [SerializeField] private float hoverScale = 1.07f;

    [Header("Click Action")]
    public UnityEvent onClick;

    private Vector3 initialScale;
    private bool isHovered;

    private void Awake()
    {
        initialScale = transform.localScale;
        if (targetImage == null)
            targetImage = GetComponent<Image>();

        ApplyVisual();
    }

    private IEnumerator Start()
    {
        // یک فریم صبر می‌کنیم تا Layout Group چیدمان نوار را نهایی کند
        yield return null;
        FitColliderToRect();
    }

    public void FitColliderToRect()
    {
        RectTransform rt = GetComponent<RectTransform>();
        BoxCollider col = GetComponent<BoxCollider>();
        if (rt != null && col != null)
        {
            col.size = new Vector3(rt.rect.width, rt.rect.height, 4f);
            col.center = Vector3.zero;
        }
    }

    public void SetBaseColor(Color color)
    {
        normalColor = color;
        ApplyVisual();
    }

    public void SetHover(bool hovered)
    {
        if (isHovered == hovered) return;
        isHovered = hovered;
        ApplyVisual();
    }

    public void Click()
    {
        onClick?.Invoke();
    }

    private void ApplyVisual()
    {
        if (targetImage != null)
            targetImage.color = isHovered ? hoverColor : normalColor;

        transform.localScale = isHovered ? initialScale * hoverScale : initialScale;
    }
}