using System;
using System.Collections;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    public static class SplitterMachine
    {
        private const string POPUP_RECIPE_PREFIX = "hfs_recipe_";

        private static readonly Color ColReady = new Color(0.55f, 0.90f, 0.55f, 1f);
        private static readonly Color ColWarn = new Color(0.95f, 0.72f, 0.40f, 1f);
        private static readonly Color ColError = new Color(0.95f, 0.45f, 0.45f, 1f);
        private static readonly Color ColSolventBar = MachineryStyle.Hex("8abfbb");
        private static readonly Color ColBottom = MachineryStyle.Hex("e0d09b");
        private static readonly Color ColHover = new Color(0.72f, 0.92f, 0.96f, 1f);
        private static readonly Color ColInfo = MachineryStyle.BODY_TEXT;

        private static readonly ConditionalWeakTable<GameItem, Action> LiveRefreshes =
            new ConditionalWeakTable<GameItem, Action>();

        // Shared popup state for ChemFinisherUIManager reuse (coexists cleanly with vanilla & other mods)
        private static Action activePopupRefresh;
        private static TextMeshProUGUI cachedHeaderTmp;
        private static string savedHeaderTitle;
        private static bool headerOwnedByUs;

        public static void RegisterItems(ModItemDirectory dir)
        {
            if (dir == null) return;
            dir.Add(Ids.SPLITTER, CreateSplitter);
            dir.Add(Ids.SOLVENT, CreateUniversalSolvent);
        }

        public static bool IsSplitter(GameItem item) =>
            item != null && (item.identifier == Ids.SPLITTER || item.IsTag(Ids.TAG_SPLITTER));

        public static bool IsUniversalSolvent(GameItem item) =>
            item != null && (item.identifier == Ids.SOLVENT || item.IsTag(Ids.TAG_SOLVENT));

        public static void NotifySplitterChanged(GameItem splitter)
        {
            if (splitter == null) return;
            if (LiveRefreshes.TryGetValue(splitter, out Action refresh))
            {
                try { refresh?.Invoke(); } catch { }
            }
        }

        // Safely defer slot-drop mutations (especially solvent bottle Destroy) by 1 frame
        // so GameSlotInventory.AddItem finishes onSlotAddItemLateFunc / drag cleanup first.
        private static void DeferNextFrame(Action act)
        {
            if (act == null) return;
            MonoBehaviour runner = OverlayHandler.current as MonoBehaviour;
            if (runner == null) runner = ChemFinisherUIManager.Instance;
            if (runner != null && runner.isActiveAndEnabled)
                runner.StartCoroutine(RunAfterFrame(act));
            else
                act();
        }

        private static IEnumerator RunAfterFrame(Action act)
        {
            yield return null;
            try { act?.Invoke(); } catch { }
        }

        // ---------- Item 1: Universal Solvent (1000 mL, Level-4 CRITICAL Contraband, base value 2000) ----------

        public static GameItem CreateUniversalSolvent()
        {
            GameItem item = ItemDirectory.CreateEmptyItem(Ids.SOLVENT);
            item.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_SOLVENT);
            item.SetShape(new GridShapeBuilder().SetDataFill(2, 3));
            item.name = Loc.T("universal_solvent_name");
            item.shortDescription = Loc.T("universal_solvent_desc");
            item.flavorText = "";
            item.unitValue = Ids.SOLVENT_VALUE;
            item.SetGameItemType(TypeHelper.CHEMICAL_SUPPLIES);
            item.EnableTag(Ids.TAG_SOLVENT);
            item.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(Ids.SOLVENT_BOTTLE_UNITS));
            ContrabandHelper.InitContrabandItem(item, Ids.SOLVENT_CONTRABAND_LEVEL);
            AudioHelper.InitGlassVial(item);

            HookSolventInteractions(item);
            return item;
        }

        public static void HookSolventInteractions(GameItem item)
        {
            if (!IsUniversalSolvent(item)) return;
            item.maySelectSlotItemFunc = (s, _, _) => GeneralHelper.IsItemOwned(s);
            item.canSelectSlotItemFunc = (s, _, _) => GeneralHelper.IsItemOwned(s);
            item.mayThisTargetItemFunc = CanSolventTarget;
            item.canThisTargetItemFunc = CanSolventTarget;
            item.onThisTargetItemFunc = OnSolventTarget;
        }

        private static bool CanSolventTarget(GameItem source, GameItem target)
        {
            if (!IsUniversalSolvent(source) || !IsSplitter(target)) return false;
            if (!GeneralHelper.IsItemOwned(source) || !GeneralHelper.IsItemOwned(target)) return false;
            return GetSolventBottleUnits(source) > 0L;
        }

        private static void OnSolventTarget(GameItem source, GameItem target)
        {
            if (!CanSolventTarget(source, target)) return;
            PourSolventBottleIntoSplitter(source, target);
        }

        public static long GetSolventBottleUnits(GameItem bottle)
        {
            if (bottle == null) return 0L;
            long u = bottle.GetTagReadonly(Ids.TAG_SOLVENT_UNITS_LONG).GetLong();
            if (u <= 0L && !bottle.IsTag(Ids.TAG_SOLVENT_UNITS_LONG))
                return Ids.SOLVENT_BOTTLE_UNITS;
            return Math.Max(0L, u);
        }

        public static bool PourSolventBottleIntoSplitter(GameItem bottle, GameItem splitter)
        {
            if (!IsUniversalSolvent(bottle) || !IsSplitter(splitter)) return false;
            long units = GetSolventBottleUnits(bottle);
            if (units <= 0L) return false;

            SplitterTank tank = SplitterTank.LoadFrom(splitter);
            tank.AddSolvent(units);
            tank.SaveTo(splitter);

            bottle.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(0L), skipValidate: true);
            bottle.Destroy();

            AudioHelper.PourWater();
            NotifySplitterChanged(splitter);
            OverlayHandler.current?.UpdateInventoryStateUI();
            return true;
        }

        // ---------- Pour ANY vanilla LIQUID_CONTAINER_TAG into Splitter (FREE: 0 kJ, 0 solvent) ----------

        public static bool CanPourContainerIntoSplitter(GameItem container, GameItem splitter)
        {
            if (container == null || !IsSplitter(splitter)) return false;
            if (!GeneralHelper.IsItemOwned(container) || !GeneralHelper.IsItemOwned(splitter)) return false;
            if (!container.IsTag(WaterHelper.LIQUID_CONTAINER_TAG)) return false;
            if (WaterHelper.IsEmpty(container)) return false;
            return SplitterTank.HasFreeCapacityFast(splitter);
        }

        public static bool PourContainerIntoSplitter(GameItem container, GameItem splitter)
        {
            if (!CanPourContainerIntoSplitter(container, splitter)) return false;
            container.SyncModifiedState();

            int[] parts = WaterHelper.GetLiquidParts(container);
            long totalInContainer = 0L;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] > 0) totalInContainer += parts[i];
            }
            if (totalInContainer <= 0L) return false;

            SplitterTank tank = SplitterTank.LoadFrom(splitter);
            long freeCap = tank.FreeCapacityUl;
            if (freeCap <= 0L) return false;

            int[] toTake;
            if (totalInContainer <= freeCap)
            {
                toTake = parts;
            }
            else
            {
                int takeTotal = (int)Math.Min(totalInContainer, freeCap);
                toTake = WaterHelper.SplitProportionally(parts, takeTotal);
            }

            long movedTotal = 0L;
            for (int i = 0; i < Liquid.Liquids.Count && i < toTake.Length; i++)
            {
                int amt = toTake[i];
                if (amt <= 0) continue;
                Liquid liq = Liquid.Liquids[i];
                long added = tank.FillLayer(liq.identifier, amt);
                if (added <= 0L) continue;

                int remain = Math.Max(0, parts[i] - (int)added);
                container.ModifyTag(liq.currentPart, s => s.Enable().SetInt(remain), skipValidate: true);
                movedTotal += added;
            }

            if (movedTotal <= 0L) return false;

            tank.SaveTo(splitter);
            container.SyncModifiedState();
            WaterFeatureHelper.OnLiquidContainerPourOutOf(container);
            SpriteHelper.UpdateWaterContainerSprite(container);
            WaterHelper.UpdateWaterBottleSound(container);
            AudioHelper.PourWater();

            NotifySplitterChanged(splitter);
            OverlayHandler.current?.UpdateInventoryStateUI();
            return true;
        }

        // ---------- Upgrade with vanilla hypertech_electronic (+200 L each) ----------

        public static bool CanUpgradeWithHypertechElectronic(GameItem source, GameItem target)
        {
            if (source == null || !IsSplitter(target)) return false;
            if (source.identifier != Ids.VANILLA_HYPERTECH_ELECTRONIC) return false;
            return GeneralHelper.IsItemOwned(source) && GeneralHelper.IsItemOwned(target);
        }

        public static void UpgradeWithHypertechElectronic(GameItem source, GameItem target)
        {
            if (!CanUpgradeWithHypertechElectronic(source, target)) return;

            SplitterTank tank = SplitterTank.LoadFrom(target);
            tank.UpgradeCount++;
            tank.SaveTo(target);

            target.unitValue += source.unitValue;
            StartingPerkContent.ConsumeUpgradeMaterial(source);
            EmporiumAudioPlayer.Instance?.ratchet?.Play();
            target.Validate();

            NotifySplitterChanged(target);
            OverlayHandler.current?.UpdateInventoryStateUI();
        }

        // ---------- Item 2: Hypertech Fluid Splitter (compact 2-tab native Machinery window) ----------

        public static GameItem CreateSplitter()
        {
            GameItem machine = null;
            PixelWindow window = null;
            bool busy = false;
            bool outSlotExported = false;
            string lastStateSig = null;
            float lastSolventFill = -1f;
            string defaultInspectText = Loc.T("ui_inspect_empty");
            Color defaultInspectColor = ColInfo;

            var batterySlot = new GameSlotInventory();
            var inSlot = new GameSlotInventory();
            var outSlot = new GameSlotInventory();

            inSlot.mayInventoryAddItemFunc = (item, _) =>
                item != null && GeneralHelper.IsItemOwned(item)
                && (item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG) || IsUniversalSolvent(item));
            inSlot.SetBackgroundFadeSprite("Items/water_container4", "xl");
            inSlot.slotPriorityFunc = (_, _, _) => 5;

            outSlot.mayInventoryAddItemFunc = (item, _) =>
                item != null && GeneralHelper.IsItemOwned(item)
                && item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);
            outSlot.SetBackgroundFadeSprite("Items/water_container4", "xl");
            outSlot.slotPriorityFunc = (_, _, _) => 4;

            // --- Tab 1: Stratified Paged/Scrollable Color Blocks + Horizontal Auto I/O + Solvent Bar ---
            const int TANK_W = TankVisualWidget.TANK_WIDTH; // 124
            const int IO_COL_W = 74;
            const int RIGHT_W = IO_COL_W * 2 + 6;           // 154
            const int SYNTH_W = TANK_W + 8 + RIGHT_W;       // 286

            var capText = new StaticLabelWidget(TANK_W, 10, 6, HorizontalAlignmentOptions.Center);
            var inspectText = new StaticLabelWidget(TANK_W, 10, 6, HorizontalAlignmentOptions.Center);
            var pageText = new StaticLabelWidget(76, 14, 6, HorizontalAlignmentOptions.Center);
            TankVisualWidget tankWidget = null;

            var inHeaderText = new StaticLabelWidget(IO_COL_W, 10, 6, HorizontalAlignmentOptions.Center);
            var inStatusText = new StaticLabelWidget(IO_COL_W, 20, 6, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Top);
            var outHeaderText = new StaticLabelWidget(IO_COL_W, 10, 6, HorizontalAlignmentOptions.Center);
            var outStatusText = new StaticLabelWidget(IO_COL_W, 20, 6, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Top);
            var solventLabel = new StaticLabelWidget(RIGHT_W, 10, 6, HorizontalAlignmentOptions.Left);
            var solventBar = new MachineryProgressBar(0f, RIGHT_W).SetColor(ColSolventBar);

            inHeaderText.Set(Loc.T("ui_slot_in"), MachineryStyle.VALUE_TEXT);
            outHeaderText.Set(Loc.T("ui_slot_out"), MachineryStyle.VALUE_TEXT);

            // --- Tab 2: In-Tank Chemical Synthesis (clean, full width, zero crowding) ---
            var recipeNameText = new StaticLabelWidget(SYNTH_W, 12, 6, HorizontalAlignmentOptions.Left);
            var recipeDetailText = new StaticLabelWidget(SYNTH_W, 24, 6, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Top);
            var recipeCostText = new StaticLabelWidget(SYNTH_W, 22, 6, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Top);
            var recipeStatusText = new StaticLabelWidget(SYNTH_W, 12, 6, HorizontalAlignmentOptions.Left);
            var synthSummaryText = new StaticLabelWidget(SYNTH_W, 10, 6, HorizontalAlignmentOptions.Left);

            Action<bool> refreshUi = null;

            void RunSafely(Action act)
            {
                if (machine == null || busy) return;
                busy = true;
                try
                {
                    act();
                    refreshUi?.Invoke(true);
                }
                finally
                {
                    busy = false;
                }
            }

            // One-shot auto-export: drains bottom layer ONCE per dropped container (never mixes next layer).
            void TryAutoExportOut()
            {
                if (machine == null || busy || ChemicalHelper.IsNightSimulationRunning) return;
                if (outSlotExported || outSlot.childItem == null) return;
                RunSafely(() =>
                {
                    if (outSlotExported || outSlot.childItem == null) return;
                    if (TryExportBottom(machine, batterySlot, outSlot))
                        outSlotExported = true;
                });
            }

            // Auto-pour on drop into inSlot (handles both liquid containers and Universal Solvent bottles).
            void TryAutoPourIn(GameItem expected)
            {
                if (machine == null || busy || ChemicalHelper.IsNightSimulationRunning) return;
                GameItem src = inSlot.childItem;
                if (src == null || (expected != null && src != expected)) return;

                bool changed = false;
                RunSafely(() =>
                {
                    GameItem cur = inSlot.childItem;
                    if (cur == null) return;
                    if (IsUniversalSolvent(cur))
                        changed = PourSolventBottleIntoSplitter(cur, machine);
                    else if (cur.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                        changed = PourContainerIntoSplitter(cur, machine);
                });

                if (changed && outSlot.childItem != null && !outSlotExported)
                    TryAutoExportOut();
            }

            tankWidget = new TankVisualWidget(
                onLayerClicked: layerIdx =>
                {
                    RunSafely(() =>
                    {
                        SplitterTank t = SplitterTank.LoadFrom(machine);
                        if (t.MoveToBottom(layerIdx))
                        {
                            t.SaveTo(machine);
                            tankWidget.ResetToBottom();
                        }
                    });
                },
                onLayerHovered: (layerIdx, liquidId, amountUl, totalUl) =>
                {
                    if (layerIdx < 0 || amountUl <= 0L)
                    {
                        inspectText.Set(defaultInspectText, defaultInspectColor);
                        return;
                    }
                    string name = Loc.LiquidName(liquidId);
                    string vol = SplitterTank.FormatVolume(amountUl);
                    if (layerIdx == 0)
                        inspectText.Set(Loc.T("ui_inspect_bottom_fmt", name, vol), ColBottom);
                    else
                        inspectText.Set(Loc.T("ui_inspect_hover_fmt", layerIdx + 1, name, vol), ColHover);
                },
                onScrollSteps: _ => refreshUi?.Invoke(true));

            var pagePrevBtn = new MachineryButton("<", () =>
            {
                if (machine == null) return;
                SplitterTank t = SplitterTank.LoadFrom(machine);
                if (tankWidget.ScrollBy(-TankVisualWidget.PAGE_SIZE, t.Layers.Count))
                    refreshUi?.Invoke(true);
            }, 20, 14).SetFillWidth(false);

            var pageNextBtn = new MachineryButton(">", () =>
            {
                if (machine == null) return;
                SplitterTank t = SplitterTank.LoadFrom(machine);
                if (tankWidget.ScrollBy(TankVisualWidget.PAGE_SIZE, t.Layers.Count))
                    refreshUi?.Invoke(true);
            }, 20, 14).SetFillWidth(false);

            var pageRow = new MachineryStack(vertical: false, gap: 4)
                .Add(pagePrevBtn)
                .Add(pageText)
                .Add(pageNextBtn)
                .SetAlign(MachineryStack.Align.Center);

            var tankCol = new MachineryStack(vertical: true, gap: 3)
                .Add(capText)
                .Add(tankWidget)
                .Add(inspectText)
                .Add(pageRow)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            var inCol = new MachineryStack(vertical: true, gap: 3)
                .Add(inHeaderText)
                .Add(MachineHelper.WrapInIntake(inSlot))
                .Add(inStatusText)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            var outCol = new MachineryStack(vertical: true, gap: 3)
                .Add(outHeaderText)
                .Add(MachineHelper.WrapInIntake(outSlot))
                .Add(outStatusText)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            // Side-by-side HORIZONTAL auto-in / auto-out slots
            var ioRow = new MachineryStack(vertical: false, gap: 6)
                .Add(inCol)
                .Add(outCol)
                .SetAlign(MachineryStack.Align.Start)
                .SetMainAlign(MachineryStack.Align.Center);

            var solventCol = new MachineryStack(vertical: true, gap: 3)
                .Add(solventLabel)
                .Add(solventBar)
                .SetAlign(MachineryStack.Align.Start);

            var rightCol = new MachineryStack(vertical: true, gap: 5)
                .Add(ioRow)
                .Add(solventCol)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            var tankPage = new MachineryStack(vertical: false, gap: 8)
                .Add(tankCol)
                .Add(rightCol)
                .SetAlign(MachineryStack.Align.Start)
                .SetMainAlign(MachineryStack.Align.Center);

            // --- Tab 2: Synthesis Page ---
            var selectRecipeBtn = new MachineryButton(Loc.T("ui_btn_select_recipe"), () =>
            {
                if (machine == null) return;
                OpenRecipePopup(machine, () => refreshUi?.Invoke(true));
            }, 138, 16).SetFillWidth(false);

            var synthBtn = new MachineryButton(Loc.T("ui_btn_synthesize"), () =>
            {
                RunSafely(() => TrySynthesize(machine, batterySlot));
            }, 138, 16).SetFillWidth(false);

            var synthBtnRow = new MachineryStack(vertical: false, gap: 10)
                .Add(selectRecipeBtn)
                .Add(synthBtn)
                .SetAlign(MachineryStack.Align.Center);

            var synthPage = new MachineryStack(vertical: true, gap: 5)
                .Add(synthBtnRow)
                .Add(recipeNameText)
                .Add(recipeDetailText)
                .Add(recipeCostText)
                .Add(recipeStatusText)
                .Add(synthSummaryText)
                .SetAlign(MachineryStack.Align.Start)
                .SetMainAlign(MachineryStack.Align.Start);

            var tabs = new MachineryTabs();
            tabs.AddTab(Loc.T("ui_tab_tank"), tankPage);
            tabs.AddTab(Loc.T("ui_tab_synth"), synthPage);
            tabs.onChanged = _ => refreshUi?.Invoke(true);

            refreshUi = force =>
            {
                if (machine == null || ChemicalHelper.IsNightSimulationRunning) return;

                if (!force && (window?.handler == null || !window.handler.gameObject.activeInHierarchy))
                {
                    lastStateSig = null;
                    return;
                }

                string rawLayers = machine.GetTagReadonly(Ids.TAG_LAYERS_STR).GetString() ?? "";
                int upgrades = Math.Max(0, machine.GetTagReadonly(Ids.TAG_UPGRADES_INT).GetInt());
                long solventUnits = Math.Max(0L, machine.GetTagReadonly(Ids.TAG_SOLVENT_UNITS_LONG).GetLong());
                string selRecipe = machine.GetTagReadonly(Ids.TAG_RECIPE_STR).GetString() ?? "";

                GameItem inItem = inSlot.childItem;
                GameItem outItem = outSlot.childItem;
                GameItem batItem = batterySlot.childItem;
                bool hasPower = batItem != null && PowerHelper.CanDrawPowerSource(batItem, Ids.POWER_COST);

                int inVol = (inItem != null && inItem.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                    ? WaterHelper.GetTotalVolume(inItem)
                    : -1;
                int outFree = (outItem != null && outItem.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                    ? WaterHelper.GetFreeCapacity(outItem)
                    : -1;

                string sig = string.Concat(
                    rawLayers, "|",
                    upgrades.ToString(), "|",
                    solventUnits.ToString(), "|",
                    selRecipe, "|",
                    tankWidget.ScrollOffset.ToString(), "|",
                    tabs.selected.ToString(), "|",
                    inVol.ToString(), "|",
                    outFree.ToString(), "|",
                    outSlotExported ? "E" : "N", "|",
                    hasPower ? "1" : "0");

                if (!force && string.Equals(sig, lastStateSig, StringComparison.Ordinal))
                    return;
                lastStateSig = sig;

                SplitterTank t = SplitterTank.LoadFrom(machine);

                // 1) Color-block tank + paging indicator + live bottom readout
                capText.Set(Loc.T("ui_tank_cap_fmt",
                    SplitterTank.FormatVolume(t.TotalStoredUl),
                    SplitterTank.FormatCapacityLiters(t.CapacityUl),
                    t.Layers.Count), ColInfo);

                tankWidget.Refresh(t, rawLayers);

                int totalLayers = t.Layers.Count;
                if (totalLayers == 0)
                {
                    defaultInspectText = Loc.T("ui_inspect_empty");
                    defaultInspectColor = ColInfo;
                    pageText.Set("0 / 0", ColInfo);
                    pagePrevBtn.SetDisabled(true);
                    pageNextBtn.SetDisabled(true);
                }
                else
                {
                    FluidLayer bottom = t.Layers[0];
                    defaultInspectText = Loc.T("ui_inspect_bottom_fmt",
                        Loc.LiquidName(bottom.LiquidId),
                        SplitterTank.FormatVolume(bottom.AmountUl));
                    defaultInspectColor = ColBottom;

                    int startNum = tankWidget.ScrollOffset + 1;
                    int endNum = Math.Min(totalLayers, tankWidget.ScrollOffset + TankVisualWidget.PAGE_SIZE);
                    pageText.Set(Loc.T("ui_tank_range_fmt", startNum, endNum, totalLayers), ColInfo);
                    pagePrevBtn.SetDisabled(tankWidget.ScrollOffset <= 0);
                    pageNextBtn.SetDisabled(tankWidget.ScrollOffset + TankVisualWidget.PAGE_SIZE >= totalLayers);
                }
                inspectText.Set(defaultInspectText, defaultInspectColor);

                // 2) Solvent reserve bar
                string solvStr = SplitterTank.FormatSolventMl(t.SolventUnits, alwaysFourDecimals: false);
                solventLabel.Set(Loc.T("ui_solvent_fmt", solvStr), ColInfo);
                float barFill = t.SolventUnits <= 0L
                    ? 0f
                    : Mathf.Clamp01((float)((double)t.SolventUnits / (double)Ids.SOLVENT_BOTTLE_UNITS));
                if (Mathf.Abs(barFill - lastSolventFill) > 0.0005f)
                {
                    lastSolventFill = barFill;
                    solventBar.SetValue(barFill);
                }

                // 3) Auto-In status (left slot)
                if (inItem == null)
                {
                    inStatusText.Set(Loc.T("ui_in_auto_idle"), ColInfo);
                }
                else if (inVol == 0)
                {
                    inStatusText.Set(Loc.T("ui_in_auto_done"), ColReady);
                }
                else if (inVol > 0 && t.FreeCapacityUl <= 0L)
                {
                    inStatusText.Set(Loc.T("status_tank_full"), ColError);
                }
                else
                {
                    inStatusText.Set(Loc.T("ui_in_auto_idle"), ColInfo);
                }

                // 4) Auto-Out status (right slot)
                if (outItem != null && outSlotExported)
                {
                    outStatusText.Set(Loc.T("ui_out_auto_done"), ColReady);
                }
                else if (totalLayers == 0)
                {
                    outStatusText.Set(Loc.T("ui_out_no_layer"), ColInfo);
                }
                else if (outItem == null)
                {
                    if (t.SolventUnits <= 0L)
                        outStatusText.Set(Loc.T("status_no_solvent"), ColWarn);
                    else if (!hasPower)
                        outStatusText.Set(Loc.T("status_no_power", Ids.POWER_COST), ColWarn);
                    else
                        outStatusText.Set(Loc.T("ui_out_auto_idle", Ids.POWER_COST), ColInfo);
                }
                else if (outFree <= 0)
                {
                    outStatusText.Set(Loc.T("ui_out_container_full"), ColError);
                }
                else if (t.SolventUnits <= 0L)
                {
                    outStatusText.Set(Loc.T("status_no_solvent"), ColError);
                }
                else if (!hasPower)
                {
                    outStatusText.Set(Loc.T("status_no_power", Ids.POWER_COST), ColError);
                }
                else
                {
                    outStatusText.Set(Loc.T("ui_out_auto_idle", Ids.POWER_COST), ColReady);
                }

                // 5) Tab 2: Synthesis details
                synthSummaryText.Set(Loc.T("ui_synth_summary_fmt",
                    SplitterTank.FormatVolume(t.TotalStoredUl),
                    SplitterTank.FormatCapacityLiters(t.CapacityUl),
                    solvStr), ColInfo);

                SplitterRecipes.Recipe r = SplitterRecipes.FindById(t.SelectedRecipeId);
                if (r == null)
                {
                    recipeNameText.Set(Loc.T("ui_recipe_none"), ColInfo);
                    recipeDetailText.Set("", ColInfo);
                    recipeCostText.Set("", ColInfo);
                    recipeStatusText.Set("", ColInfo);
                    synthBtn.SetDisabled(true);
                }
                else
                {
                    recipeNameText.Set(Loc.T(r.NameKey), MachineryStyle.VALUE_TEXT);
                    recipeDetailText.Set(Loc.T(r.DescKey), ColInfo);

                    SplitterRecipes.EvalResult ev = SplitterRecipes.Evaluate(t, r);
                    if (!ev.CanRun)
                    {
                        recipeCostText.Set("", ColInfo);
                        string msg = string.IsNullOrEmpty(ev.FailArg)
                            ? Loc.T(ev.FailKey ?? "status_no_recipe")
                            : Loc.T(ev.FailKey, ev.FailArg);
                        recipeStatusText.Set(msg, ColError);
                        synthBtn.SetDisabled(true);
                    }
                    else
                    {
                        recipeCostText.Set(Loc.T("ui_recipe_plan_fmt",
                            SplitterTank.FormatVolume(ev.RawTotalUl),
                            Loc.LiquidName(r.PrimaryOutputId),
                            SplitterTank.FormatVolume(ev.Output1Ul),
                            SplitterTank.FormatSolventMl(ev.SolventCostUnits, alwaysFourDecimals: ev.SolventCostUnits < 100L),
                            Ids.POWER_COST), ColInfo);

                        if (!hasPower)
                        {
                            recipeStatusText.Set(Loc.T("status_no_power", Ids.POWER_COST), ColError);
                            synthBtn.SetDisabled(true);
                        }
                        else if (ev.LowCatalystRatio)
                        {
                            recipeStatusText.Set(Loc.T("status_low_catalyst",
                                ev.CatalystRatio.ToString("0.0"),
                                Math.Round(ev.EffectiveYield * 100.0, 1).ToString("0.#")), ColWarn);
                            synthBtn.SetDisabled(false);
                        }
                        else if (ev.LimitedBySolvent)
                        {
                            recipeStatusText.Set(Loc.T("status_partial_solvent"), ColWarn);
                            synthBtn.SetDisabled(false);
                        }
                        else
                        {
                            recipeStatusText.Set(Loc.T("status_ready_synth"), ColReady);
                            synthBtn.SetDisabled(false);
                        }
                    }
                }
            };

            window = MachineHelper.CreateMachineryWindow(true,
                MachineHelper.PowerPanel(batterySlot),
                new MachineryPanel((string)null, tabs, "main"));

            window.openCallback = (Action)Delegate.Combine(window.openCallback, (Action)(() => refreshUi(true)));

            machine = ItemDirectory.CreateEmptyItem(Ids.SPLITTER);
            machine.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_SPLITTER);
            machine.SetShape(new GridShapeBuilder().SetDataFill(4, 4));
            machine.SetContentWindow(window);
            machine.name = Loc.T("hypertech_fluid_splitter_name");
            machine.shortDescription = Loc.T("hypertech_fluid_splitter_desc");
            machine.flavorText = "";
            machine.unitValue = Ids.SPLITTER_VALUE;
            machine.SetGameItemType(TypeHelper.MACHINE);
            machine.EnableTag(ContainerHelper.CONTAINER_TAG);
            machine.EnableTag("manufacture");
            machine.EnableTag(Ids.TAG_SPLITTER);
            MachineHelper.SetupBatterySlot(batterySlot, machine);
            MachineryHelper.InitMachinery(machine, Ids.POWER_COST);
            AudioHelper.InitMetalMachine(machine);

            machine.ModifyTag(Ids.TAG_LAYERS_STR, s => s.Enable().SetString(""));
            machine.ModifyTag(Ids.TAG_STORED_UL_LONG, s => s.Enable().SetLong(0L));
            machine.ModifyTag(Ids.TAG_UPGRADES_INT, s => s.Enable().SetInt(0));
            machine.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(0L));
            machine.ModifyTag(Ids.TAG_RECIPE_STR, s => s.Enable().SetString(""));

            // Battery slot hooks: if an un-exported bottle is waiting in outSlot, auto-export once battery arrives.
            batterySlot.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                batterySlot.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) =>
                {
                    refreshUi(false);
                    if (outSlot.childItem != null && !outSlotExported)
                        DeferNextFrame(TryAutoExportOut);
                }));
            batterySlot.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                batterySlot.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi(false)));

            // Auto-pour slot hooks (only when window is open so save-load never mutates stored items).
            inSlot.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                inSlot.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((added, _, _) =>
                {
                    if (ChemicalHelper.IsNightSimulationRunning) return;
                    if (window?.handler == null || !window.handler.gameObject.activeInHierarchy) return;
                    DeferNextFrame(() => TryAutoPourIn(added));
                }));
            inSlot.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                inSlot.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi(false)));

            // Auto-export slot hooks (one-shot per player drop; save-load items marked already exported so they never auto-mix).
            outSlot.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                outSlot.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) =>
                {
                    if (ChemicalHelper.IsNightSimulationRunning) return;
                    if (window?.handler == null || !window.handler.gameObject.activeInHierarchy)
                    {
                        outSlotExported = true;
                        return;
                    }
                    outSlotExported = false;
                    DeferNextFrame(TryAutoExportOut);
                }));
            outSlot.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                outSlot.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) =>
                {
                    outSlotExported = false;
                    refreshUi(false);
                }));

            // Zero-cost when closed; when open, checks battery recharge for pending export and updates only on change.
            machine.onOneSecondItemFunc = (_, _, _) =>
            {
                if (window?.handler == null || !window.handler.gameObject.activeInHierarchy) return;
                if (outSlot.childItem != null && !outSlotExported)
                    TryAutoExportOut();
                refreshUi(false);
            };

            LiveRefreshes.Remove(machine);
            LiveRefreshes.Add(machine, () =>
            {
                refreshUi(false);
                if (outSlot.childItem != null && !outSlotExported && window?.handler != null && window.handler.gameObject.activeInHierarchy)
                    DeferNextFrame(TryAutoExportOut);
            });

            refreshUi(true);
            return machine;
        }

        private static long ComputeExportAmountUl(long bottomAmountUl, int containerFreeUl, long solventUnits)
        {
            if (bottomAmountUl <= 0L || containerFreeUl <= 0 || solventUnits <= 0L) return 0L;
            long maxBySolvent = SplitterTank.MaxRawUlForSolvent(solventUnits);
            long amt = Math.Min(bottomAmountUl, Math.Min((long)containerFreeUl, maxBySolvent));
            while (amt > 0L && SplitterTank.CalcSolventUnits(amt) > solventUnits)
                amt--;
            return amt;
        }

        private static bool TryExportBottom(GameItem machine, GameSlotInventory batterySlot, GameSlotInventory outSlot)
        {
            if (machine == null || batterySlot?.childItem == null || outSlot?.childItem == null) return false;
            GameItem outContainer = outSlot.childItem;
            if (!outContainer.IsTag(WaterHelper.LIQUID_CONTAINER_TAG)) return false;

            SplitterTank tank = SplitterTank.LoadFrom(machine);
            if (tank.Layers.Count == 0 || tank.SolventUnits <= 0L) return false;

            int outFree = WaterHelper.GetFreeCapacity(outContainer);
            if (outFree <= 0) return false;

            FluidLayer bottom = tank.Layers[0];
            long exportUl = ComputeExportAmountUl(bottom.AmountUl, outFree, tank.SolventUnits);
            if (exportUl <= 0L) return false;

            long solventCost = SplitterTank.CalcSolventUnits(exportUl);
            if (solventCost > tank.SolventUnits) return false;

            if (!PowerHelper.CanDrawPowerSource(batterySlot.childItem, Ids.POWER_COST)) return false;
            if (!PowerHelper.DrawPowerSource(batterySlot.childItem, Ids.POWER_COST)) return false;

            tank.DeductSolvent(solventCost);
            long drained = tank.DrainBottom(exportUl);
            tank.SaveTo(machine);

            int addInt = (int)Math.Min(int.MaxValue, drained);
            if (addInt > 0)
            {
                outContainer.SyncModifiedState();
                ChemicalHelper.HandleReceiveLiquidTemp(outContainer, addInt, ChemicalHelper.AMBIENT_TEMPERATURE);
                WaterHelper.AddLiquid(outContainer, bottom.LiquidId, addInt);
                outContainer.SyncModifiedState();
                WaterFeatureHelper.OnLiquidChanged(outContainer, exposeFeature: true);
                SpriteHelper.UpdateWaterContainerSprite(outContainer);
                WaterHelper.UpdateWaterBottleSound(outContainer);
            }

            AudioHelper.PourWater();
            OverlayHandler.current?.UpdateInventoryStateUI();
            return true;
        }

        private static bool TrySynthesize(GameItem machine, GameSlotInventory batterySlot)
        {
            if (machine == null || batterySlot?.childItem == null) return false;
            SplitterTank tank = SplitterTank.LoadFrom(machine);
            SplitterRecipes.Recipe r = SplitterRecipes.FindById(tank.SelectedRecipeId);
            if (r == null) return false;

            SplitterRecipes.EvalResult preview = SplitterRecipes.Evaluate(tank, r);
            if (!preview.CanRun) return false;

            if (!PowerHelper.CanDrawPowerSource(batterySlot.childItem, Ids.POWER_COST)) return false;
            if (!PowerHelper.DrawPowerSource(batterySlot.childItem, Ids.POWER_COST)) return false;

            if (!SplitterRecipes.Execute(tank, r, out _)) return false;
            tank.SaveTo(machine);

            AudioManager.Instance?.Play2("blender");
            OverlayHandler.current?.UpdateInventoryStateUI();
            return true;
        }

        // ---------- Tooltips (ModHook.OnCreateTooltipLate) ----------

        public static void OnTooltip(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null) return;

            if (IsUniversalSolvent(item))
            {
                long u = GetSolventBottleUnits(item);
                builder.AddLine(
                    Loc.T("tip_solvent_remaining", SplitterTank.FormatSolventMl(u, false), "1000 mL"),
                    ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);
                builder.AddLine(Loc.T("tip_solvent_rate"), ignoreEmpty: true, RenderHandler.ColorPalette.LightGray);
                return;
            }

            if (!IsSplitter(item)) return;

            SplitterTank t = SplitterTank.LoadFrom(item);
            builder.AddLine(
                Loc.T("tip_splitter_capacity",
                    SplitterTank.FormatVolume(t.TotalStoredUl),
                    SplitterTank.FormatCapacityLiters(t.CapacityUl),
                    t.UpgradeCount),
                ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);

            builder.AddLine(
                Loc.T("tip_splitter_solvent", SplitterTank.FormatSolventMl(t.SolventUnits, alwaysFourDecimals: false)),
                ignoreEmpty: true,
                t.SolventUnits > 0L ? RenderHandler.ColorPalette.LightGreen : RenderHandler.ColorPalette.LightOrange);

            if (t.Layers.Count > 0)
            {
                FluidLayer bottom = t.Layers[0];
                builder.AddLine(
                    Loc.T("tip_splitter_bottom", t.Layers.Count, Loc.LiquidName(bottom.LiquidId), SplitterTank.FormatVolume(bottom.AmountUl)),
                    ignoreEmpty: true, RenderHandler.ColorPalette.Yellow);
            }
            else
            {
                builder.AddLine(Loc.T("tip_splitter_empty"), ignoreEmpty: true, RenderHandler.ColorPalette.LightGray);
            }

            builder.AddLine(Loc.T("tip_splitter_upgrade_hint"), ignoreEmpty: true, RenderHandler.ColorPalette.LightGray);
            builder.AddLine(Loc.T("tip_splitter_fee_hint", Ids.POWER_COST), ignoreEmpty: true, RenderHandler.ColorPalette.LightGray);
        }

        // ---------- Reuse vanilla ChemFinisherUIManager scroll popup safely (Recipes only) ----------

        public static void OpenRecipePopup(GameItem machine, Action onChanged)
        {
            if (machine == null) return;
            activePopupRefresh = onChanged;
            if (ChemFinisherUIManager.Instance != null)
            {
                ChemFinisherUIManager.Instance.OpenUI(machine);
                return;
            }
            SplitterTank t = SplitterTank.LoadFrom(machine);
            int cur = -1;
            for (int i = 0; i < SplitterRecipes.All.Length; i++)
            {
                if (SplitterRecipes.All[i].Id == t.SelectedRecipeId) { cur = i; break; }
            }
            t.SelectedRecipeId = SplitterRecipes.All[(cur + 1) % SplitterRecipes.All.Length].Id;
            t.SaveTo(machine);
            onChanged?.Invoke();
        }

        private static TextMeshProUGUI FindHeaderTmp(ChemFinisherUIManager ui)
        {
            if (cachedHeaderTmp != null) return cachedHeaderTmp;
            if (ui?.UIPanel == null) return null;
            Transform listTf = ui.LayoutGroup != null ? ui.LayoutGroup.transform : null;
            foreach (TextMeshProUGUI t in ui.UIPanel.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (t == null) continue;
                if (listTf != null && t.transform.IsChildOf(listTf)) continue;
                if (t.GetComponentInParent<Button>() != null) continue;
                if (string.IsNullOrWhiteSpace(t.text)) continue;
                cachedHeaderTmp = t;
                savedHeaderTitle = t.text;
                return t;
            }
            return null;
        }

        internal static void RestoreHeaderIfOwned()
        {
            if (headerOwnedByUs && cachedHeaderTmp != null && !string.IsNullOrEmpty(savedHeaderTitle))
                cachedHeaderTmp.text = savedHeaderTitle;
            headerOwnedByUs = false;
            activePopupRefresh = null;
        }

        internal static bool HandlePopupOpen(ChemFinisherUIManager ui, GameItem machine)
        {
            if (ui == null || !IsSplitter(machine))
            {
                RestoreHeaderIfOwned();
                return true;
            }
            if (ui.UIPanel == null || ui.LayoutGroup == null || ui.ChemFinishElementPrefab == null)
                return true;

            ui.UIPanel.gameObject.SetActive(true);
            EmporiumAudioPlayer.Instance?.audioButton1?.Play();
            ui.currentItem = machine;

            TextMeshProUGUI header = FindHeaderTmp(ui);
            if (header != null)
            {
                if (!headerOwnedByUs) savedHeaderTitle = header.text;
                header.text = Loc.T("ui_popup_title");
                headerOwnedByUs = true;
            }

            for (int i = ui.LayoutGroup.transform.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(ui.LayoutGroup.transform.GetChild(i).gameObject);

            SplitterTank t = SplitterTank.LoadFrom(machine);

            for (int i = 0; i < SplitterRecipes.All.Length; i++)
            {
                SplitterRecipes.Recipe r = SplitterRecipes.All[i];
                GameObject go = UnityEngine.Object.Instantiate(ui.ChemFinishElementPrefab, ui.LayoutGroup.transform);
                ChemFinishElement elem = go.GetComponent<ChemFinishElement>();
                if (elem == null) continue;

                SplitterRecipes.EvalResult ev = SplitterRecipes.Evaluate(t, r);
                bool selected = t.SelectedRecipeId == r.Id;
                elem.identifier = POPUP_RECIPE_PREFIX + r.Id;
                if (elem.displayTMP != null)
                    elem.displayTMP.text = (selected ? Loc.T("ui_popup_selected_prefix") : "") + Loc.T(r.NameKey);
                if (elem.volumeTMP != null)
                    elem.volumeTMP.text = Loc.T(r.DescKey);
                if (elem.dryTMP != null)
                {
                    if (ev.CanRun)
                        elem.dryTMP.text = Loc.T("ui_popup_ready_fmt",
                            SplitterTank.FormatVolume(ev.Output1Ul),
                            Loc.LiquidName(r.PrimaryOutputId));
                    else
                        elem.dryTMP.text = string.IsNullOrEmpty(ev.FailArg)
                            ? Loc.T(ev.FailKey ?? "status_no_recipe")
                            : Loc.T(ev.FailKey, ev.FailArg);
                }
            }

            ScrollRect sr = ui.LayoutGroup.GetComponentInParent<ScrollRect>(includeInactive: true);
            if (sr != null && sr.content == ui.LayoutGroup.transform)
            {
                sr.StopMovement();
                RectTransform rt = (RectTransform)ui.LayoutGroup.transform;
                rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, 0f);
            }
            return false;
        }

        internal static bool HandlePopupSelect(ChemFinisherUIManager ui, string identifier)
        {
            if (ui?.currentItem == null || !IsSplitter(ui.currentItem)) return true;
            if (string.IsNullOrEmpty(identifier) || !identifier.StartsWith(POPUP_RECIPE_PREFIX, StringComparison.Ordinal)) return true;

            string recipeId = identifier.Substring(POPUP_RECIPE_PREFIX.Length);
            if (SplitterRecipes.FindById(recipeId) != null)
            {
                SplitterTank t = SplitterTank.LoadFrom(ui.currentItem);
                t.SelectedRecipeId = recipeId;
                t.SaveTo(ui.currentItem);
                activePopupRefresh?.Invoke();
            }
            if (ui.UIPanel != null) ui.UIPanel.SetActive(false);
            RestoreHeaderIfOwned();
            return false;
        }

        // ---------- Save-Load refresh for saved splitters & solvent bottles ----------

        public static void RefreshSavedItems()
        {
            void Touch(GameItem item)
            {
                if (item == null) return;
                if (IsSplitter(item))
                {
                    item.name = Loc.T("hypertech_fluid_splitter_name");
                    item.shortDescription = Loc.T("hypertech_fluid_splitter_desc");
                    item.flavorText = "";
                    SplitterTank t = SplitterTank.LoadFrom(item);
                    item.ModifyTag(Ids.TAG_STORED_UL_LONG, s => s.Enable().SetLong(t.TotalStoredUl), skipValidate: true);
                    item.SyncModifiedState();
                    NotifySplitterChanged(item);
                }
                else if (IsUniversalSolvent(item))
                {
                    item.name = Loc.T("universal_solvent_name");
                    item.shortDescription = Loc.T("universal_solvent_desc");
                    item.flavorText = "";
                    HookSolventInteractions(item);
                }
            }

            if (EmporiumEntry.Instance != null)
            {
                foreach (GameItem item in EmporiumEntry.Instance.GetAllItems()) Touch(item);
            }
            foreach (GameItem item in HiddenStashHelper.GetParkedItems()) Touch(item);
        }
    }
}
