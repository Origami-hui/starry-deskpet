using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// 复用历史对话面板的 hover 提示：把设置项下方的小字挪到控件的鼠标悬停提示里。
/// 只负责报告进入/离开，实际的原生 tooltip 由 <see cref="PetTooltip"/> 统一管理。
/// </summary>
public class PetHintHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    [TextArea] public string text;

    public void Bind(string hint)
    {
        text = hint;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!string.IsNullOrEmpty(text))
            PetTooltip.Show(text, transform as RectTransform);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        PetTooltip.Hide();
    }

    void OnDisable()
    {
        PetTooltip.Hide();
    }
}
