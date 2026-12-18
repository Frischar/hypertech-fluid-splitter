using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    public static class SplitterMachine
    {
        private const string POPUP_PREFIX = "hfs_recipe_";

        private static readonly Color ColReady = new Color(0.55f, 0.90f, 0.55f, 1f);
        private static readonly Color ColWarn = new Color(0.95f, 0.72f, 0.40f, 1f);
        private static readonly Color ColError = new Color(0.95f, 0.45f, 0.45f, 1f);
        private static readonly Color ColSolventBar = MachineryStyle.Hex("8abfbb");
        private static readonly Color ColInfo = MachineryStyle.BODY_TEXT;

        // Weak map from live splitter GameItem -> window UI refresh delegate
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

        // ---------- Item 1: Universal Solvent (1000 mL, Level-4 CRITICAL Contraband, base value 2000) ----------

        public static GameItem CreateUniversalSolvent()
        {
            GameItem item = ItemDirectory.CreateEmptyItem(Ids.SOLVENT);
            item.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_SOLVENT);
            item.SetShape(new GridShapeBuilder().SetDataFill(2, 3));
            item.name = Loc.T("universal_solvent_name");
            item.shortDescription = Loc.T("universal_solvent_desc");
            item.flavorText = Loc.T("universal_solvent_flavor");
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
            bottle.SyncModifiedState();
            long u = bottle.GetTagReadonly(Ids.TAG_SOLVENT_UNITS_LONG).GetLong();
            if (u <= 0L && !bottle.IsTag(Ids.TAG_SOLVENT_UNITS_LONG))
                return Ids.SOLVENT_BOTTLE_UNITS;
            return Math.Max(0L, u);
        }

        // Pour a Universal Solvent bottle directly into the Splitter's dedicated solvent tank (free: 0 kJ).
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
            SplitterTank tank = SplitterTank.LoadFrom(splitter);
            return tank.FreeCapacityUl > 0L;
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

        // ---------- Item 2: Hypertech Fluid Splitter (4x4 machine, 1000 L + 200 L/upgrade, 24 kJ/op, base value 60000) ----------

        public static GameItem CreateSplitter()
        {
            GameItem machine = null;
            bool busy = false;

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

            // --- Panel 2: Stratified Multi-Fluid Tank + Separate Solvent Reserve Bar ---
            var capText = new MachineryText("", 6, HorizontalAlignmentOptions.Center, uppercase: false);
            var solventLabel = new MachineryText("", 6, HorizontalAlignmentOptions.Left, uppercase: false);
            var solventBar = new MachineryProgressBar(0f, TankVisualWidget.TANK_WIDTH).SetColor(ColSolventBar);
            var pageText = new MachineryText("", 6, HorizontalAlignmentOptions.Center, uppercase: false);
            TankVisualWidget tankWidget = null;
            MachineryStack tankStack = null;
            MachineryStack pageRow = null;
            MachineryButton pageUpBtn = null;
            MachineryButton pageDownBtn = null;

            // --- Panel 3: Pour-In & Export-Bottom I/O ---
            var inHintText = new MachineryText("", 6, HorizontalAlignmentOptions.Center, uppercase: false);
            var outInfoText = new MachineryText("", 6, HorizontalAlignmentOptions.Center, uppercase: false);
            var outStatusText = new MachineryText("", 6, HorizontalAlignmentOptions.Center, uppercase: false);
            MachineryStack ioStack = null;

            // --- Panel 4: In-Tank Chemical Synthesis ---
            var recipeNameText = new MachineryText("", 6, HorizontalAlignmentOptions.Left, uppercase: false);
            var recipeDetailText = new MachineryText("", 6, HorizontalAlignmentOptions.Left, uppercase: false);
            var recipeCostText = new MachineryText("", 6, HorizontalAlignmentOptions.Left, uppercase: false);
            var recipeStatusText = new MachineryText("", 6, HorizontalAlignmentOptions.Left, uppercase: false);
            MachineryStack recipeStack = null;

            Action refreshUi = null;

            void RunSafely(Action act)
            {
                if (machine == null || busy) return;
                busy = true;
                try
                {
                    act();
                    refreshUi?.Invoke();
                }
                finally
                {
                    busy = false;
                }
            }

            tankWidget = new TankVisualWidget(layerIdx =>
            {
                RunSafely(() =>
                {
                    SplitterTank t = SplitterTank.LoadFrom(machine);
                    if (t.MoveToBottom(layerIdx))
                    {
                        t.SaveTo(machine);
                    }
                });
            });

            pageUpBtn = new MachineryButton("^", () =>
            {
                if (machine == null) return;
                SplitterTank t = SplitterTank.LoadFrom(machine);
                tankWidget.ChangePage(1, t.Layers.Count);
                refreshUi?.Invoke();
            }, 22, 14).SetFillWidth(false);

            pageDownBtn = new MachineryButton("v", () =>
            {
                if (machine == null) return;
                SplitterTank t = SplitterTank.LoadFrom(machine);
                tankWidget.ChangePage(-1, t.Layers.Count);
                refreshUi?.Invoke();
            }, 22, 14).SetFillWidth(false);

            pageRow = MachineryStack.Horizontal(pageDownBtn, pageText, pageUpBtn).SetAlign(MachineryStack.Align.Center);

            tankStack = MachineryStack.Vertical(capText, tankWidget, pageRow, solventLabel, solventBar)
                .SetAlign(MachineryStack.Align.Center);

            var pourBtn = new MachineryButton(Loc.T("ui_btn_pour"), () =>
            {
                RunSafely(() =>
                {
                    GameItem src = inSlot.childItem;
                    if (src == null) return;
                    if (IsUniversalSolvent(src))
                        PourSolventBottleIntoSplitter(src, machine);
                    else if (src.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                        PourContainerIntoSplitter(src, machine);
                });
            }, 64, 16).SetFillWidth(false);

            var exportBtn = new MachineryButton(Loc.T("ui_btn_export"), () =>
            {
                RunSafely(() => TryExportBottom(machine, batterySlot, outSlot));
            }, 64, 16).SetFillWidth(false);

            ioStack = MachineryStack.Vertical(
                MachineHelper.WrapInIntake(inSlot),
                pourBtn,
                inHintText,
                MachineHelper.WrapInIntake(outSlot),
                exportBtn,
                outInfoText,
                outStatusText
            ).SetAlign(MachineryStack.Align.Center);

            var selectRecipeBtn = new MachineryButton(Loc.T("ui_btn_select_recipe"), () =>
            {
                if (machine == null) return;
                OpenRecipePopup(machine, refreshUi);
            }, 116, 16).SetFillWidth(false);

            var synthBtn = new MachineryButton(Loc.T("ui_btn_synthesize"), () =>
            {
                RunSafely(() => TrySynthesize(machine, batterySlot));
            }, 116, 16).SetFillWidth(false);

            recipeStack = MachineryStack.Vertical(
                selectRecipeBtn,
                recipeNameText,
                recipeDetailText,
                recipeCostText,
                recipeStatusText,
                synthBtn
            ).SetAlign(MachineryStack.Align.Start);

            refreshUi = () =>
            {
                if (machine == null || ChemicalHelper.IsNightSimulationRunning) return;

                SplitterTank t = SplitterTank.LoadFrom(machine);

                // 1) Tank header, visual layers, pagination, and solvent bar
                capText.SetText(Loc.T("ui_tank_cap_fmt",
                    SplitterTank.FormatVolume(t.TotalStoredUl),
                    SplitterTank.FormatCapacityLiters(t.CapacityUl),
                    t.Layers.Count));

                tankWidget.Refresh(t);

                bool needPaging = t.Layers.Count > TankVisualWidget.MAX_VISIBLE;
                pageDownBtn.SetHidden(!needPaging);
                pageUpBtn.SetHidden(!needPaging);
                if (needPaging)
                {
                    int startNum = tankWidget.PageOffset + 1;
                    int endNum = Math.Min(t.Layers.Count, tankWidget.PageOffset + TankVisualWidget.MAX_VISIBLE);
                    pageText.SetText(Loc.T("ui_tank_page_fmt", startNum, endNum, t.Layers.Count));
                    pageDownBtn.SetDisabled(tankWidget.PageOffset <= 0);
                    pageUpBtn.SetDisabled(tankWidget.PageOffset + TankVisualWidget.MAX_VISIBLE >= t.Layers.Count);
                }
                else
                {
                    pageText.SetText("");
                }

                solventLabel.SetText(Loc.T("ui_solvent_fmt", SplitterTank.FormatSolventMl(t.SolventUnits, alwaysFourDecimals: false)));
                float barFill = t.SolventUnits <= 0L
                    ? 0f
                    : Mathf.Clamp01((float)((double)t.SolventUnits / (double)Ids.SOLVENT_BOTTLE_UNITS));
                solventBar.SetValue(barFill);

                // 2) Pour-in status
                GameItem inItem = inSlot.childItem;
                if (inItem == null)
                {
                    inHintText.SetText(Loc.T("ui_in_hint_free"));
                    inHintText.SetColor(ColInfo);
                    pourBtn.SetDisabled(true);
                }
                else if (IsUniversalSolvent(inItem))
                {
                    long u = GetSolventBottleUnits(inItem);
                    inHintText.SetText(Loc.T("ui_in_solvent_ready", SplitterTank.FormatSolventMl(u, false)));
                    inHintText.SetColor(ColReady);
                    pourBtn.SetDisabled(u <= 0L);
                }
                else if (inItem.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                {
                    int vol = WaterHelper.GetTotalVolume(inItem);
                    if (vol <= 0)
                    {
                        inHintText.SetText(Loc.T("ui_in_empty"));
                        inHintText.SetColor(ColWarn);
                        pourBtn.SetDisabled(true);
                    }
                    else if (t.FreeCapacityUl <= 0L)
                    {
                        inHintText.SetText(Loc.T("status_tank_full"));
                        inHintText.SetColor(ColError);
                        pourBtn.SetDisabled(true);
                    }
                    else
                    {
                        long canPour = Math.Min(vol, t.FreeCapacityUl);
                        inHintText.SetText(Loc.T("ui_in_liquid_ready", SplitterTank.FormatVolume(canPour)));
                        inHintText.SetColor(ColReady);
                        pourBtn.SetDisabled(false);
                    }
                }
                else
                {
                    inHintText.SetText(Loc.T("ui_in_hint_free"));
                    inHintText.SetColor(ColInfo);
                    pourBtn.SetDisabled(true);
                }

                // 3) Export bottom layer preview & status
                bool hasPower = batterySlot.childItem != null && PowerHelper.CanDrawPowerSource(batterySlot.childItem, Ids.POWER_COST);
                if (t.Layers.Count == 0)
                {
                    outInfoText.SetText(Loc.T("ui_out_no_layer"));
                    outInfoText.SetColor(ColInfo);
                    outStatusText.SetText("");
                    exportBtn.SetDisabled(true);
                }
                else
                {
                    FluidLayer bottom = t.Layers[0];
                    string bName = Loc.LiquidName(bottom.LiquidId);
                    GameItem outItem = outSlot.childItem;
                    if (outItem == null)
                    {
                        outInfoText.SetText(Loc.T("ui_out_bottom_fmt", bName, SplitterTank.FormatVolume(bottom.AmountUl)));
                        outInfoText.SetColor(ColInfo);
                        outStatusText.SetText(Loc.T("ui_out_need_container"));
                        outStatusText.SetColor(ColWarn);
                        exportBtn.SetDisabled(true);
                    }
                    else
                    {
                        int outFree = WaterHelper.GetFreeCapacity(outItem);
                        if (outFree <= 0)
                        {
                            outInfoText.SetText(Loc.T("ui_out_bottom_fmt", bName, SplitterTank.FormatVolume(bottom.AmountUl)));
                            outInfoText.SetColor(ColInfo);
                            outStatusText.SetText(Loc.T("ui_out_container_full"));
                            outStatusText.SetColor(ColError);
                            exportBtn.SetDisabled(true);
                        }
                        else if (t.SolventUnits <= 0L)
                        {
                            outInfoText.SetText(Loc.T("ui_out_bottom_fmt", bName, SplitterTank.FormatVolume(bottom.AmountUl)));
                            outInfoText.SetColor(ColInfo);
                            outStatusText.SetText(Loc.T("status_no_solvent"));
                            outStatusText.SetColor(ColError);
                            exportBtn.SetDisabled(true);
                        }
                        else
                        {
                            long exportUl = ComputeExportAmountUl(bottom.AmountUl, outFree, t.SolventUnits);
                            long solvCost = SplitterTank.CalcSolventUnits(exportUl);
                            outInfoText.SetText(Loc.T("ui_out_plan_fmt",
                                bName,
                                SplitterTank.FormatVolume(exportUl),
                                SplitterTank.FormatSolventMl(solvCost, alwaysFourDecimals: solvCost < 100L)));
                            outInfoText.SetColor(ColInfo);
                            if (exportUl <= 0L)
                            {
                                outStatusText.SetText(Loc.T("status_no_solvent"));
                                outStatusText.SetColor(ColError);
                                exportBtn.SetDisabled(true);
                            }
                            else if (!hasPower)
                            {
                                outStatusText.SetText(Loc.T("status_no_power", Ids.POWER_COST));
                                outStatusText.SetColor(ColError);
                                exportBtn.SetDisabled(true);
                            }
                            else
                            {
                                outStatusText.SetText(Loc.T("ui_out_ready_fmt", Ids.POWER_COST));
                                outStatusText.SetColor(ColReady);
                                exportBtn.SetDisabled(false);
                            }
                        }
                    }
                }

                // 4) In-tank recipe preview & status
                SplitterRecipes.Recipe r = SplitterRecipes.FindById(t.SelectedRecipeId);
                if (r == null)
                {
                    recipeNameText.SetText(Loc.T("ui_recipe_none"));
                    recipeNameText.SetColor(ColInfo);
                    recipeDetailText.SetText(Loc.T("ui_recipe_pick_hint"));
                    recipeDetailText.SetColor(ColInfo);
                    recipeCostText.SetText("");
                    recipeStatusText.SetText("");
                    synthBtn.SetDisabled(true);
                }
                else
                {
                    recipeNameText.SetText(Loc.T(r.NameKey));
                    recipeNameText.SetColor(MachineryStyle.VALUE_TEXT);
                    recipeDetailText.SetText(Loc.T(r.DescKey));
                    recipeDetailText.SetColor(ColInfo);

                    SplitterRecipes.EvalResult ev = SplitterRecipes.Evaluate(t, r);
                    if (!ev.CanRun)
                    {
                        recipeCostText.SetText("");
                        string msg = string.IsNullOrEmpty(ev.FailArg)
                            ? Loc.T(ev.FailKey ?? "status_no_recipe")
                            : Loc.T(ev.FailKey, ev.FailArg);
                        recipeStatusText.SetText(msg);
                        recipeStatusText.SetColor(ColError);
                        synthBtn.SetDisabled(true);
                    }
                    else
                    {
                        recipeCostText.SetText(Loc.T("ui_recipe_plan_fmt",
                            SplitterTank.FormatVolume(ev.RawTotalUl),
                            Loc.LiquidName(r.PrimaryOutputId),
                            SplitterTank.FormatVolume(ev.Output1Ul),
                            SplitterTank.FormatSolventMl(ev.SolventCostUnits, alwaysFourDecimals: ev.SolventCostUnits < 100L),
                            Ids.POWER_COST));
                        recipeCostText.SetColor(ColInfo);

                        if (!hasPower)
                        {
                            recipeStatusText.SetText(Loc.T("status_no_power", Ids.POWER_COST));
                            recipeStatusText.SetColor(ColError);
                            synthBtn.SetDisabled(true);
                        }
                        else if (ev.LowCatalystRatio)
                        {
                            recipeStatusText.SetText(Loc.T("status_low_catalyst",
                                ev.CatalystRatio.ToString("0.0"),
                                Math.Round(ev.EffectiveYield * 100.0, 1).ToString("0.#")));
                            recipeStatusText.SetColor(ColWarn);
                            synthBtn.SetDisabled(false);
                        }
                        else if (ev.LimitedBySolvent)
                        {
                            recipeStatusText.SetText(Loc.T("status_partial_solvent"));
                            recipeStatusText.SetColor(ColWarn);
                            synthBtn.SetDisabled(false);
                        }
                        else
                        {
                            recipeStatusText.SetText(Loc.T("status_ready_synth"));
                            recipeStatusText.SetColor(ColReady);
                            synthBtn.SetDisabled(false);
                        }
                    }
                }

                tankStack?.Validate();
                ioStack?.Validate();
                recipeStack?.Validate();
            };

            PixelWindow window = MachineHelper.CreateMachineryWindow(true,
                MachineHelper.PowerPanel(batterySlot),
                MachineHelper.Panel(Loc.T("ui_panel_tank"), tankStack, "tank"),
                MachineHelper.Panel(Loc.T("ui_panel_io"), ioStack, "io"),
                MachineHelper.Panel(Loc.T("ui_panel_recipe"), recipeStack, "recipe"));

            machine = ItemDirectory.CreateEmptyItem(Ids.SPLITTER);
            machine.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_SPLITTER);
            machine.SetShape(new GridShapeBuilder().SetDataFill(4, 4));
            machine.SetContentWindow(window);
            machine.name = Loc.T("hypertech_fluid_splitter_name");
            machine.shortDescription = Loc.T("hypertech_fluid_splitter_desc");
            machine.flavorText = Loc.T("hypertech_fluid_splitter_flavor");
            machine.unitValue = Ids.SPLITTER_VALUE;
            machine.SetGameItemType(TypeHelper.MACHINE);
            machine.EnableTag(ContainerHelper.CONTAINER_TAG);
            machine.EnableTag("manufacture");
            machine.EnableTag(Ids.TAG_SPLITTER);
            MachineHelper.SetupBatterySlot(batterySlot, machine);
            MachineryHelper.InitMachinery(machine, Ids.POWER_COST);
            AudioHelper.InitMetalMachine(machine);

            // Initialize clean default tags
            machine.ModifyTag(Ids.TAG_LAYERS_STR, s => s.Enable().SetString(""));
            machine.ModifyTag(Ids.TAG_UPGRADES_INT, s => s.Enable().SetInt(0));
            machine.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(0L));
            machine.ModifyTag(Ids.TAG_RECIPE_STR, s => s.Enable().SetString(""));

            void AttachSlotRefresh(GameInventory inv)
            {
                if (inv == null) return;
                inv.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi()));
                inv.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi()));
            }
            AttachSlotRefresh(batterySlot);
            AttachSlotRefresh(inSlot);
            AttachSlotRefresh(outSlot);

            machine.onOneSecondItemFunc = (_, _, _) => refreshUi();

            LiveRefreshes.Remove(machine);
            LiveRefreshes.Add(machine, refreshUi);

            refreshUi();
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

        // ---------- Reuse vanilla ChemFinisherUIManager scroll popup safely ----------

        public static void OpenRecipePopup(GameItem machine, Action onChanged)
        {
            if (machine == null) return;
            activePopupRefresh = onChanged;
            if (ChemFinisherUIManager.Instance != null)
            {
                ChemFinisherUIManager.Instance.OpenUI(machine);
                return;
            }
            // Fallback cycle if popup singleton unavailable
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
                elem.identifier = POPUP_PREFIX + r.Id;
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
            if (string.IsNullOrEmpty(identifier) || !identifier.StartsWith(POPUP_PREFIX)) return true;

            string recipeId = identifier.Substring(POPUP_PREFIX.Length);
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
                    item.flavorText = Loc.T("hypertech_fluid_splitter_flavor");
                    NotifySplitterChanged(item);
                }
                else if (IsUniversalSolvent(item))
                {
                    item.name = Loc.T("universal_solvent_name");
                    item.shortDescription = Loc.T("universal_solvent_desc");
                    item.flavorText = Loc.T("universal_solvent_flavor");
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
