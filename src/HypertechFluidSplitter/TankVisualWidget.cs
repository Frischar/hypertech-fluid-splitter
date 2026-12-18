using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace HypertechFluidSplitter
{
    // Clickable, hover-tooltipped stratified fluid band rendered inside TankVisualWidget.
    // Inherits SelectableElement so hover, press, click, and native RichText tooltips work
    // identically to MachineryButton without fragile custom Unity raycasting.
    internal sealed class FluidLayerStrip : SelectableElement, MachineryWidget
    {
        private readonly TreeNodeRender plate;
        private readonly TreeNodeRender meniscus;
        private readonly TreeNodeRender bottomBorderTop;
        private readonly TreeNodeRender bottomBorderBot;
        private readonly TreeNodeRender bottomBorderLeft;
        private readonly TreeNodeRender bottomBorderRight;
        private readonly TreeNodeRender labelNode;

        private Color baseColor = new Color(0.4f, 0.67f, 0.65f, 1f);
        private Color meniscusColor = new Color(0.6f, 0.85f, 0.83f, 1f);
        private bool isBottomLayer;
        private bool isHovered;
        private int boundLayerIndex = -1;
        private string boundLiquidId = "";
        private long boundAmountUl;
        private long boundTotalUl;
        private long boundCapUl;
        private Action<int> onClicked;

        private static readonly Color BottomHighlight = MachineryStyle.Hex("e0d09b");
        private static readonly Color HoverBorder = new Color(1f, 0.98f, 0.85f, 1f);
        private static readonly Color LabelShadowBg = new Color(0.10f, 0.09f, 0.14f, 0.55f);

        public bool fillWidth => false;

        public FluidLayerStrip(Action<int> onClicked)
            : base("FluidLayerStrip")
        {
            this.onClicked = onClicked;

            plate = TreeNodeRender.Instantiate().SetParent(base.handler);
            plate.InitEventHandler();
            plate.name = "Node (FluidLayerStrip Plate)";
            MachineryStyle.SetFlat(plate, baseColor);

            meniscus = TreeNodeRender.Instantiate().SetParent(base.handler);
            MachineryStyle.SetFlat(meniscus, meniscusColor);
            meniscus.image.raycastTarget = false;

            bottomBorderTop = MakeEdge();
            bottomBorderBot = MakeEdge();
            bottomBorderLeft = MakeEdge();
            bottomBorderRight = MakeEdge();

            labelNode = TreeNodeRender.InstantiateText().SetParent(base.handler);
            MachineryStyle.InitText(labelNode, 6, Color.white, HorizontalAlignmentOptions.Left, uppercase: false);
            labelNode.text.overflowMode = TextOverflowModes.Ellipsis;
            labelNode.text.raycastTarget = false;

            Hide();
        }

        private TreeNodeRender MakeEdge()
        {
            TreeNodeRender n = TreeNodeRender.Instantiate().SetParent(base.handler);
            MachineryStyle.SetFlat(n, BottomHighlight);
            n.image.raycastTarget = false;
            n.image.enabled = false;
            return n;
        }

        public void Bind(int layerIndex, string liquidId, long amountUl, long totalStoredUl, long capUl, int width, int height)
        {
            boundLayerIndex = layerIndex;
            boundLiquidId = liquidId ?? "";
            boundAmountUl = amountUl;
            boundTotalUl = totalStoredUl;
            boundCapUl = capUl;
            isBottomLayer = layerIndex == 0;

            baseColor = ParseLiquidColor(liquidId);
            meniscusColor = Color.Lerp(baseColor, Color.white, 0.32f);
            meniscusColor.a = 1f;

            base.widthPixels = Math.Max(8, width);
            base.heightPixels = Math.Max(6, height);

            // Choose dark or bright text for high contrast on any liquid color
            float lum = 0.299f * baseColor.r + 0.587f * baseColor.g + 0.114f * baseColor.b;
            labelNode.text.color = lum > 0.62f ? MachineryStyle.Hex("201e24") : Color.white;

            string name = Loc.LiquidName(liquidId);
            string vol = SplitterTank.FormatVolume(amountUl);
            string prefix = isBottomLayer ? Loc.T("tank_bottom_prefix") : "";
            labelNode.text.text = prefix + name + " " + vol;

            if (base.isHidden) Show();
            ApplyVisuals();
            Validate();
        }

        public void ClearAndHide()
        {
            boundLayerIndex = -1;
            boundLiquidId = "";
            boundAmountUl = 0L;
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
                // Avoid near-invisible pure black layers on the dark tank cavity
                Color.RGBToHSV(parsed, out float h, out float s, out float v);
                if (v < 0.28f) parsed = Color.HSVToRGB(h, s, 0.28f);
                parsed.a = 1f;
                return parsed;
            }
            return new Color(0.40f, 0.67f, 0.65f, 1f);
        }

        private void ApplyVisuals()
        {
            if (base.isHidden) return;
            Color bodyCol = isHovered ? Color.Lerp(baseColor, Color.white, 0.18f) : baseColor;
            bodyCol.a = 1f;
            plate.image.color = bodyCol;
            meniscus.image.color = isHovered ? Color.Lerp(meniscusColor, Color.white, 0.25f) : meniscusColor;

            bool showBorder = isBottomLayer || isHovered;
            Color borderCol = isHovered ? HoverBorder : BottomHighlight;
            bottomBorderTop.image.enabled = showBorder;
            bottomBorderBot.image.enabled = showBorder;
            bottomBorderLeft.image.enabled = showBorder;
            bottomBorderRight.image.enabled = showBorder;
            bottomBorderTop.image.color = borderCol;
            bottomBorderBot.image.color = borderCol;
            bottomBorderLeft.image.color = borderCol;
            bottomBorderRight.image.color = borderCol;
        }

        public override void Validate()
        {
            if (base.isHidden) return;
            int w = Math.Max(8, base.widthPixels);
            int h = Math.Max(6, base.heightPixels);

            MachineryStyle.Place(plate, 0, 0, w, h);
            meniscus.image.enabled = h >= 4;
            MachineryStyle.Place(meniscus, 0, 0, w, 1);

            MachineryStyle.Place(bottomBorderTop, 0, 0, w, 1);
            MachineryStyle.Place(bottomBorderBot, 0, Math.Max(0, h - 1), w, 1);
            MachineryStyle.Place(bottomBorderLeft, 0, 0, 1, h);
            MachineryStyle.Place(bottomBorderRight, Math.Max(0, w - 1), 0, 1, h);

            bool showLabel = h >= 9 && w >= 24;
            labelNode.text.enabled = showLabel;
            if (showLabel)
            {
                MachineryStyle.Place(labelNode, 3, 0, Math.Max(4, w - 6), h);
            }
        }

        protected override void OnHover()
        {
            isHovered = true;
            ApplyVisuals();
        }

        protected override void OnDefocus()
        {
            isHovered = false;
            ApplyVisuals();
        }

        protected override void OnPress()
        {
            if (!base.isHidden && boundLayerIndex > 0)
            {
                AudioManager.Instance?.Play("interface_click");
            }
        }

        protected override void OnSelect()
        {
            int idx = boundLayerIndex;
            Deselect();
            if (idx > 0)
            {
                onClicked?.Invoke(idx);
            }
        }

        protected override void OnDeselect() { }

        protected override void OnReset()
        {
            isHovered = false;
            ApplyVisuals();
        }

        protected override void OnDisable() { }
        protected override void OnEnable() => ApplyVisuals();

        protected override void OnHide()
        {
            plate.image.enabled = false;
            plate.image.raycastTarget = false;
            meniscus.image.enabled = false;
            bottomBorderTop.image.enabled = false;
            bottomBorderBot.image.enabled = false;
            bottomBorderLeft.image.enabled = false;
            bottomBorderRight.image.enabled = false;
            labelNode.text.enabled = false;
        }

        protected override void OnShow()
        {
            plate.image.enabled = true;
            plate.image.raycastTarget = true;
            ApplyVisuals();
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

    // Visual Tinkers'-style stratified liquid column drawn bottom-to-top inside a beveled tank frame.
    // Supports up to 12 simultaneous bands plus clean pagination when >12 liquid species exist.
    internal sealed class TankVisualWidget : PixelElement, MachineryWidget
    {
        public const int TANK_WIDTH = 128;
        public const int TANK_HEIGHT = 126;
        private const int INSET = 3;
        private const int INNER_W = TANK_WIDTH - INSET * 2;
        private const int INNER_H = TANK_HEIGHT - INSET * 2;
        public const int MAX_VISIBLE = 12;
        private const int MIN_STRIP_H = 10;

        private readonly TreeNodeRender frame;
        private readonly TreeNodeRender cavity;
        private readonly TreeNodeRender emptyText;
        private readonly FluidLayerStrip[] strips;
        private readonly Action<int> onLayerClicked;
        private int pageOffset;

        public bool canResize => false;
        public int widthPixels => TANK_WIDTH;
        public int heightPixels => TANK_HEIGHT;
        public TreeNodeRender handler { get; private set; }
        public RectTransform rectTransform => handler.rectTransform;
        public TreeNodeRender inner { get; private set; }
        public bool fillWidth => false;
        public int PageOffset => pageOffset;

        public TankVisualWidget(Action<int> onLayerClicked)
        {
            this.onLayerClicked = onLayerClicked;
            handler = TreeNodeRender.Instantiate(this, "HypertechTankVisual");

            frame = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetSliced(frame, MachineryStyle.BevelFrame);
            frame.image.raycastTarget = false;

            cavity = TreeNodeRender.Instantiate().SetParent(handler);
            MachineryStyle.SetFlat(cavity, MachineryStyle.Hex("201e24"));
            cavity.image.raycastTarget = false;

            inner = TreeNodeRender.Instantiate().SetParent(handler);
            inner.image.enabled = false;
            inner.image.raycastTarget = false;

            emptyText = TreeNodeRender.InstantiateText().SetParent(inner);
            MachineryStyle.InitText(emptyText, 6, MachineryStyle.Hex("79746e"), HorizontalAlignmentOptions.Center, uppercase: false);
            emptyText.text.text = Loc.T("tank_empty");
            emptyText.text.raycastTarget = false;

            strips = new FluidLayerStrip[MAX_VISIBLE];
            for (int i = 0; i < MAX_VISIBLE; i++)
            {
                strips[i] = new FluidLayerStrip(HandleStripClick);
                ((PixelElement)strips[i]).SetRenderingParent(this);
            }

            Validate();
        }

        private void HandleStripClick(int layerIndex)
        {
            onLayerClicked?.Invoke(layerIndex);
        }

        public void ChangePage(int delta, int totalLayers)
        {
            int maxOffset = Math.Max(0, totalLayers - MAX_VISIBLE);
            pageOffset = Math.Max(0, Math.Min(maxOffset, pageOffset + delta));
        }

        public void ResetPageIfNeeded(int totalLayers)
        {
            int maxOffset = Math.Max(0, totalLayers - MAX_VISIBLE);
            if (pageOffset > maxOffset) pageOffset = maxOffset;
            if (pageOffset < 0) pageOffset = 0;
        }

        public void Refresh(SplitterTank tank)
        {
            if (tank == null || tank.Layers.Count == 0)
            {
                pageOffset = 0;
                emptyText.text.text = Loc.T("tank_empty");
                emptyText.text.enabled = true;
                for (int i = 0; i < MAX_VISIBLE; i++) strips[i].ClearAndHide();
                Validate();
                return;
            }

            emptyText.text.enabled = false;
            int totalLayers = tank.Layers.Count;
            ResetPageIfNeeded(totalLayers);

            int visibleCount = Math.Min(MAX_VISIBLE, totalLayers - pageOffset);
            long totalStored = tank.TotalStoredUl;
            long cap = Math.Max(1L, tank.CapacityUl);

            // Compute visible total pixel height so small mixtures remain readable & proportional,
            // while filling up to full tank height as volume approaches capacity.
            double fillRatio = Math.Min(1.0, (double)totalStored / (double)cap);
            int minReadableH = Math.Min(INNER_H - 8, visibleCount * 16 + 24);
            int targetTotalH = Math.Min(INNER_H, Math.Max(minReadableH, (int)Math.Round(INNER_H * fillRatio)));
            if (fillRatio >= 0.96 || visibleCount >= 9) targetTotalH = INNER_H;
            targetTotalH = Math.Max(visibleCount * MIN_STRIP_H, Math.Min(INNER_H, targetTotalH));

            long visSum = 0L;
            for (int k = 0; k < visibleCount; k++)
                visSum += Math.Max(1L, tank.Layers[pageOffset + k].AmountUl);

            int[] heights = new int[visibleCount];
            int extraPool = Math.Max(0, targetTotalH - visibleCount * MIN_STRIP_H);
            int assignedExtra = 0;
            int tallestIdx = 0;
            long tallestAmt = -1L;

            for (int k = 0; k < visibleCount; k++)
            {
                long amt = Math.Max(1L, tank.Layers[pageOffset + k].AmountUl);
                int add = visSum > 0L ? (int)((long)extraPool * amt / visSum) : 0;
                heights[k] = MIN_STRIP_H + add;
                assignedExtra += add;
                if (amt > tallestAmt)
                {
                    tallestAmt = amt;
                    tallestIdx = k;
                }
            }
            int leftover = extraPool - assignedExtra;
            if (leftover > 0 && visibleCount > 0)
                heights[tallestIdx] += leftover;

            // Stack BOTTOM-TO-TOP: k=0 (layer 0 when pageOffset==0) sits at y = INNER_H - heights[0]
            int cursorBottom = INNER_H;
            for (int k = 0; k < visibleCount; k++)
            {
                int layerIdx = pageOffset + k;
                FluidLayer layer = tank.Layers[layerIdx];
                int h = heights[k];
                int topY = Math.Max(0, cursorBottom - h);
                int actualH = Math.Max(6, cursorBottom - topY);

                strips[k].Bind(layerIdx, layer.LiquidId, layer.AmountUl, totalStored, cap, INNER_W, actualH);
                strips[k].handler.rectTransform.anchoredPosition = new Vector2(0f, -topY);
                cursorBottom = topY;
            }

            for (int k = visibleCount; k < MAX_VISIBLE; k++)
                strips[k].ClearAndHide();

            Validate();
        }

        public void Validate()
        {
            MachineryStyle.Place(frame, 0, 0, TANK_WIDTH, TANK_HEIGHT);
            MachineryStyle.Place(cavity, INSET, INSET, INNER_W, INNER_H);
            MachineryStyle.Place(inner, INSET, INSET, INNER_W, INNER_H);
            MachineryStyle.Place(emptyText, 4, (INNER_H - 14) / 2, INNER_W - 8, 14);
        }

        public void ResizePixels(int width, int height) => Validate();
        public bool Attach(PixelElement element) => false;
        public bool Detach(PixelElement element) => false;
        public int WidthPixelsClamp(int width) => TANK_WIDTH;
        public int HeightPixelsClamp(int height) => TANK_HEIGHT;
        public int XClamp(int x) => 0;
        public int YClamp(int y) => 0;
    }
}
