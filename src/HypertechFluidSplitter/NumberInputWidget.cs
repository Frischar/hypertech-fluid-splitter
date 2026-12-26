using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    // 标签页的页面容器：子控件按绝对坐标摆放，尺寸固定；没显示的页面高度算 0，窗口只贴合当前页。
    internal sealed class FixedPage : PixelElement, MachineryWidget
    {
        private readonly int fixedWidth;
        private readonly int fixedHeight;

        public bool canResize => false;
        public int widthPixels => fixedWidth;
        public int heightPixels => handler.gameObject.activeSelf ? fixedHeight : 0;
        public TreeNodeRender handler { get; private set; }
        public RectTransform rectTransform => handler.rectTransform;
        public TreeNodeRender inner { get; private set; }
        public bool fillWidth => false;

        public FixedPage(int width, int height)
        {
            fixedWidth = width;
            fixedHeight = height;
            handler = TreeNodeRender.Instantiate(this, "HfsFixedPage");
            inner = TreeNodeRender.Instantiate().SetParent(handler);
            inner.image.enabled = false;
            inner.image.raycastTarget = false;
            Validate();
        }

        public FixedPage Add(PixelElement element, int x, int y)
        {
            element.SetRenderingParent(this);
            element.handler.rectTransform.anchoredPosition = new Vector2(x, -y);
            return this;
        }

        public void Validate() => MachineryStyle.Place(inner, 0, 0, fixedWidth, fixedHeight);
        public void ResizePixels(int width, int height) { }
        public bool Attach(PixelElement element) => false;
        public bool Detach(PixelElement element) => false;
        public int WidthPixelsClamp(int width) => fixedWidth;
        public int HeightPixelsClamp(int height) => fixedHeight;
        public int XClamp(int x) => 0;
        public int YClamp(int y) => 0;
    }

    // 数字输入框。无法识别的内容算取消。兼容中文输入法：全角数字、句号会自动转成半角。
    internal sealed class NumberInputWidget : InputWidget
    {
        public NumberInputWidget(
            int width, int height, int fontSize, string suffix, int suffixWidth,
            Action onBegin, Action<double> onLive, Action<double> onCommit, Action onCancel)
            : base(width, height, fontSize, suffix, suffixWidth, 12, FilterChar, onBegin,
                onLive: t => { if (TryParse(t, out double v)) onLive?.Invoke(v); },
                onCommit: t =>
                {
                    if (TryParse(t, out double v)) onCommit?.Invoke(v);
                    else onCancel?.Invoke();
                },
                onCancel: onCancel)
        {
        }

        private static char FilterChar(string text, int pos, char c)
        {
            if (c >= '０' && c <= '９') c = (char)(c - '０' + '0');
            if (c == '。' || c == '．' || c == '，' || c == ',' || c == '、') c = '.';
            if (c >= '0' && c <= '9') return c;
            if (c == '.' && (text == null || text.IndexOf('.') < 0)) return c;
            return '\0';
        }

        private static bool TryParse(string text, out double value) =>
            double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value >= 0.0 && !double.IsInfinity(value) && !double.IsNaN(value);
    }

    // 单行输入框。输入过程中实时回调；回车或点别处算确认；内容没变算取消。
    internal class InputWidget : PixelElement, MachineryWidget
    {
        private const int INSET = 2;
        private const int PAD = 4;

        private static readonly Color CavityNormal = MachineryStyle.Hex("201e24");
        private static readonly Color CavityFocus = MachineryStyle.Hex("3a3744");

        private readonly int fixedWidth;
        private readonly int fixedHeight;
        private readonly int suffixWidth;
        private readonly TreeNodeRender frame;
        private readonly TreeNodeRender cavity;
        private readonly TreeNodeRender viewport;
        private readonly TreeNodeRender textNode;
        private readonly TreeNodeRender suffixNode;
        private readonly TMP_InputField input;

        private readonly Action onBegin;
        private readonly Action<string> onLive;
        private readonly Action<string> onCommit;
        private readonly Action onCancel;

        private string textAtFocus = "";
        private bool editing;

        public bool canResize => false;
        public int widthPixels => fixedWidth;
        public int heightPixels => fixedHeight;
        public TreeNodeRender handler { get; private set; }
        public RectTransform rectTransform => handler.rectTransform;
        public TreeNodeRender inner => handler;
        public bool fillWidth => false;

        public InputWidget(
            int width, int height, int fontSize, string suffix, int suffixWidth,
            int maxLength, TMP_InputField.OnValidateInput filter,
            Action onBegin, Action<string> onLive, Action<string> onCommit, Action onCancel)
        {
            fixedWidth = width;
            fixedHeight = height;
            this.suffixWidth = suffixWidth;
            this.onBegin = onBegin;
            this.onLive = onLive;
            this.onCommit = onCommit;
            this.onCancel = onCancel;

            handler = TreeNodeRender.Instantiate(this, "HfsInput");

            frame = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetSliced(frame, MachineryStyle.BevelFrame);
            frame.image.raycastTarget = false;

            cavity = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetFlat(cavity, CavityNormal);
            cavity.image.raycastTarget = true;

            viewport = TreeNodeRender.Instantiate().SetParent(cavity);
            viewport.image.enabled = false;
            viewport.image.raycastTarget = false;
            if (viewport.mask != null) viewport.mask.enabled = true;
            else viewport.gameObject.AddComponent<RectMask2D>();
            // 光标铺满打字区，会把点击截走；让这一层不接鼠标，点在字上也能进输入框
            viewport.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;

            textNode = TreeNodeRender.InstantiateText().SetParent(viewport);
            MachineryStyle.InitText(textNode, fontSize, MachineryStyle.VALUE_TEXT, HorizontalAlignmentOptions.Left, uppercase: false);
            textNode.text.richText = false;

            suffixNode = TreeNodeRender.InstantiateText().SetParent(cavity);
            MachineryStyle.InitText(suffixNode, Math.Max(6, fontSize - 3), MachineryStyle.BODY_TEXT, HorizontalAlignmentOptions.Right, uppercase: false);
            suffixNode.text.text = suffix ?? "";

            Validate();

            // 先停用再挂组件，等文字组件接好后再启用，避免输入框在半成品状态下初始化
            cavity.gameObject.SetActive(false);
            input = cavity.gameObject.AddComponent<TMP_InputField>();
            input.targetGraphic = cavity.image;
            input.textViewport = viewport.rectTransform;
            input.textComponent = textNode.text;
            input.fontAsset = textNode.text.font;
            input.pointSize = fontSize;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterLimit = maxLength;
            input.richText = false;
            input.customCaretColor = true;
            input.caretColor = MachineryStyle.TAB_TEXT_HOVER;
            input.selectionColor = new Color(0.40f, 0.67f, 0.65f, 0.45f);
            input.transition = Selectable.Transition.None;
            Navigation nav = input.navigation;
            nav.mode = Navigation.Mode.None;
            input.navigation = nav;
            input.onValidateInput = filter;
            input.onSelect.AddListener(_ => Begin());
            input.onValueChanged.AddListener(Live);
            input.onEndEdit.AddListener(End);
            cavity.gameObject.SetActive(true);
        }

        // 没填内容时显示的灰字
        public InputWidget SetPlaceholder(string text)
        {
            TreeNodeRender node = TreeNodeRender.InstantiateText().SetParent(viewport);
            MachineryStyle.InitText(node, (int)input.pointSize, MachineryStyle.Hex("79746e"), HorizontalAlignmentOptions.Left, uppercase: false);
            node.text.text = text ?? "";
            node.text.raycastTarget = false;
            MachineryStyle.Place(node, 0, 0, fixedWidth - INSET * 2 - PAD * 2 - suffixWidth, fixedHeight - INSET * 2);
            input.placeholder = node.text;
            node.text.enabled = string.IsNullOrEmpty(input.text);
            return this;
        }

        public void Focus()
        {
            input.Select();
            input.ActivateInputField();
        }

        private void Begin()
        {
            if (editing) return;
            editing = true;
            textAtFocus = input.text ?? "";
            cavity.image.color = CavityFocus;
            handler.FindParentWindow()?.ToFront();
            onBegin?.Invoke();
        }

        private void Live(string text)
        {
            if (editing) onLive?.Invoke(text);
        }

        private void End(string text)
        {
            if (!editing) return;
            editing = false;
            cavity.image.color = CavityNormal;
            if (!string.Equals(text, textAtFocus, StringComparison.Ordinal))
                onCommit?.Invoke(text);
            else
                onCancel?.Invoke();
        }

        // 正在输入时不改写内容，免得抢走玩家正在打的字
        public void Set(string text, Color color)
        {
            if (textNode.text.color != color) textNode.text.color = color;
            if (editing) return;
            string val = text ?? "";
            if (!string.Equals(input.text, val, StringComparison.Ordinal)) input.SetTextWithoutNotify(val);
        }

        public void SetVisible(bool visible)
        {
            if (handler.gameObject.activeSelf != visible) handler.gameObject.SetActive(visible);
        }

        public void Validate()
        {
            int cw = fixedWidth - INSET * 2;
            int ch = fixedHeight - INSET * 2;
            int vw = cw - PAD * 2 - suffixWidth;
            MachineryStyle.Place(frame, 0, 0, fixedWidth, fixedHeight);
            MachineryStyle.Place(cavity, INSET, INSET, cw, ch);
            MachineryStyle.Place(viewport, PAD, 0, vw, ch);
            // 输入框会左右平移文字来跟随光标，装好以后就不再重设它的位置
            if (input == null) MachineryStyle.Place(textNode, 0, 0, vw, ch);
            MachineryStyle.Place(suffixNode, cw - PAD - suffixWidth, 0, suffixWidth, ch);
        }

        public void ResizePixels(int width, int height) { }
        public bool Attach(PixelElement element) => false;
        public bool Detach(PixelElement element) => false;
        public int WidthPixelsClamp(int width) => fixedWidth;
        public int HeightPixelsClamp(int height) => fixedHeight;
        public int XClamp(int x) => 0;
        public int YClamp(int y) => 0;
    }
}
