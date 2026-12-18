using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HypertechFluidSplitter
{
    // Fixed-size, zero-reflow text widget.
    // Never calls TMP.ForceMeshUpdate or NotifySizeChanged after construction (eliminates 1 Hz UI lag).
    internal sealed class StaticLabelWidget : PixelElement, MachineryWidget
    {
        private readonly TreeNodeRender textNode;
        private readonly int fixedWidth;
        private readonly int fixedHeight;
        private string lastText = "";
        private Color lastColor;

        public bool canResize => false;
        public int widthPixels => fixedWidth;
        public int heightPixels => fixedHeight;
        public TreeNodeRender handler { get; private set; }
        public RectTransform rectTransform => handler.rectTransform;
        public TreeNodeRender inner => handler;
        public bool fillWidth => false;

        public StaticLabelWidget(
            int width,
            int height,
            int fontSize = 6,
            HorizontalAlignmentOptions alignment = HorizontalAlignmentOptions.Center,
            VerticalAlignmentOptions verticalAlignment = VerticalAlignmentOptions.Middle)
        {
            fixedWidth = Math.Max(8, width);
            fixedHeight = Math.Max(8, height);
            lastColor = MachineryStyle.BODY_TEXT;

            handler = TreeNodeRender.Instantiate(this, "StaticLabelWidget");
            textNode = TreeNodeRender.InstantiateText().SetParent(handler);
            MachineryStyle.InitText(textNode, fontSize, lastColor, alignment, uppercase: false);
            textNode.text.verticalAlignment = verticalAlignment;
            textNode.text.overflowMode = TextOverflowModes.Ellipsis;
            textNode.text.raycastTarget = false;
            Validate();
        }

        public void Set(string text, Color color)
        {
            string val = text ?? "";
            if (!string.Equals(val, lastText, StringComparison.Ordinal))
            {
                lastText = val;
                textNode.text.text = val;
            }
            if (color != lastColor)
            {
                lastColor = color;
                textNode.text.color = color;
            }
        }

        public void Validate()
        {
            MachineryStyle.Place(textNode, 0, 0, fixedWidth, fixedHeight);
        }

        public void ResizePixels(int width, int height) { }
        public bool Attach(PixelElement element) => false;
        public bool Detach(PixelElement element) => false;
        public int WidthPixelsClamp(int width) => fixedWidth;
        public int HeightPixelsClamp(int height) => fixedHeight;
        public int XClamp(int x) => 0;
        public int YClamp(int y) => 0;
    }

    // Minimal pure-color clickable & wheel-scrollable fluid block (no text rendered on block).
    internal sealed class FluidLayerStrip : SelectableElement, MachineryWidget
    {
        private readonly TreeNodeRender plate;
        private readonly TreeNodeRender separator;
        private readonly TankVisualWidget owner;

        private Color baseColor = new Color(0.4f, 0.67f, 0.65f, 1f);
        private bool isBottomLayer;
        private bool isHovered;
        private int boundLayerIndex = -1;
        private string boundLiquidId = "";
        private long boundAmountUl;
        private long boundTotalUl;
        private long boundCapUl;
        private int boundTopY;
        private int boundHeight;

        public bool fillWidth => false;

        public FluidLayerStrip(TankVisualWidget owner)
            : base("FluidLayerStrip")
        {
            this.owner = owner;

            plate = TreeNodeRender.Instantiate().SetParent(base.handler);
            plate.InitEventHandler();
            plate.name = "Node (FluidLayerStrip Plate)";
            plate.eventHandler.mouseScrollFunc.Add(HandleScroll);
            MachineryStyle.SetFlat(plate, baseColor);

            separator = TreeNodeRender.Instantiate().SetParent(base.handler);
            MachineryStyle.SetFlat(separator, MachineryStyle.Hex("18161c"));
            separator.image.raycastTarget = false;

            Hide();
        }

        private bool HandleScroll(PointerEventData ev)
        {
            if (ev == null || Mathf.Approximately(ev.scrollDelta.y, 0f)) return false;
            return owner != null && owner.HandleWheelScroll(ev.scrollDelta.y);
        }

        public void Bind(int layerIndex, string liquidId, long amountUl, long totalStoredUl, long capUl, int width, int topY, int height)
        {
            boundLayerIndex = layerIndex;
            boundLiquidId = liquidId ?? "";
            boundAmountUl = amountUl;
            boundTotalUl = totalStoredUl;
            boundCapUl = capUl;
            boundTopY = topY;
            boundHeight = Math.Max(8, height);
            isBottomLayer = layerIndex == 0;
            isHovered = false;

            baseColor = ParseLiquidColor(liquidId);
            Color sepCol = Color.Lerp(baseColor, MachineryStyle.Hex("16141a"), 0.65f);
            sepCol.a = 1f;
            separator.image.color = sepCol;

            base.widthPixels = Math.Max(8, width);
            base.heightPixels = boundHeight;

            if (base.isHidden) Show();
            plate.image.color = baseColor;
            Validate();
        }

        public void ClearAndHide()
        {
            boundLayerIndex = -1;
            boundLiquidId = "";
            boundAmountUl = 0L;
            isHovered = false;
            if (!base.isHidden) Hide();
        }

        private static Color ParseLiquidColor(string liquidId)
        {
            string hex = "67aaa5";
            if (!string.IsNullOrEmpty(liquidId)
                && Liquid.LiquidDict != null
                && Liquid.LiquidDict.TryGetValue(liquidId, out Liquid l)
                && l != null && !string.IsNullOrWhiteSpace(l.color))
            {
                hex = l.color.Trim().TrimStart('#');
            }
            if (hex.Length == 6 && ColorUtility.TryParseHtmlString("#" + hex, out Color parsed))
            {
                Color.RGBToHSV(parsed, out float h, out float s, out float v);
                if (v < 0.28f) parsed = Color.HSVToRGB(h, s, 0.28f);
                parsed.a = 1f;
                return parsed;
            }
            return new Color(0.40f, 0.67f, 0.65f, 1f);
        }

        public override void Validate()
        {
            if (base.isHidden) return;
            int w = Math.Max(8, base.widthPixels);
            int h = Math.Max(8, base.heightPixels);

            MachineryStyle.Place(plate, 0, 0, w, h);
            bool showSep = !isBottomLayer;
            separator.image.enabled = showSep;
            if (showSep) MachineryStyle.Place(separator, 0, h - 1, w, 1);
        }

        protected override void OnHover()
        {
            isHovered = true;
            Color hi = Color.Lerp(baseColor, Color.white, 0.22f);
            hi.a = 1f;
            plate.image.color = hi;
            owner?.NotifyStripHover(boundLayerIndex, boundLiquidId, boundAmountUl, boundTotalUl, boundTopY, boundHeight);
        }

        protected override void OnDefocus()
        {
            isHovered = false;
            plate.image.color = baseColor;
            owner?.NotifyStripUnhover(boundLayerIndex);
        }

        protected override void OnPress()
        {
            if (!base.isHidden && boundLayerIndex > 0)
                AudioManager.Instance?.Play("interface_click");
        }

        protected override void OnSelect()
        {
            int idx = boundLayerIndex;
            Deselect();
            if (idx > 0) owner?.NotifyStripClick(idx);
        }

        protected override void OnDeselect() { }

        protected override void OnReset()
        {
            isHovered = false;
            plate.image.color = baseColor;
        }

        protected override void OnDisable() { }
        protected override void OnEnable()
        {
            if (!base.isHidden) plate.image.color = isHovered ? Color.Lerp(baseColor, Color.white, 0.22f) : baseColor;
        }

        protected override void OnHide()
        {
            plate.image.enabled = false;
            plate.image.raycastTarget = false;
            separator.image.enabled = false;
        }

        protected override void OnShow()
        {
            plate.image.enabled = true;
            plate.image.raycastTarget = true;
            plate.image.color = baseColor;
            Validate();
        }

        public override bool HasTooltip() => !base.isHidden && boundLayerIndex >= 0 && boundAmountUl > 0L;

        public override RichText GetTooltip()
        {
            if (!HasTooltip()) return null;
            var b = new RichTextBuilder();
            string name = Loc.LiquidName(boundLiquidId);
            string vol = SplitterTank.FormatVolume(boundAmountUl);
            double storedPct = boundTotalUl > 0L ? (boundAmountUl * 100.0 / boundTotalUl) : 0.0;
            double capPct = boundCapUl > 0L ? (boundAmountUl * 100.0 / boundCapUl) : 0.0;

            b.AddLine(
                isBottomLayer ? Loc.T("tank_tip_title_bottom", name) : Loc.T("tank_tip_title_layer", boundLayerIndex + 1, name),
                ignoreEmpty: true,
                isBottomLayer ? RenderHandler.ColorPalette.Yellow : RenderHandler.ColorPalette.LightCyan,
                bold: true);
            b.AddLine(Loc.T("tank_tip_vol", vol, storedPct.ToString("0.0")), ignoreEmpty: true, RenderHandler.ColorPalette.White);
            b.AddLine(Loc.T("tank_tip_cap_share", capPct.ToString("0.##")), ignoreEmpty: true, RenderHandler.ColorPalette.LightGray);
            b.AddLine(
                isBottomLayer ? Loc.T("tank_tip_hint_bottom") : Loc.T("tank_tip_hint_click"),
                ignoreEmpty: true,
                isBottomLayer ? RenderHandler.ColorPalette.LightGreen : RenderHandler.ColorPalette.LightOrange);
            return b.Build();
        }
    }

    // Shared 4-edge 1px highlight frame (avoids creating border GameObjects per strip).
    internal sealed class BorderOverlay
    {
        private readonly TreeNodeRender top;
        private readonly TreeNodeRender bot;
        private readonly TreeNodeRender left;
        private readonly TreeNodeRender right;

        public BorderOverlay(TreeNodeRender parent, Color color)
        {
            top = Make(parent, color);
            bot = Make(parent, color);
            left = Make(parent, color);
            right = Make(parent, color);
        }

        private static TreeNodeRender Make(TreeNodeRender parent, Color color)
        {
            TreeNodeRender n = TreeNodeRender.Instantiate().SetParent(parent);
            MachineryStyle.SetFlat(n, color);
            n.image.raycastTarget = false;
            n.image.enabled = false;
            return n;
        }

        public void ShowAt(int topY, int width, int height)
        {
            int h = Math.Max(4, height);
            top.image.enabled = true;
            bot.image.enabled = true;
            left.image.enabled = true;
            right.image.enabled = true;
            MachineryStyle.Place(top, 0, topY, width, 1);
            MachineryStyle.Place(bot, 0, topY + h - 1, width, 1);
            MachineryStyle.Place(left, 0, topY, 1, h);
            MachineryStyle.Place(right, width - 1, topY, 1, h);
            top.transform.SetAsLastSibling();
            bot.transform.SetAsLastSibling();
            left.transform.SetAsLastSibling();
            right.transform.SetAsLastSibling();
        }

        public void Hide()
        {
            top.image.enabled = false;
            bot.image.enabled = false;
            left.image.enabled = false;
            right.image.enabled = false;
        }
    }

    // Paginated + mouse-wheel scrollable pure-color fluid block tank (max 8 chunky blocks per view).
    // Every visible block is at least 10 px tall with zero text clutter, instant hover readout, and click-to-bottom.
    internal sealed class TankVisualWidget : PixelElement, MachineryWidget
    {
        public const int TANK_WIDTH = 124;
        public const int TANK_HEIGHT = 96;
        private const int INSET = 3;
        private const int INNER_W = TANK_WIDTH - INSET * 2;
        private const int INNER_H = TANK_HEIGHT - INSET * 2;
        public const int PAGE_SIZE = 8;
        private const int MIN_BLOCK_H = 10;

        private readonly TreeNodeRender frame;
        private readonly TreeNodeRender cavity;
        private readonly TreeNodeRender emptyText;
        private readonly BorderOverlay bottomOverlay;
        private readonly BorderOverlay hoverOverlay;
        private readonly List<FluidLayerStrip> strips = new List<FluidLayerStrip>(PAGE_SIZE);
        private readonly Action<int> onLayerClicked;
        private readonly Action<int, string, long, long> onLayerHovered;
        private readonly Action<int> onScrollSteps;

        private int scrollOffset;
        private int lastTotalLayers;
        private int activeHoveredLayer = -1;
        private string lastRenderKey;

        public bool canResize => false;
        public int widthPixels => TANK_WIDTH;
        public int heightPixels => TANK_HEIGHT;
        public TreeNodeRender handler { get; private set; }
        public RectTransform rectTransform => handler.rectTransform;
        public TreeNodeRender inner { get; private set; }
        public bool fillWidth => false;
        public int ScrollOffset => scrollOffset;

        public TankVisualWidget(
            Action<int> onLayerClicked,
            Action<int, string, long, long> onLayerHovered,
            Action<int> onScrollSteps)
        {
            this.onLayerClicked = onLayerClicked;
            this.onLayerHovered = onLayerHovered;
            this.onScrollSteps = onScrollSteps;
            handler = TreeNodeRender.Instantiate(this, "HypertechTankVisual");

            frame = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetSliced(frame, MachineryStyle.BevelFrame);
            frame.image.raycastTarget = false;

            cavity = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetFlat(cavity, MachineryStyle.Hex("201e24"));
            cavity.InitEventHandler();
            cavity.image.raycastTarget = true;
            cavity.eventHandler.mouseScrollFunc.Add(ev =>
                ev != null && !Mathf.Approximately(ev.scrollDelta.y, 0f) && HandleWheelScroll(ev.scrollDelta.y));

            inner = TreeNodeRender.Instantiate().SetParent(handler);
            inner.image.enabled = false;
            inner.image.raycastTarget = false;

            emptyText = TreeNodeRender.InstantiateText().SetParent(inner);
            MachineryStyle.InitText(emptyText, 6, MachineryStyle.Hex("79746e"), HorizontalAlignmentOptions.Center, uppercase: false);
            emptyText.text.text = Loc.T("tank_empty");
            emptyText.text.raycastTarget = false;

            bottomOverlay = new BorderOverlay(inner, MachineryStyle.Hex("e0d09b"));
            hoverOverlay = new BorderOverlay(inner, new Color(1f, 0.98f, 0.85f, 1f));

            Validate();
        }

        private FluidLayerStrip EnsureStrip(int index)
        {
            while (strips.Count <= index)
            {
                var s = new FluidLayerStrip(this);
                ((PixelElement)s).SetRenderingParent(this);
                strips.Add(s);
            }
            return strips[index];
        }

        internal bool HandleWheelScroll(float deltaY)
        {
            if (lastTotalLayers <= PAGE_SIZE) return false;
            int step = deltaY > 0f ? 1 : -1;
            if (!ScrollBy(step, lastTotalLayers)) return false;
            onScrollSteps?.Invoke(step);
            return true;
        }

        internal void NotifyStripClick(int layerIndex)
        {
            activeHoveredLayer = -1;
            hoverOverlay.Hide();
            onLayerClicked?.Invoke(layerIndex);
        }

        internal void NotifyStripHover(int layerIndex, string liquidId, long amountUl, long totalUl, int topY, int height)
        {
            activeHoveredLayer = layerIndex;
            hoverOverlay.ShowAt(topY, INNER_W, height);
            onLayerHovered?.Invoke(layerIndex, liquidId, amountUl, totalUl);
        }

        internal void NotifyStripUnhover(int layerIndex)
        {
            if (activeHoveredLayer == layerIndex)
            {
                activeHoveredLayer = -1;
                hoverOverlay.Hide();
                onLayerHovered?.Invoke(-1, "", 0L, 0L);
            }
        }

        public void ResetToBottom()
        {
            if (scrollOffset != 0)
            {
                scrollOffset = 0;
                lastRenderKey = null;
            }
        }

        public bool ScrollBy(int delta, int totalLayers)
        {
            int maxOffset = Math.Max(0, totalLayers - PAGE_SIZE);
            int next = Math.Max(0, Math.Min(maxOffset, scrollOffset + delta));
            if (next == scrollOffset) return false;
            scrollOffset = next;
            lastRenderKey = null;
            return true;
        }

        public void ClampScroll(int totalLayers)
        {
            int maxOffset = Math.Max(0, totalLayers - PAGE_SIZE);
            if (scrollOffset > maxOffset) scrollOffset = maxOffset;
            if (scrollOffset < 0) scrollOffset = 0;
        }

        public void Refresh(SplitterTank tank, string rawLayersKey)
        {
            int totalLayers = tank?.Layers.Count ?? 0;
            lastTotalLayers = totalLayers;
            ClampScroll(totalLayers);
            string key = (rawLayersKey ?? "") + "|" + (tank?.UpgradeCount ?? 0) + "|" + scrollOffset;
            if (string.Equals(key, lastRenderKey, StringComparison.Ordinal))
                return;
            lastRenderKey = key;

            activeHoveredLayer = -1;
            hoverOverlay.Hide();
            bottomOverlay.Hide();

            if (totalLayers == 0)
            {
                scrollOffset = 0;
                emptyText.text.text = Loc.T("tank_empty");
                emptyText.text.enabled = true;
                for (int i = 0; i < strips.Count; i++) strips[i].ClearAndHide();
                return;
            }

            emptyText.text.enabled = false;
            int visibleCount = Math.Min(PAGE_SIZE, totalLayers - scrollOffset);
            long totalStored = tank.TotalStoredUl;
            long cap = Math.Max(1L, tank.CapacityUl);

            int minH = Math.Min(MIN_BLOCK_H, Math.Max(8, INNER_H / Math.Max(1, visibleCount)));
            double fillRatio = Math.Min(1.0, (double)totalStored / (double)cap);
            int targetTotalH;
            if (totalLayers > PAGE_SIZE || visibleCount >= 6 || fillRatio >= 0.90)
            {
                targetTotalH = INNER_H;
            }
            else
            {
                int minReadableH = Math.Min(INNER_H, visibleCount * 14 + 12);
                targetTotalH = Math.Min(INNER_H, Math.Max(minReadableH, (int)Math.Round(INNER_H * fillRatio)));
            }
            targetTotalH = Math.Max(visibleCount * minH, Math.Min(INNER_H, targetTotalH));

            // Sqrt-smoothed proportions: visibly reflects volume differences while keeping every block chunky (>=10 px).
            double weightSum = 0.0;
            double[] weights = new double[visibleCount];
            for (int k = 0; k < visibleCount; k++)
            {
                double w = Math.Sqrt(Math.Max(1L, tank.Layers[scrollOffset + k].AmountUl));
                weights[k] = w;
                weightSum += w;
            }

            int[] heights = new int[visibleCount];
            int extraPool = Math.Max(0, targetTotalH - visibleCount * minH);
            int assignedExtra = 0;
            int tallestIdx = 0;
            double tallestW = -1.0;

            for (int k = 0; k < visibleCount; k++)
            {
                int add = weightSum > 0.0 ? (int)Math.Floor(extraPool * (weights[k] / weightSum)) : 0;
                heights[k] = minH + add;
                assignedExtra += add;
                if (weights[k] > tallestW)
                {
                    tallestW = weights[k];
                    tallestIdx = k;
                }
            }
            int leftover = extraPool - assignedExtra;
            if (leftover > 0 && visibleCount > 0)
                heights[tallestIdx] += leftover;

            int cursorBottom = INNER_H;
            int bottomTopY = -1;
            int bottomH = 0;

            for (int k = 0; k < visibleCount; k++)
            {
                int layerIdx = scrollOffset + k;
                FluidLayer layer = tank.Layers[layerIdx];
                int h = heights[k];
                int topY = Math.Max(0, cursorBottom - h);
                int actualH = Math.Max(8, cursorBottom - topY);

                FluidLayerStrip strip = EnsureStrip(k);
                strip.Bind(layerIdx, layer.LiquidId, layer.AmountUl, totalStored, cap, INNER_W, topY, actualH);
                strip.handler.rectTransform.anchoredPosition = new Vector2(0f, -topY);
                if (layerIdx == 0)
                {
                    bottomTopY = topY;
                    bottomH = actualH;
                }
                cursorBottom = topY;
            }

            for (int k = visibleCount; k < strips.Count; k++)
                strips[k].ClearAndHide();

            if (bottomTopY >= 0)
                bottomOverlay.ShowAt(bottomTopY, INNER_W, bottomH);
        }

        public void Validate()
        {
            MachineryStyle.Place(frame, 0, 0, TANK_WIDTH, TANK_HEIGHT);
            MachineryStyle.Place(cavity, INSET, INSET, INNER_W, INNER_H);
            MachineryStyle.Place(inner, INSET, INSET, INNER_W, INNER_H);
            MachineryStyle.Place(emptyText, 4, (INNER_H - 14) / 2, INNER_W - 8, 14);
        }

        public void ResizePixels(int width, int height) { }
        public bool Attach(PixelElement element) => false;
        public bool Detach(PixelElement element) => false;
        public int WidthPixelsClamp(int width) => TANK_WIDTH;
        public int HeightPixelsClamp(int height) => TANK_HEIGHT;
        public int XClamp(int x) => 0;
        public int YClamp(int y) => 0;
    }
}
