
using UnityEngine;

[DisallowMultipleComponent]
public class CutoutResizeHandle : MonoBehaviour
{
    [Header("Visual Feedback")]
    [SerializeField]
    private Color normalColor =
        new Color(0.33f, 0.91f, 0.71f, 1f);

    [SerializeField] private Color hoverColor = Color.white;

    private Renderer handleRenderer;
    private MaterialPropertyBlock propertyBlock;

    public int CornerIndex { get; private set; }

    private void Awake()
    {
        handleRenderer = GetComponent<Renderer>();
        propertyBlock = new MaterialPropertyBlock();

        SetHover(false);
    }

    public void Initialize(int cornerIndex)
    {
        CornerIndex = cornerIndex;
        SetHover(false);
    }

    public void SetHover(bool isHovered)
    {
        if (handleRenderer == null)
            return;

        Color targetColor =
            isHovered ? hoverColor : normalColor;

        handleRenderer.GetPropertyBlock(propertyBlock);

        propertyBlock.SetColor("_BaseColor", targetColor);

        handleRenderer.SetPropertyBlock(propertyBlock);
    }
}
