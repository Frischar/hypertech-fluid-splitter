using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    public static class SplitterMachine
    {
        private const string POPUP_ENTRY_PREFIX = "hfs_entry_";
        private const string POPUP_GROUP_PREFIX = "group:"; // 分组标题行：点了只展开或收起，不算选中

        private static readonly Color ColReady = new Color(0.55f, 0.90f, 0.55f, 1f);
        private static readonly Color ColWarn = new Color(0.95f, 0.72f, 0.40f, 1f);
        private static readonly Color ColError = new Color(0.95f, 0.45f, 0.45f, 1f);
        private static readonly Color ColSolventBar = MachineryStyle.Hex("8abfbb");
        private static readonly Color ColBottom = MachineryStyle.Hex("e0d09b");
        private static readonly Color ColHover = new Color(0.72f, 0.92f, 0.96f, 1f);
        private static readonly Color ColInfo = MachineryStyle.BODY_TEXT;

        // 合成页预览：最多 6 行（原料 + 催化剂 + 产物）
        private const int SYNTH_ROWS = 6;
        private const int SYNTH_ROW_Y = 81;
        private const int SYNTH_ROW_STEP = 11;

        // 销毁要点两次：第一次进入待确认，这么多秒内再点一次才执行
        private const float DESTROY_CONFIRM_SECONDS = 3f;
        // 两次点击至少隔这么久，连点两下不算确认
        private const float DESTROY_MIN_GAP_SECONDS = 0.35f;

        private static readonly ConditionalWeakTable<GameItem, Action> LiveRefreshes =
            new ConditionalWeakTable<GameItem, Action>();

        private static string popupTitle;
        private static List<PopupEntry> popupEntries;
        private static Func<List<PopupEntry>> popupRebuild; // 展开、收起后重新列一遍；没有分组的弹窗为空
        private static readonly HashSet<string> openGroups = new HashSet<string>();
        private static Action<string> popupSelect;
        private static TextMeshProUGUI cachedHeaderTmp;
        private static string savedHeaderTitle;
        private static bool headerOwnedByUs;

        public static void RegisterItems(ModItemDirectory dir)
        {
            if (dir == null) return;
            dir.Add(Ids.SPLITTER, CreateSplitter);
            dir.Add(Ids.SOLVENT, CreateUniversalSolvent);
            dir.Add(Ids.LOSSLESS_MODULE, CreateLosslessModule);
        }

        public static bool IsSplitter(GameItem item) =>
            item != null && (item.identifier == Ids.SPLITTER || item.IsTag(Ids.TAG_SPLITTER));

        public static bool IsUniversalSolvent(GameItem item) =>
            item != null && (item.identifier == Ids.SOLVENT || item.IsTag(Ids.TAG_SOLVENT));

        public static bool IsLosslessModule(GameItem item) =>
            item != null && (item.identifier == Ids.LOSSLESS_MODULE || item.IsTag(Ids.TAG_LOSSLESS_MODULE));

        public static void NotifySplitterChanged(GameItem splitter)
        {
            if (splitter == null) return;
            if (LiveRefreshes.TryGetValue(splitter, out Action refresh))
            {
                try { refresh?.Invoke(); } catch { }
            }
        }

        // Safely defer inSlot auto-pour (especially solvent bottle Destroy) by 1 frame
        // so GameSlotInventory.AddItem finishes onSlotAddItemLateFunc / drag cleanup first.
        private static void DeferNextFrame(Action act)
        {
            if (act == null) return;
            // 协程交给模组加载器托管：在游戏自己的组件上启动会被模组扫描判为 threads 而拒绝启用
            if (ModHelper.StartCoroutine(Ids.MOD, RunAfterFrame(act)) == null) act();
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
            item.unitValue = Settings.Price(Ids.SOLVENT_VALUE);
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
            // 装了无损模组就用不到溶剂了，不让玩家白倒一瓶
            if (SplitterTank.IsLosslessFast(target)) return false;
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
            if (!IsUniversalSolvent(bottle) || !IsSplitter(splitter) || SplitterTank.IsLosslessFast(splitter)) return false;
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

        // ---------- 无损液滴分离模组：拖到分流器上安装，每台一次，此后导出与合成不再消耗溶剂 ----------

        public static GameItem CreateLosslessModule()
        {
            GameItem item = ItemDirectory.CreateEmptyItem(Ids.LOSSLESS_MODULE);
            item.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_LOSSLESS_MODULE);
            item.SetShape(new GridShapeBuilder().SetDataFill(2, 2));
            item.name = Loc.T("lossless_module_name");
            item.shortDescription = Loc.T("lossless_module_desc");
            item.flavorText = "";
            item.unitValue = Settings.Price(Ids.LOSSLESS_MODULE_VALUE);
            item.SetGameItemType(TypeHelper.MATERIAL);
            item.EnableTag(Ids.TAG_LOSSLESS_MODULE);
            AudioHelper.InitModule(item);
            HookLosslessModuleInteractions(item);
            return item;
        }

        public static void HookLosslessModuleInteractions(GameItem item)
        {
            if (!IsLosslessModule(item)) return;
            item.maySelectSlotItemFunc = (s, _, _) => GeneralHelper.IsItemOwned(s);
            item.canSelectSlotItemFunc = (s, _, _) => GeneralHelper.IsItemOwned(s);
            item.mayThisTargetItemFunc = CanInstallLosslessModule;
            item.canThisTargetItemFunc = CanInstallLosslessModule;
            item.onThisTargetItemFunc = InstallLosslessModule;
        }

        private static bool CanInstallLosslessModule(GameItem source, GameItem target)
        {
            if (!IsLosslessModule(source) || !IsSplitter(target)) return false;
            if (!GeneralHelper.IsItemOwned(source) || !GeneralHelper.IsItemOwned(target)) return false;
            return !SplitterTank.IsLosslessFast(target);
        }

        private static void InstallLosslessModule(GameItem source, GameItem target)
        {
            if (!CanInstallLosslessModule(source, target)) return;

            SplitterTank tank = SplitterTank.LoadFrom(target);
            tank.Lossless = true;
            tank.SaveTo(target);

            target.unitValue += source.unitValue;
            source.Destroy();
            EmporiumAudioPlayer.Instance?.ratchet?.Play();
            target.Validate();

            NotifySplitterChanged(target);
            OverlayHandler.current?.UpdateInventoryStateUI();
        }

        // ---------- Item 2: Hypertech Fluid Splitter (minimal single-page 3-panel window, zero tutorial prose) ----------

        public static GameItem CreateSplitter()
        {
            GameItem machine = null;
            PixelWindow window = null;
            MachineryPanel[] panels = null;
            int fittedTab = -1; // 窗口尺寸目前贴合的是哪一页
            bool busy = false;
            string lastStateSig = null;
            float lastSolventFill = -1f;
            string defaultInspectText = "";
            Color defaultInspectColor = ColInfo;

            var batterySlot = new GameSlotInventory();
            var inSlot = new GameSlotInventory();
            var outSlot = new GameSlotInventory();

            inSlot.mayInventoryAddItemFunc = (item, _) =>
                item != null && GeneralHelper.IsItemOwned(item)
                && (item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG)
                    || (IsUniversalSolvent(item) && !SplitterTank.IsLosslessFast(machine)));
            inSlot.SetBackgroundFadeSprite("Items/water_container4", "xl");
            inSlot.slotPriorityFunc = (_, _, _) => 5;

            outSlot.mayInventoryAddItemFunc = (item, _) =>
                item != null && GeneralHelper.IsItemOwned(item)
                && item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);
            outSlot.SetBackgroundFadeSprite("Items/water_container4", "xl");
            outSlot.slotPriorityFunc = (_, _, _) => 4;

            // --- 储罐列：分页 + 滚轮的分层色块 ---
            const int TANK_W = TankVisualWidget.TANK_WIDTH; // 128
            var capText = new StaticLabelWidget(TANK_W, 10, 6, HorizontalAlignmentOptions.Center);
            var inspectText = new StaticLabelWidget(TANK_W, 10, 6, HorizontalAlignmentOptions.Center);
            var pageText = new StaticLabelWidget(80, 14, 6, HorizontalAlignmentOptions.Center);
            TankVisualWidget tankWidget = null;
            string tankFilter = "";
            string tankFilterSnap = "";

            // --- 倒入、导出两个槽位常驻，导出页与调配页共用同一个导出槽 ---
            const int IO_COL_W = 86;
            var inHeaderText = new StaticLabelWidget(IO_COL_W, 10, 6, HorizontalAlignmentOptions.Center);
            var inStatusText = new StaticLabelWidget(IO_COL_W, 10, 6, HorizontalAlignmentOptions.Center);
            var outHeaderText = new StaticLabelWidget(IO_COL_W, 10, 6, HorizontalAlignmentOptions.Center);
            var solventLabel = new StaticLabelWidget(IO_COL_W * 2 + 8, 10, 6, HorizontalAlignmentOptions.Left);
            var solventBar = new MachineryProgressBar(0f, IO_COL_W * 2 + 8).SetColor(ColSolventBar);
            inHeaderText.Set(Loc.T("ui_slot_in"), MachineryStyle.VALUE_TEXT);
            outHeaderText.Set(Loc.T("ui_slot_out"), MachineryStyle.VALUE_TEXT);

            // --- 操作列（第四列）：导出 / 调配 / 合成三页，三页一样高 ---
            const int OP_W = IO_COL_W * 2 + 8; // 180
            // 三页一样高，按最高的调配页来，切换标签页时窗口不会忽高忽低
            const int OP_H = 196;

            Action<bool> refreshUi = null;
            bool opened = false; // 窗口打开过才刷新调配页，避免游戏启动阶段过早读取液体名称

            // 导出页状态：exportMax 为真时跟着上限走，否则用玩家选定的量
            bool exportMax = true;
            long exportWantUl = 0L;
            long exportLimitUl = 0L;
            bool exportMaxSnap = true;
            long exportWantSnap = 0L;

            // 销毁组状态（导出页下半）：和导出组各管各的，上限只看底层的量和溶剂，不管导出容器
            bool destroyMax = true;
            long destroyWantUl = 0L;
            long destroyLimitUl = 0L;
            bool destroyMaxSnap = true;
            long destroyWantSnap = 0L;
            long destroyPlanUl = 0L;          // 界面上现在要销毁的量
            string destroyPlanLiquid = null;  // 界面上现在要销毁的液体
            bool destroyArmed = false;        // 第一次点过，等着再点一次确认
            float destroyArmedAt = -1f;
            long destroyArmedUl = 0L;         // 待确认时记下的量和液体，变了就取消确认
            string destroyArmedLiquid = null;
            string destroyBtnLabel = "";

            // 合成页状态：synthMax 为真时跟着上限走，否则用玩家填的产量（主产物）
            bool synthMax = true;
            long synthWantUl = 0L;
            long synthLimitUl = 0L;
            bool synthMaxSnap = true;
            long synthWantSnap = 0L;
            string synthRecipeShown = null;

            // 调配页状态：mixSnap 是输入框开始编辑时的快照，输入过程始终从快照推算
            MixRecipe mix = null;
            MixRecipe mixSnap = null;
            string mixRawLoaded = null;
            int mixRev = 0;
            bool renaming = false;
            float renameEndedAt = -1f;
            InputWidget renameInput = null;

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

            // Auto-pour on drop into inSlot only (free, 0 kJ, 0 solvent). Export is strictly manual.
            void TryAutoPourIn(GameItem expected)
            {
                if (machine == null || busy || ChemicalHelper.IsNightSimulationRunning) return;
                GameItem src = inSlot.childItem;
                if (src == null || (expected != null && src != expected)) return;

                RunSafely(() =>
                {
                    GameItem cur = inSlot.childItem;
                    if (cur == null) return;
                    if (IsUniversalSolvent(cur))
                        PourSolventBottleIntoSplitter(cur, machine);
                    else if (cur.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                        PourContainerIntoSplitter(cur, machine);
                });
            }

            void EnsureMix()
            {
                string raw = machine.GetTagReadonly(Ids.TAG_MIX_STR).GetString() ?? "";
                if (mix != null && (mixSnap != null || string.Equals(raw, mixRawLoaded, StringComparison.Ordinal))) return;
                mix = MixRecipe.Parse(raw) ?? MixPresets.CreateDefault();
                mixRawLoaded = raw;
                mixRev++;
            }

            void SaveMix()
            {
                string raw = mix.Serialize();
                machine.ModifyTag(Ids.TAG_MIX_STR, s => s.Enable().SetString(raw), skipValidate: true);
                machine.SyncModifiedState();
                mixRawLoaded = raw;
            }

            void BeginMixEdit()
            {
                if (machine == null) return;
                EnsureMix();
                mixSnap = mix.Clone();
            }

            void CancelMixEdit()
            {
                if (mixSnap == null) return;
                mix = mixSnap;
                mixSnap = null;
                mixRev++;
                refreshUi?.Invoke(true);
            }

            // name 为 null 表示不改
            void EndRename(string name)
            {
                if (!renaming) return;
                renaming = false;
                renameEndedAt = Time.unscaledTime;
                if (name != null && machine != null) MixPresets.Rename(mix.PresetKey, machine, name);
                mixRev++;
                // 窗口关闭时也会走到这里，那时不能切换控件显隐，留到下次打开再刷新
                if (renameInput.handler != null && renameInput.handler.gameObject.activeInHierarchy) refreshUi?.Invoke(true);
            }

            void EditMix(Action<MixRecipe> change, bool commit, bool partsChanged = true)
            {
                if (machine == null) return;
                EnsureMix();
                MixRecipe next = (mixSnap ?? mix).Clone();
                change(next);
                if (partsChanged) next.Modified = true;
                mix = next;
                mixRev++;
                if (commit)
                {
                    mixSnap = null;
                    SaveMix();
                }
                refreshUi?.Invoke(true);
            }

            tankWidget = new TankVisualWidget(
                onLayerClicked: layerIdx =>
                {
                    RunSafely(() =>
                    {
                        SplitterTank t = SplitterTank.LoadFrom(machine);
                        if (t.MoveToBottom(layerIdx)) t.SaveTo(machine);
                        // 选好了就清掉搜索，让它在整罐里沉底
                        tankFilter = "";
                        tankWidget.ResetToBottom();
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
                if (tankWidget.ScrollBy(-TankVisualWidget.PAGE_SIZE, tankWidget.ViewCount))
                    refreshUi?.Invoke(true);
            }, 20, 14).SetFillWidth(false);

            var pageNextBtn = new MachineryButton(">", () =>
            {
                if (machine == null) return;
                if (tankWidget.ScrollBy(TankVisualWidget.PAGE_SIZE, tankWidget.ViewCount))
                    refreshUi?.Invoke(true);
            }, 20, 14).SetFillWidth(false);

            var pageRow = new MachineryStack(vertical: false, gap: 4)
                .Add(pagePrevBtn)
                .Add(pageText)
                .Add(pageNextBtn)
                .SetAlign(MachineryStack.Align.Center);

            // 按名字搜液体：边打边筛，下面只剩名字对得上的
            void SetTankFilter(string text)
            {
                tankFilter = (text ?? "").Trim();
                tankWidget.ResetToBottom();
                refreshUi?.Invoke(true);
            }

            var searchInput = new InputWidget(TANK_W, 16, 7, "", 0, 20, null,
                onBegin: () => tankFilterSnap = tankFilter,
                onLive: SetTankFilter,
                onCommit: SetTankFilter,
                onCancel: () => SetTankFilter(tankFilterSnap))
                .SetPlaceholder(Loc.T("ui_tank_search"));

            var tankCol = new MachineryStack(vertical: true, gap: 3)
                .Add(searchInput)
                .Add(capText)
                .Add(tankWidget)
                .Add(inspectText)
                .Add(pageRow)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            // 倒入、导出左右并排。槽位顺序必须保持「电池、倒入、导出」，旧存档按这个顺序还原槽里的物品。
            // SetStretch 指向文字，是为了不让原版把多余的高度全塞给槽位、把槽位拉长。
            var inCol = new MachineryStack(vertical: true, gap: 3)
                .Add(inHeaderText)
                .Add(MachineHelper.WrapInIntake(inSlot))
                .Add(inStatusText)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start)
                .SetStretch(inStatusText);

            var outCol = new MachineryStack(vertical: true, gap: 3)
                .Add(outHeaderText)
                .Add(MachineHelper.WrapInIntake(outSlot))
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start)
                .SetStretch(outHeaderText);

            var ioRow = new MachineryStack(vertical: false, gap: 8)
                .Add(inCol)
                .Add(outCol)
                .SetAlign(MachineryStack.Align.Start)
                .SetMainAlign(MachineryStack.Align.Center);

            // ---------- 导出页 ----------
            void SetExportWant(double ml)
            {
                exportMax = false;
                exportWantUl = MlToUl(ml);
                refreshUi?.Invoke(true);
            }

            var exportInput = new NumberInputWidget(116, 18, 7, "mL", 12,
                onBegin: () => { exportMaxSnap = exportMax; exportWantSnap = exportWantUl; },
                onLive: SetExportWant,
                onCommit: SetExportWant,
                onCancel: () =>
                {
                    exportMax = exportMaxSnap;
                    exportWantUl = exportWantSnap;
                    refreshUi?.Invoke(true);
                });
            var exportMaxBtn = new MachineryButton(Loc.T("ui_btn_max"), () =>
            {
                exportMax = true;
                refreshUi?.Invoke(true);
            }, 60, 18).SetFillWidth(false);
            var exportSlider = new MachinerySlider(1f, OP_W).SetFillWidth(false);
            exportSlider.onChanged = v =>
            {
                exportMax = v >= 0.9999f;
                exportWantUl = exportMax ? exportLimitUl : SnapAmount((long)(exportLimitUl * (double)v), exportLimitUl);
                refreshUi?.Invoke(true);
            };
            var exportLimitText = new StaticLabelWidget(64, 10, 6, HorizontalAlignmentOptions.Left);
            var outStatusText = new StaticLabelWidget(114, 10, 6, HorizontalAlignmentOptions.Right);
            var exportBtn = new MachineryButton(Loc.T("ui_btn_export"), () =>
            {
                RunSafely(() => TryExportBottom(machine, batterySlot, outSlot, exportMax ? long.MaxValue : exportWantUl));
            }, OP_W, 16).SetFillWidth(false);

            // ---------- 导出页下半：销毁底层 ----------
            void SetDestroyWant(double ml)
            {
                destroyMax = false;
                destroyWantUl = MlToUl(ml);
                refreshUi?.Invoke(true);
            }

            var destroyAmountLabel = new StaticLabelWidget(26, 18, 6, HorizontalAlignmentOptions.Left);
            destroyAmountLabel.Set(Loc.T("ui_destroy_amount"), MachineryStyle.VALUE_TEXT);
            var destroyInput = new NumberInputWidget(88, 18, 7, "mL", 12,
                onBegin: () => { destroyMaxSnap = destroyMax; destroyWantSnap = destroyWantUl; },
                onLive: SetDestroyWant,
                onCommit: SetDestroyWant,
                onCancel: () =>
                {
                    destroyMax = destroyMaxSnap;
                    destroyWantUl = destroyWantSnap;
                    refreshUi?.Invoke(true);
                });
            var destroyMaxBtn = new MachineryButton(Loc.T("ui_btn_max"), () =>
            {
                destroyMax = true;
                refreshUi?.Invoke(true);
            }, 60, 18).SetFillWidth(false);
            var destroySlider = new MachinerySlider(1f, OP_W).SetFillWidth(false);
            destroySlider.onChanged = v =>
            {
                destroyMax = v >= 0.9999f;
                destroyWantUl = destroyMax ? destroyLimitUl : SnapAmount((long)(destroyLimitUl * (double)v), destroyLimitUl);
                refreshUi?.Invoke(true);
            };
            var destroyLimitText = new StaticLabelWidget(64, 10, 6, HorizontalAlignmentOptions.Left);
            var destroyStatusText = new StaticLabelWidget(114, 10, 6, HorizontalAlignmentOptions.Right);
            destroyBtnLabel = Loc.T("ui_btn_destroy");
            MachineryButton destroyBtn = null;
            destroyBtn = new MachineryButton(destroyBtnLabel, () => OnDestroyClicked(), OP_W, 16);
            destroyBtn.SetFillWidth(false);

            void SetDestroyArmed(bool on)
            {
                destroyArmed = on;
                destroyArmedAt = on ? Time.unscaledTime : -1f;
                destroyArmedUl = on ? destroyPlanUl : 0L;
                destroyArmedLiquid = on ? destroyPlanLiquid : null;
                string label = Loc.T(on ? "ui_btn_destroy_confirm" : "ui_btn_destroy");
                if (!string.Equals(label, destroyBtnLabel, StringComparison.Ordinal))
                {
                    destroyBtnLabel = label;
                    destroyBtn.SetText(label);
                }
            }

            // 第一次点只进入待确认；待确认期间再点一次才销毁
            void OnDestroyClicked()
            {
                if (machine == null || busy) return;
                float now = Time.unscaledTime;
                float since = now - destroyArmedAt;
                // 连点太快的第二下不算确认，也不重新计时
                if (destroyArmed && since < DESTROY_MIN_GAP_SECONDS) return;
                bool confirmed = destroyArmed
                    && since <= DESTROY_CONFIRM_SECONDS
                    && destroyPlanUl > 0L
                    && destroyPlanUl == destroyArmedUl
                    && string.Equals(destroyPlanLiquid, destroyArmedLiquid, StringComparison.Ordinal);
                if (!confirmed)
                {
                    SetDestroyArmed(destroyPlanUl > 0L);
                    return;
                }
                string liquidId = destroyArmedLiquid;
                long want = destroyMax ? long.MaxValue : destroyWantUl;
                SetDestroyArmed(false);
                RunSafely(() => TryDestroyBottom(machine, batterySlot, liquidId, want));
            }

            var exportPage = new FixedPage(OP_W, OP_H)
                .Add(exportInput, 0, 2)
                .Add(exportMaxBtn, 120, 2)
                .Add(exportSlider, 0, 25)
                .Add(exportLimitText, 0, 36)
                .Add(outStatusText, 66, 36)
                .Add(exportBtn, 0, 50)
                .Add(destroyAmountLabel, 0, 74)
                .Add(destroyInput, 28, 74)
                .Add(destroyMaxBtn, 120, 74)
                .Add(destroySlider, 0, 97)
                .Add(destroyLimitText, 0, 108)
                .Add(destroyStatusText, 66, 108)
                .Add(destroyBtn, 0, 122);

            // ---------- 调配页 ----------
            string presetBtnLabel = "";
            var presetBtn = new MachineryButton("", () =>
            {
                if (machine == null) return;
                EnsureMix();
                OpenPopup(machine, Loc.T("ui_mix_popup_preset"), BuildPresetEntries(machine, mix), key =>
                    EditMix(m =>
                    {
                        m.ReplaceParts(MixPresets.GetParts(key, machine));
                        m.PresetKey = key;
                        m.Modified = false;
                        if (m.TotalUl <= 0L) m.TotalUl = MixRecipe.DEFAULT_TOTAL_UL;
                    }, commit: true, partsChanged: false));
            }, 116, 16).SetFillWidth(false);
            var addLiquidBtn = new MachineryButton(Loc.T("ui_mix_add"), () =>
            {
                if (machine == null) return;
                EnsureMix();
                List<PopupEntry> entries = BuildLiquidEntries(machine, mix);
                if (entries.Count == 0) return;
                OpenPopup(machine, Loc.T("ui_mix_popup_liquid"), entries, id =>
                    EditMix(m => m.AddPart(id), commit: true));
            }, 60, 16).SetFillWidth(false);

            // 改名时盖在预设按钮的位置上
            renameInput = new InputWidget(116, 16, 7, "", 0, MixPresets.MAX_NAME,
                (text, pos, c) => MixPresets.IsNameChar(c) ? c : '\0',
                onBegin: null,
                onLive: null,
                onCommit: EndRename,
                onCancel: () => EndRename(null));
            renameInput.SetVisible(false);

            var mixTotalLabel = new StaticLabelWidget(26, 18, 6, HorizontalAlignmentOptions.Left);
            mixTotalLabel.Set(Loc.T("ui_mix_total"), MachineryStyle.VALUE_TEXT);
            var mixTotalInput = new NumberInputWidget(88, 18, 7, "mL", 12,
                onBegin: BeginMixEdit,
                onLive: v => EditMix(m => m.SetTotal(MlToUl(v)), commit: false, partsChanged: false),
                onCommit: v => EditMix(m => m.SetTotal(MlToUl(v)), commit: true, partsChanged: false),
                onCancel: CancelMixEdit);
            var mixMaxBtn = new MachineryButton(Loc.T("ui_btn_max"), () =>
            {
                if (machine == null) return;
                EnsureMix();
                GameItem c = outSlot.childItem;
                long free = IsLiquidContainer(c) ? WaterHelper.GetFreeCapacity(c) : long.MaxValue;
                long max = mix.MaxTotalUl(SplitterTank.LoadFrom(machine), free);
                if (max > 0L) EditMix(m => m.SetTotal(max), commit: true, partsChanged: false);
            }, 60, 18).SetFillWidth(false);

            var mixPage = new FixedPage(OP_W, OP_H)
                .Add(presetBtn, 0, 2)
                .Add(renameInput, 0, 2)
                .Add(addLiquidBtn, 120, 2)
                .Add(mixTotalLabel, 0, 21)
                .Add(mixTotalInput, 28, 21)
                .Add(mixMaxBtn, 120, 21);

            const int MIX_ROWS = MixRecipe.MAX_PARTS;
            const int MIX_ROW_Y = 43;
            const int MIX_ROW_STEP = 16;
            var rowNames = new StaticLabelWidget[MIX_ROWS];
            var rowPercents = new NumberInputWidget[MIX_ROWS];
            var rowAmounts = new NumberInputWidget[MIX_ROWS];
            var rowDeletes = new MachineryButton[MIX_ROWS];
            for (int i = 0; i < MIX_ROWS; i++)
            {
                int row = i;
                int y = MIX_ROW_Y + row * MIX_ROW_STEP;
                rowNames[row] = new StaticLabelWidget(48, 15, 6, HorizontalAlignmentOptions.Left);
                rowPercents[row] = new NumberInputWidget(54, 15, 7, "%", 7,
                    onBegin: BeginMixEdit,
                    onLive: v => EditMix(m => m.SetPercent(row, v), commit: false),
                    onCommit: v => EditMix(m => m.SetPercent(row, v), commit: true),
                    onCancel: CancelMixEdit);
                rowAmounts[row] = new NumberInputWidget(60, 15, 7, "mL", 11,
                    onBegin: BeginMixEdit,
                    onLive: v => EditMix(m => m.SetAmount(row, MlToUl(v)), commit: false),
                    onCommit: v => EditMix(m => m.SetAmount(row, MlToUl(v)), commit: true),
                    onCancel: CancelMixEdit);
                rowDeletes[row] = new MachineryButton("x", () => EditMix(m => m.RemovePart(row), commit: true), 15, 15)
                    .SetFillWidth(false);
                mixPage.Add(rowNames[row], 0, y)
                    .Add(rowPercents[row], 49, y)
                    .Add(rowAmounts[row], 104, y)
                    .Add(rowDeletes[row], 165, y);
            }

            var mixPurityText = new StaticLabelWidget(OP_W, 10, 6, HorizontalAlignmentOptions.Center);
            var mixStatusText = new StaticLabelWidget(OP_W, 10, 6, HorizontalAlignmentOptions.Center);
            var mixPourBtn = new MachineryButton(Loc.T("ui_mix_pour"), () =>
            {
                RunSafely(() =>
                {
                    EnsureMix();
                    TryPourMix(machine, batterySlot, outSlot, mix);
                });
            }, 76, 16).SetFillWidth(false);
            // 选中自己存的、没改动过的预设时，这个按钮用来改名
            string saveBtnLabel = "";
            var mixSaveBtn = new MachineryButton("", () =>
            {
                if (machine == null) return;
                EnsureMix();
                if (renaming)
                {
                    EndRename(null);
                    return;
                }
                if (CanRenamePreset())
                {
                    // 点按钮来确认时，按下的瞬间输入框已经收起，这一下不能又把它打开
                    if (Time.unscaledTime - renameEndedAt < 0.5f) return;
                    renaming = true;
                    refreshUi?.Invoke(true);
                    renameInput.Set(MixPresets.CustomName(mix.PresetKey, machine), MachineryStyle.VALUE_TEXT);
                    renameInput.Focus();
                    return;
                }
                string key = MixPresets.SaveNew(machine, mix);
                if (key == null) return;
                EditMix(m => { m.PresetKey = key; m.Modified = false; }, commit: true, partsChanged: false);
            }, 52, 16).SetFillWidth(false);
            var mixDeleteBtn = new MachineryButton(Loc.T("ui_mix_delete"), () =>
            {
                if (machine == null) return;
                EnsureMix();
                MixPresets.Delete(machine, mix.PresetKey);
                EditMix(m => m.PresetKey = MixPresets.KEY_BLANK, commit: true);
            }, 48, 16).SetFillWidth(false);
            mixPage.Add(mixPurityText, 0, 156)
                .Add(mixStatusText, 0, 167)
                .Add(mixPourBtn, 0, 179)
                .Add(mixSaveBtn, 78, 179)
                .Add(mixDeleteBtn, 132, 179);

            // ---------- 合成页 ----------
            void SetSynthWant(double ml)
            {
                synthMax = false;
                synthWantUl = MlToUl(ml);
                refreshUi?.Invoke(true);
            }

            var recipeNameText = new StaticLabelWidget(OP_W, 10, 6, HorizontalAlignmentOptions.Left);
            var selectRecipeBtn = new MachineryButton(Loc.T("ui_btn_select_recipe"), () =>
            {
                if (machine == null) return;
                OpenRecipePopup(machine, () => refreshUi?.Invoke(true));
            }, 88, 16).SetFillWidth(false);
            var synthBtn = new MachineryButton(Loc.T("ui_btn_synthesize"), () =>
            {
                RunSafely(() => TrySynthesize(machine, batterySlot, synthMax ? long.MaxValue : synthWantUl));
            }, 88, 16).SetFillWidth(false);

            var synthAmountLabel = new StaticLabelWidget(26, 18, 6, HorizontalAlignmentOptions.Left);
            synthAmountLabel.Set(Loc.T("ui_synth_amount"), MachineryStyle.VALUE_TEXT);
            var synthInput = new NumberInputWidget(88, 18, 7, "mL", 12,
                onBegin: () => { synthMaxSnap = synthMax; synthWantSnap = synthWantUl; },
                onLive: SetSynthWant,
                onCommit: SetSynthWant,
                onCancel: () =>
                {
                    synthMax = synthMaxSnap;
                    synthWantUl = synthWantSnap;
                    refreshUi?.Invoke(true);
                });
            var synthMaxBtn = new MachineryButton(Loc.T("ui_btn_max"), () =>
            {
                synthMax = true;
                refreshUi?.Invoke(true);
            }, 60, 18).SetFillWidth(false);
            var synthSlider = new MachinerySlider(1f, OP_W).SetFillWidth(false);
            synthSlider.onChanged = v =>
            {
                synthMax = v >= 0.9999f;
                synthWantUl = synthMax ? synthLimitUl : SnapAmount((long)(synthLimitUl * (double)v), synthLimitUl);
                refreshUi?.Invoke(true);
            };
            var synthLimitText = new StaticLabelWidget(64, 10, 6, HorizontalAlignmentOptions.Left);
            var recipeStatusText = new StaticLabelWidget(114, 10, 6, HorizontalAlignmentOptions.Right);

            var synthPage = new FixedPage(OP_W, OP_H)
                .Add(selectRecipeBtn, 0, 2)
                .Add(synthBtn, 92, 2)
                .Add(recipeNameText, 0, 22)
                .Add(synthAmountLabel, 0, 34)
                .Add(synthInput, 28, 34)
                .Add(synthMaxBtn, 120, 34)
                .Add(synthSlider, 0, 57)
                .Add(synthLimitText, 0, 68)
                .Add(recipeStatusText, 66, 68);

            // 预览：每行一种液体，左边名字，右边「合成前 -> 合成后 增减」
            var synthRowNames = new StaticLabelWidget[SYNTH_ROWS];
            var synthRowValues = new StaticLabelWidget[SYNTH_ROWS];
            for (int i = 0; i < SYNTH_ROWS; i++)
            {
                int y = SYNTH_ROW_Y + i * SYNTH_ROW_STEP;
                synthRowNames[i] = new StaticLabelWidget(64, 10, 6, HorizontalAlignmentOptions.Left);
                synthRowValues[i] = new StaticLabelWidget(OP_W - 64, 10, 6, HorizontalAlignmentOptions.Right);
                synthPage.Add(synthRowNames[i], 0, y)
                    .Add(synthRowValues[i], 64, y);
            }

            void ClearSynthRows(int from)
            {
                for (int i = from; i < SYNTH_ROWS; i++)
                {
                    synthRowNames[i].Set("", ColInfo);
                    synthRowValues[i].Set("", ColInfo);
                }
            }

            var opTabs = new MachineryTabs();
            opTabs.AddTab(Loc.T("ui_tab_export"), exportPage);
            opTabs.AddTab(Loc.T("ui_tab_mix"), mixPage);
            opTabs.AddTab(Loc.T("ui_tab_synth"), synthPage);
            opTabs.onChanged = _ =>
            {
                if (destroyArmed) SetDestroyArmed(false);
                FitWindow();
            };

            var ioStack = new MachineryStack(vertical: true, gap: 3)
                .Add(ioRow)
                .Add(solventLabel)
                .Add(solventBar)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            // 标签页外面套一层，矮的页面才会靠上摆放；直接放进面板会被原版拉高、内容居中
            var opStack = new MachineryStack(vertical: true, gap: 0)
                .Add(opTabs)
                .SetAlign(MachineryStack.Align.Center)
                .SetMainAlign(MachineryStack.Align.Start);

            // 原版面板只会撑大、不会缩小。换页后从里到外把撑大的尺寸清掉再重排，窗口才会贴合当前页。
            void FitWindow()
            {
                if (window?.handler == null || panels == null) return;
                fittedTab = opTabs.selected;
                opTabs.ResizePixels(0, 0);
                foreach (MachineryPanel panel in panels)
                {
                    panel.content.ResizePixels(0, 0);
                    panel.ResizePixels(0, 0);
                }
                window.Validate();
                if (window.handler.gameObject.activeInHierarchy) window.FixBounds();
            }

            void RefreshExportPage(SplitterTank t, GameItem outItem, int outFree, bool hasPower)
            {
                long limit = outFree > 0 ? ComputeExportAmountUl(t, outFree) : 0L;
                exportLimitUl = limit;
                long amount = exportMax ? limit : Math.Min(exportWantUl, limit);

                exportInput.Set(FormatMl(limit > 0L || exportMax ? amount : exportWantUl), MachineryStyle.VALUE_TEXT);
                // 原版滑块的 SetDisabled 会中断正在进行的拖动，只在状态真的变化时调用
                if (exportSlider.isDisabled != (limit <= 0L)) exportSlider.SetDisabled(limit <= 0L);
                exportSlider.SetValue(limit > 0L ? (float)((double)amount / limit) : 0f);
                exportLimitText.Set(limit > 0L ? Loc.T("ui_export_limit_fmt", SplitterTank.FormatVolume(limit)) : "", ColInfo);

                bool ready = false;
                if (t.Layers.Count == 0)
                    outStatusText.Set("", ColInfo);
                else if (outItem == null)
                    outStatusText.Set(Loc.T("status_no_container"), ColInfo);
                else if (outFree <= 0)
                    outStatusText.Set(Loc.T("ui_out_container_full"), ColError);
                else if (limit <= 0L)
                    outStatusText.Set(Loc.T("status_no_solvent"), ColError);
                else if (amount <= 0L)
                    outStatusText.Set("", ColInfo);
                else if (!hasPower)
                    outStatusText.Set(Loc.T("status_no_power", Settings.PowerCost), ColError);
                else
                {
                    outStatusText.Set(DescribeCost(t, amount), ColReady);
                    ready = true;
                }
                exportBtn.SetDisabled(!ready);

                // 销毁组：上限只看底层的量和溶剂
                long dLimit = ComputeDestroyAmountUl(t);
                destroyLimitUl = dLimit;
                long dAmount = destroyMax ? dLimit : Math.Min(destroyWantUl, dLimit);
                destroyPlanUl = dAmount;
                destroyPlanLiquid = t.Layers.Count > 0 ? t.Layers[0].LiquidId : null;

                destroyInput.Set(FormatMl(dLimit > 0L || destroyMax ? dAmount : destroyWantUl), MachineryStyle.VALUE_TEXT);
                if (destroySlider.isDisabled != (dLimit <= 0L)) destroySlider.SetDisabled(dLimit <= 0L);
                destroySlider.SetValue(dLimit > 0L ? (float)((double)dAmount / dLimit) : 0f);
                destroyLimitText.Set(dLimit > 0L ? Loc.T("ui_export_limit_fmt", SplitterTank.FormatVolume(dLimit)) : "", ColInfo);

                bool dReady = false;
                if (t.Layers.Count == 0)
                    destroyStatusText.Set("", ColInfo);
                else if (dLimit <= 0L)
                    destroyStatusText.Set(Loc.T("status_no_solvent"), ColError);
                else if (dAmount <= 0L)
                    destroyStatusText.Set("", ColInfo);
                else if (!hasPower)
                    destroyStatusText.Set(Loc.T("status_no_power", Settings.PowerCost), ColError);
                else
                {
                    destroyStatusText.Set(DescribeCost(t, dAmount), ColReady);
                    dReady = true;
                }
                destroyBtn.SetDisabled(!dReady);

                // 要销毁的液体或量变了、按钮不能用了、或者等太久了，都取消确认
                if (destroyArmed && (!dReady
                    || dAmount != destroyArmedUl
                    || !string.Equals(destroyPlanLiquid, destroyArmedLiquid, StringComparison.Ordinal)
                    || Time.unscaledTime - destroyArmedAt > DESTROY_CONFIRM_SECONDS))
                    SetDestroyArmed(false);
            }

            bool CanRenamePreset() => !mix.Modified && MixPresets.IsSaved(mix.PresetKey);

            void RefreshMixPage(SplitterTank t, GameItem outItem, int outFree, bool hasPower)
            {
                EnsureMix();
                long[] amounts = mix.ComputeAmounts();

                renameInput.SetVisible(renaming);
                if (presetBtn.handler.gameObject.activeSelf == renaming) presetBtn.handler.gameObject.SetActive(!renaming);

                // 名字太长时省掉「预设：」，免得超出按钮
                string presetName = MixPresets.DisplayName(mix.PresetKey, machine);
                string presetLabel = (presetName.Length > 9 && MixPresets.IsSaved(mix.PresetKey)
                    ? presetName : Loc.T("ui_mix_preset_fmt", presetName)) + (mix.Modified ? " *" : "");
                if (!renaming && !string.Equals(presetLabel, presetBtnLabel, StringComparison.Ordinal))
                {
                    presetBtnLabel = presetLabel;
                    presetBtn.SetText(presetLabel);
                }

                mixTotalInput.Set(FormatMl(mix.TotalUl), MachineryStyle.VALUE_TEXT);
                for (int i = 0; i < MIX_ROWS; i++)
                {
                    bool used = i < mix.Parts.Count;
                    if (used)
                    {
                        MixPart part = mix.Parts[i];
                        Color col = amounts[i] > t.GetAmountUl(part.LiquidId) ? ColError : MachineryStyle.VALUE_TEXT;
                        rowNames[i].Set(Loc.LiquidName(part.LiquidId), col);
                        rowPercents[i].Set((part.Share * 100.0).ToString("0.####", CultureInfo.InvariantCulture), MachineryStyle.VALUE_TEXT);
                        rowAmounts[i].Set(FormatMl(amounts[i]), col);
                    }
                    else
                    {
                        rowNames[i].Set("", ColInfo);
                    }
                    rowPercents[i].SetVisible(used);
                    rowAmounts[i].SetVisible(used);
                    if (rowDeletes[i].handler.gameObject.activeSelf != used)
                        rowDeletes[i].handler.gameObject.SetActive(used);
                }

                GameItem container = IsLiquidContainer(outItem) ? outItem : null;
                mixPurityText.Set(DescribePurity(mix, amounts, container), ColHover);

                MixCheck check = CheckMix(t, mix, amounts, container != null, outFree);
                if (!check.Ok)
                    mixStatusText.Set(check.Message, check.IsHint ? ColInfo : ColError);
                else if (!hasPower)
                    mixStatusText.Set(Loc.T("status_no_power", Settings.PowerCost), ColError);
                else
                    mixStatusText.Set(DescribeCost(t, mix.TotalUl), ColReady);

                mixPourBtn.SetDisabled(!check.Ok || !hasPower);
                addLiquidBtn.SetDisabled(mix.Parts.Count >= MIX_ROWS || t.Layers.Count == 0);
                mixMaxBtn.SetDisabled(mix.Parts.Count == 0);
                string saveLabel = Loc.T(renaming ? "ui_mix_rename_ok" : CanRenamePreset() ? "ui_mix_rename" : "ui_mix_save");
                if (!string.Equals(saveLabel, saveBtnLabel, StringComparison.Ordinal))
                {
                    saveBtnLabel = saveLabel;
                    mixSaveBtn.SetText(saveLabel);
                }
                mixSaveBtn.SetDisabled(!CanRenamePreset() && (mix.Parts.Count == 0 || !mix.Modified || MixPresets.LoadSaved(machine).Count >= MixPresets.MAX_SAVED));
                mixDeleteBtn.SetDisabled(!MixPresets.IsSaved(mix.PresetKey));
            }

            refreshUi = force =>
            {
                if (machine == null || ChemicalHelper.IsNightSimulationRunning) return;

                if (!force && (window?.handler == null || !window.handler.gameObject.activeInHierarchy))
                {
                    lastStateSig = null;
                    return;
                }

                // 游戏恢复上次停留的页面时不会触发 onChanged，在这里补一次
                if (opened && fittedTab != opTabs.selected) FitWindow();

                string rawLayers = machine.GetTagReadonly(Ids.TAG_LAYERS_STR).GetString() ?? "";
                int upgrades = Math.Max(0, machine.GetTagReadonly(Ids.TAG_UPGRADES_INT).GetInt());
                long solventUnits = Math.Max(0L, machine.GetTagReadonly(Ids.TAG_SOLVENT_UNITS_LONG).GetLong());
                string selRecipe = machine.GetTagReadonly(Ids.TAG_RECIPE_STR).GetString() ?? "";

                GameItem inItem = inSlot.childItem;
                GameItem outItem = outSlot.childItem;
                GameItem batItem = batterySlot.childItem;
                bool hasPower = HasPower(batItem);
                bool lossless = SplitterTank.IsLosslessFast(machine);

                int inVol = IsLiquidContainer(inItem) ? WaterHelper.GetTotalVolume(inItem) : -1;
                int outFree = IsLiquidContainer(outItem) ? WaterHelper.GetFreeCapacity(outItem) : -1;

                string sig = string.Concat(
                    rawLayers, "|",
                    upgrades.ToString(), "|",
                    solventUnits.ToString(), "|",
                    selRecipe, "|",
                    tankWidget.ScrollOffset.ToString(), "|",
                    inVol.ToString(), "|",
                    outFree.ToString(), "|",
                    outItem == null ? "0" : RuntimeHelpers.GetHashCode(outItem).ToString(), "|",
                    mixRev.ToString(), "|",
                    hasPower ? "1" : "0",
                    lossless ? "L" : "", "|",
                    Settings.PowerCost.ToString(), "|",
                    Settings.SolventPercent.ToString());

                if (!force && string.Equals(sig, lastStateSig, StringComparison.Ordinal))
                    return;
                lastStateSig = sig;

                SplitterTank t = SplitterTank.LoadFrom(machine);

                // 1) Tank color blocks + paging + bottom readout
                capText.Set(Loc.T("ui_tank_cap_fmt",
                    SplitterTank.FormatVolume(t.TotalStoredUl),
                    SplitterTank.FormatCapacityLiters(t.CapacityUl),
                    t.Layers.Count), ColInfo);

                tankWidget.Refresh(t, rawLayers, tankFilter);
                searchInput.Set(tankFilter, MachineryStyle.VALUE_TEXT);

                int totalLayers = tankWidget.ViewCount;
                if (t.Layers.Count == 0)
                {
                    defaultInspectText = "";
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

                    int startNum = totalLayers == 0 ? 0 : tankWidget.ScrollOffset + 1;
                    int endNum = Math.Min(totalLayers, tankWidget.ScrollOffset + TankVisualWidget.PAGE_SIZE);
                    pageText.Set(Loc.T("ui_tank_range_fmt", startNum, endNum, totalLayers), ColInfo);
                    pagePrevBtn.SetDisabled(tankWidget.ScrollOffset <= 0);
                    pageNextBtn.SetDisabled(tankWidget.ScrollOffset + TankVisualWidget.PAGE_SIZE >= totalLayers);
                }
                inspectText.Set(defaultInspectText, defaultInspectColor);

                // 2) Auto-In slot: silent unless tank full
                if (inVol > 0 && t.FreeCapacityUl <= 0L)
                    inStatusText.Set(Loc.T("status_tank_full"), ColError);
                else
                    inStatusText.Set("", ColInfo);

                // 3) 导出页与调配页
                RefreshExportPage(t, outItem, outFree, hasPower);
                if (opened) RefreshMixPage(t, outItem, outFree, hasPower);

                // 4) Solvent reserve bar
                string solvStr = SplitterTank.FormatSolventMl(t.SolventUnits, alwaysFourDecimals: false);
                solventLabel.Set(
                    lossless ? Loc.T("ui_solvent_lossless")
                    : t.NoSolventNeeded ? Loc.T("ui_solvent_free")
                    : Loc.T("ui_solvent_fmt", solvStr),
                    t.NoSolventNeeded ? ColReady : ColInfo);
                float barFill = t.NoSolventNeeded ? 1f : t.SolventUnits <= 0L
                    ? 0f
                    : Mathf.Clamp01((float)((double)t.SolventUnits / (double)Ids.SOLVENT_BOTTLE_UNITS));
                if (Mathf.Abs(barFill - lastSolventFill) > 0.0005f)
                {
                    lastSolventFill = barFill;
                    solventBar.SetValue(barFill);
                }

                // 5) 合成页
                RefreshSynthPage(t, hasPower);
            };

            void RefreshSynthPage(SplitterTank t, bool hasPower)
            {
                SplitterRecipes.Recipe r = SplitterRecipes.FindById(t.SelectedRecipeId);

                // 换了配方就回到「最大」，免得上一个配方填的产量套到新配方上
                if (!string.Equals(synthRecipeShown, t.SelectedRecipeId, StringComparison.Ordinal))
                {
                    synthRecipeShown = t.SelectedRecipeId;
                    synthMax = true;
                }

                SplitterRecipes.EvalResult ev = default;
                if (r != null) ev = SplitterRecipes.Evaluate(t, r, synthMax ? long.MaxValue : synthWantUl);

                long limit = ev.MaxOutput1Ul;
                synthLimitUl = limit;
                long amount = synthMax ? limit : Math.Min(synthWantUl, limit);

                recipeNameText.Set(r == null ? "" : r.Name, MachineryStyle.VALUE_TEXT);
                synthInput.Set(r == null ? "" : FormatMl(limit > 0L || synthMax ? amount : synthWantUl), MachineryStyle.VALUE_TEXT);
                // 原版滑块的 SetDisabled 会中断正在进行的拖动，只在状态真的变化时调用
                if (synthSlider.isDisabled != (limit <= 0L)) synthSlider.SetDisabled(limit <= 0L);
                synthSlider.SetValue(limit > 0L ? (float)((double)amount / limit) : 0f);
                synthLimitText.Set(limit > 0L ? Loc.T("ui_export_limit_fmt", SplitterTank.FormatVolume(limit)) : "",
                    ev.MaxLimitedBySolvent ? ColWarn : ColInfo);
                synthMaxBtn.SetDisabled(r == null);

                bool hasPlan = ev.Input1Ul > 0L; // 已经算出用量（包括算完才发现缺溶剂、罐满的情况）
                if (r == null)
                {
                    recipeStatusText.Set("", ColInfo);
                }
                else if (!ev.CanRun)
                {
                    string msg = string.IsNullOrEmpty(ev.FailArg)
                        ? Loc.T(ev.FailKey ?? "status_no_recipe")
                        : Loc.T(ev.FailKey, ev.FailArg);
                    recipeStatusText.Set(msg, ev.FailKey == "status_synth_no_amount" ? ColInfo : ColError);
                }
                else if (!hasPower)
                {
                    recipeStatusText.Set(Loc.T("status_no_power", Settings.PowerCost), ColError);
                }
                else if (ev.LowCatalystRatio)
                {
                    recipeStatusText.Set(Loc.T("status_low_catalyst",
                        Math.Round(ev.EffectiveYield * 100.0, 1).ToString("0.#")), ColWarn);
                }
                else
                {
                    recipeStatusText.Set(DescribeCost(t, ev.RawTotalUl), ColReady);
                }
                synthBtn.SetDisabled(r == null || !ev.CanRun || !hasPower);

                // 预览：原料（减少）、催化剂（不消耗）、产物（增加）
                if (r == null || !hasPlan)
                {
                    ClearSynthRows(0);
                    return;
                }
                int row = 0;
                void AddRow(string liquidId, long before, long delta, bool keep)
                {
                    if (row >= SYNTH_ROWS || string.IsNullOrEmpty(liquidId)) return;
                    synthRowNames[row].Set(Loc.LiquidName(liquidId), MachineryStyle.VALUE_TEXT);
                    synthRowValues[row].Set(DescribeSynthRow(before, delta, keep), ColInfo);
                    row++;
                }
                AddRow(r.PrimaryInputId, t.GetAmountUl(r.PrimaryInputId), -ev.Input1Ul, false);
                AddRow(r.SecondaryInputId, t.GetAmountUl(r.SecondaryInputId), -ev.Input2Ul, false);
                AddRow(r.ThirdInputId, t.GetAmountUl(r.ThirdInputId), -ev.Input3Ul, false);
                AddRow(r.CatalystId, ev.CatalystUl, 0L, true);
                AddRow(r.PrimaryOutputId, t.GetAmountUl(r.PrimaryOutputId), ev.Output1Ul, false);
                AddRow(r.ByproductOutputId, t.GetAmountUl(r.ByproductOutputId), ev.Output2Ul, false);
                ClearSynthRows(row);
            }

            panels = new[]
            {
                MachineHelper.PowerPanel(batterySlot),
                MachineHelper.Panel(Loc.T("ui_panel_tank"), tankCol, "tank"),
                MachineHelper.Panel(Loc.T("ui_panel_io"), ioStack, "io"),
                MachineHelper.Panel(Loc.T("ui_panel_ops"), opStack, "ops")
            };
            window = MachineHelper.CreateMachineryWindow(true, panels);

            window.openCallback = (Action)Delegate.Combine(window.openCallback, (Action)(() =>
            {
                opened = true;
                if (tankFilter != "") tankWidget.ResetToBottom();
                tankFilter = "";
                if (destroyArmed) SetDestroyArmed(false);
                FitWindow();
                refreshUi(true);
            }));

            machine = ItemDirectory.CreateEmptyItem(Ids.SPLITTER);
            machine.SetSpriteAndShapeFromMod(Ids.MOD, Ids.SPRITE_SPLITTER);
            machine.SetShape(new GridShapeBuilder().SetDataFill(4, 4));
            machine.SetContentWindow(window);
            machine.name = Loc.T("hypertech_fluid_splitter_name");
            machine.shortDescription = Loc.T("hypertech_fluid_splitter_desc");
            machine.flavorText = "";
            machine.unitValue = Settings.Price(Ids.SPLITTER_VALUE);
            machine.SetGameItemType(TypeHelper.MACHINE);
            machine.EnableTag(ContainerHelper.CONTAINER_TAG);
            machine.EnableTag("manufacture");
            machine.EnableTag(Ids.TAG_SPLITTER);
            MachineHelper.SetupBatterySlot(batterySlot, machine);
            MachineryHelper.InitMachinery(machine, Settings.PowerCost);
            AudioHelper.InitMetalMachine(machine);

            machine.ModifyTag(Ids.TAG_LAYERS_STR, s => s.Enable().SetString(""));
            machine.ModifyTag(Ids.TAG_STORED_UL_LONG, s => s.Enable().SetLong(0L));
            machine.ModifyTag(Ids.TAG_UPGRADES_INT, s => s.Enable().SetInt(0));
            machine.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(0L));
            machine.ModifyTag(Ids.TAG_RECIPE_STR, s => s.Enable().SetString(""));

            void AttachRefresh(GameInventory inv)
            {
                if (inv == null) return;
                inv.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi(false)));
                inv.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi(false)));
            }
            AttachRefresh(batterySlot);
            AttachRefresh(outSlot);

            // Auto-pour on drop into inSlot (only while window is open so save-load never mutates stored items).
            inSlot.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                inSlot.onSlotAddItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((added, _, _) =>
                {
                    if (ChemicalHelper.IsNightSimulationRunning) return;
                    if (window?.handler == null || !window.handler.gameObject.activeInHierarchy) return;
                    DeferNextFrame(() => TryAutoPourIn(added));
                }));
            inSlot.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                inSlot.onSlotRemoveItemEndFunc, (Action<GameItem, GameInventory, SlotMarker>)((_, _, _) => refreshUi(false)));

            machine.onOneSecondItemFunc = (_, _, _) =>
            {
                if (window?.handler != null && window.handler.gameObject.activeInHierarchy)
                {
                    // 待确认超时，按钮换回「销毁底层」
                    if (destroyArmed && Time.unscaledTime - destroyArmedAt > DESTROY_CONFIRM_SECONDS) SetDestroyArmed(false);
                    refreshUi(false);
                }
            };

            LiveRefreshes.Remove(machine);
            LiveRefreshes.Add(machine, () => refreshUi(false));

            refreshUi(true);
            return machine;
        }

        private static long ComputeExportAmountUl(SplitterTank tank, int containerFreeUl)
        {
            if (tank == null || tank.Layers.Count == 0 || containerFreeUl <= 0 || !tank.HasSolventBudget) return 0L;
            long amt = Math.Min(tank.Layers[0].AmountUl, Math.Min((long)containerFreeUl, tank.MaxRawUlBySolvent()));
            while (amt > 0L && tank.SolventCostFor(amt) > tank.SolventUnits)
                amt--;
            return amt;
        }

        // 销毁上限：底层的量，再受溶剂限制；不需要容器
        private static long ComputeDestroyAmountUl(SplitterTank tank)
        {
            if (tank == null || tank.Layers.Count == 0 || !tank.HasSolventBudget) return 0L;
            long amt = Math.Min(tank.Layers[0].AmountUl, tank.MaxRawUlBySolvent());
            while (amt > 0L && tank.SolventCostFor(amt) > tank.SolventUnits)
                amt--;
            return amt;
        }

        // 销毁底层：和导出一样耗电、按量耗溶剂，液体直接消失。底层换了液体就不动手。
        private static bool TryDestroyBottom(
            GameItem machine, GameSlotInventory batterySlot, string expectLiquidId, long requestedUl)
        {
            if (machine == null || batterySlot == null) return false;

            SplitterTank tank = SplitterTank.LoadFrom(machine);
            if (tank.Layers.Count == 0 || !tank.HasSolventBudget) return false;
            if (!string.Equals(tank.Layers[0].LiquidId, expectLiquidId, StringComparison.Ordinal)) return false;

            long destroyUl = Math.Min(requestedUl, ComputeDestroyAmountUl(tank));
            if (destroyUl <= 0L) return false;

            long solventCost = tank.SolventCostFor(destroyUl);
            if (solventCost > tank.SolventUnits) return false;

            if (!DrawPower(batterySlot.childItem)) return false;

            tank.DeductSolvent(solventCost);
            tank.DrainBottom(destroyUl);
            tank.SaveTo(machine);
            return true;
        }

        private static bool IsLiquidContainer(GameItem item) =>
            item != null && item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);

        // ---------- 输入框与滑块用的体积换算（界面用 mL，内部用 uL） ----------

        private static long MlToUl(double ml) => (long)Math.Round(Math.Max(0.0, Math.Min(ml, 1e9)) * 1000.0);

        private static string FormatMl(long ul) =>
            (Math.Max(0L, ul) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

        // 拖滑块时把数值吸附到 1、2、5 × 10ⁿ 的整刻度上，避免拖出一串零碎的小数
        private static long SnapAmount(long rawUl, long limitUl)
        {
            if (limitUl <= 0L) return 0L;
            double target = limitUl / 200.0;
            long step = 1L;
            while (step * 10L <= target) step *= 10L;
            if (step * 5L <= target) step *= 5L;
            else if (step * 2L <= target) step *= 2L;
            long snapped = (rawUl + step / 2L) / step * step;
            return Math.Max(0L, Math.Min(limitUl, snapped));
        }

        // 合成预览一行：「合成前 -> 合成后 增减」，增减按正负上色；催化剂写「不消耗」
        private static string DescribeSynthRow(long beforeUl, long deltaUl, bool keep)
        {
            string before = CompactVolume(beforeUl);
            if (keep) return before + " " + Loc.T("ui_synth_keep");
            string after = CompactVolume(beforeUl + deltaUl);
            string sign = deltaUl < 0L ? "-" : "+";
            Color col = deltaUl < 0L ? ColError : ColReady;
            return before + " -> " + after + " <color=#" + ColorUtility.ToHtmlStringRGB(col) + ">"
                + sign + CompactVolume(Math.Abs(deltaUl)) + "</color>";
        }

        // 预览行窄，把「120 mL」压成「120mL」
        private static string CompactVolume(long ul) => SplitterTank.FormatVolume(ul).Replace(" ", "");

        private static string DescribeCost(SplitterTank tank, long rawUl)
        {
            int kj = Settings.PowerCost;
            if (tank.NoSolventNeeded) return kj > 0 ? Loc.T("ui_cost_lossless_fmt", kj) : "";
            string solvent = SplitterTank.FormatSolventMl(tank.SolventCostFor(rawUl));
            return kj > 0 ? Loc.T("ui_cost_fmt", kj, solvent) : Loc.T("ui_cost_solvent_fmt", solvent);
        }

        // 耗电调成 0 时不用装电池
        private static bool HasPower(GameItem battery) =>
            Settings.PowerCost <= 0 || (battery != null && PowerHelper.CanDrawPowerSource(battery, Settings.PowerCost));

        private static bool DrawPower(GameItem battery) =>
            HasPower(battery) && (Settings.PowerCost <= 0 || PowerHelper.DrawPowerSource(battery, Settings.PowerCost));

        // 电池和电流转换器按机器身上记的耗电来提示够不够，改了设置要跟着改
        private static void SyncPowerCost(GameItem machine)
        {
            int kj = Settings.PowerCost;
            if (machine.GetTagReadonly(MachineryHelper.MACHINERY_DRAWN_POWER_BASE).GetInt() == kj) return;
            machine.ModifyTag(MachineryHelper.MACHINERY_DRAWN_POWER_BASE, s => s.Enable().SetInt(kj), skipValidate: true);
            machine.ModifyTag(MachineryHelper.MACHINERY_DRAWN_POWER, s => s.Enable().SetInt(kj), skipValidate: true);
        }

        public static void OnConfigApplied(string modId)
        {
            // 在主菜单里也能改设置，那时还没有店铺
            if (modId == Ids.MOD && EmporiumEntry.Instance != null) RefreshSavedItems();
        }

        private static bool TryExportBottom(
            GameItem machine, GameSlotInventory batterySlot, GameSlotInventory outSlot, long requestedUl)
        {
            if (machine == null || batterySlot == null || !IsLiquidContainer(outSlot?.childItem)) return false;
            GameItem outContainer = outSlot.childItem;

            SplitterTank tank = SplitterTank.LoadFrom(machine);
            if (tank.Layers.Count == 0 || !tank.HasSolventBudget) return false;

            string liquidId = tank.Layers[0].LiquidId;
            long exportUl = Math.Min(requestedUl, ComputeExportAmountUl(tank, WaterHelper.GetFreeCapacity(outContainer)));
            if (exportUl <= 0L) return false;

            long solventCost = tank.SolventCostFor(exportUl);
            if (solventCost > tank.SolventUnits) return false;

            if (!DrawPower(batterySlot.childItem)) return false;

            tank.DeductSolvent(solventCost);
            long drained = tank.DrainBottom(exportUl);
            tank.SaveTo(machine);

            PourIntoContainer(outContainer, new[] { liquidId }, new[] { drained });
            return true;
        }

        private static void PourIntoContainer(GameItem container, string[] liquidIds, long[] amounts)
        {
            long total = 0L;
            for (int i = 0; i < amounts.Length; i++) total += amounts[i];
            if (total > 0L)
            {
                container.SyncModifiedState();
                ChemicalHelper.HandleReceiveLiquidTemp(
                    container, (int)Math.Min(int.MaxValue, total), ChemicalHelper.AMBIENT_TEMPERATURE);
                for (int i = 0; i < amounts.Length; i++)
                {
                    if (amounts[i] > 0L)
                        WaterHelper.AddLiquid(container, liquidIds[i], (int)Math.Min(int.MaxValue, amounts[i]));
                }
                container.SyncModifiedState();
                WaterFeatureHelper.OnLiquidChanged(container, exposeFeature: true);
                SpriteHelper.UpdateWaterContainerSprite(container);
                WaterHelper.UpdateWaterBottleSound(container);
            }

            AudioHelper.PourWater();
            OverlayHandler.current?.UpdateInventoryStateUI();
        }

        // ---------- 调配：按配方从罐里同时取多种液体，一次倒进容器 ----------

        private struct MixCheck
        {
            public bool Ok;
            public bool IsHint; // 只是还没准备好，不算错误
            public string Message;

            public static MixCheck Hint(string message) => new MixCheck { IsHint = true, Message = message };
            public static MixCheck Error(string message) => new MixCheck { Message = message };
        }

        private static MixCheck CheckMix(SplitterTank tank, MixRecipe mix, long[] amounts, bool hasContainer, int containerFreeUl)
        {
            if (mix.Parts.Count == 0) return MixCheck.Hint(Loc.T("status_mix_empty"));
            if (!mix.IsComplete)
            {
                double sum = mix.ShareSum() * 100.0;
                return sum < 100.0
                    ? MixCheck.Hint(Loc.T("status_mix_under_fmt", FormatPercent(sum), FormatPercent(100.0 - sum)))
                    : MixCheck.Error(Loc.T("status_mix_over_fmt", FormatPercent(sum), FormatPercent(sum - 100.0)));
            }
            if (mix.TotalUl <= 0L) return MixCheck.Hint(Loc.T("status_mix_no_total"));

            int shortage = mix.FirstShortage(tank, amounts);
            if (shortage >= 0)
            {
                string id = mix.Parts[shortage].LiquidId;
                return MixCheck.Error(Loc.T("status_mix_short_fmt", Loc.LiquidName(id),
                    SplitterTank.FormatVolume(amounts[shortage] - tank.GetAmountUl(id))));
            }
            if (!hasContainer) return MixCheck.Hint(Loc.T("status_no_container"));
            if (containerFreeUl <= 0) return MixCheck.Error(Loc.T("ui_out_container_full"));
            if (mix.TotalUl > containerFreeUl)
                return MixCheck.Error(Loc.T("status_container_room_fmt", SplitterTank.FormatVolume(containerFreeUl)));
            if (tank.SolventCostFor(mix.TotalUl) > tank.SolventUnits)
                return MixCheck.Error(Loc.T("status_no_solvent"));
            return new MixCheck { Ok = true };
        }

        private static string FormatPercent(double percent) =>
            percent.ToString("0.##", CultureInfo.InvariantCulture);

        private static bool TryPourMix(
            GameItem machine, GameSlotInventory batterySlot, GameSlotInventory outSlot, MixRecipe mix)
        {
            if (machine == null || mix == null || batterySlot == null || !IsLiquidContainer(outSlot?.childItem)) return false;
            GameItem container = outSlot.childItem;

            SplitterTank tank = SplitterTank.LoadFrom(machine);
            long[] amounts = mix.ComputeAmounts();
            if (!CheckMix(tank, mix, amounts, true, WaterHelper.GetFreeCapacity(container)).Ok) return false;

            if (!DrawPower(batterySlot.childItem)) return false;

            tank.DeductSolvent(tank.SolventCostFor(mix.TotalUl));
            var ids = new string[amounts.Length];
            var removed = new long[amounts.Length];
            for (int i = 0; i < amounts.Length; i++)
            {
                ids[i] = mix.Parts[i].LiquidId;
                if (amounts[i] > 0L) removed[i] = tank.RemoveFluid(ids[i], amounts[i]);
            }
            tank.SaveTo(machine);

            PourIntoContainer(container, ids, removed);
            return true;
        }

        // 预览纯度：占比最大的成分 × 10000 / 总量，与原版 WaterHelper.GetWaterPurity 的取整一致。
        // 容器里原本有液体时，把它们一起算进去，显示的就是倒完以后的结果。
        private static string DescribePurity(MixRecipe mix, long[] amounts, GameItem container)
        {
            if (!mix.IsComplete || mix.TotalUl <= 0L) return "";

            var sums = new Dictionary<string, long>();
            for (int i = 0; i < amounts.Length; i++) sums[mix.Parts[i].LiquidId] = amounts[i];

            bool hadLiquid = false;
            if (container != null)
            {
                int[] existing = WaterHelper.GetLiquidParts(container);
                for (int i = 0; i < existing.Length; i++)
                {
                    if (existing[i] <= 0) continue;
                    hadLiquid = true;
                    string id = Liquid.Liquids[i].identifier;
                    sums.TryGetValue(id, out long had);
                    sums[id] = had + existing[i];
                }
            }

            long total = 0L;
            long top = 0L;
            string topId = null;
            foreach (KeyValuePair<string, long> kv in sums)
            {
                total += kv.Value;
                if (kv.Value > top || (kv.Value == top && kv.Key == Liquid.LIQUID_WATER))
                {
                    top = kv.Value;
                    topId = kv.Key;
                }
            }
            if (total <= 0L || topId == null) return "";

            int purity = (int)(top * 10000L / total);
            string name = topId == Liquid.LIQUID_WATER
                ? WaterFeatureHelper.GetWaterDisplayName(purity)
                : Loc.LiquidName(topId);
            return Loc.T(hadLiquid ? "ui_mix_purity_after_fmt" : "ui_mix_purity_fmt",
                name, WaterFeatureHelper.FormatPurityPercentage(purity));
        }

        // wantOutUl：想要的主产物量，long.MaxValue 表示按上限做
        private static bool TrySynthesize(GameItem machine, GameSlotInventory batterySlot, long wantOutUl)
        {
            if (machine == null || batterySlot == null) return false;
            SplitterTank tank = SplitterTank.LoadFrom(machine);
            SplitterRecipes.Recipe r = SplitterRecipes.FindById(tank.SelectedRecipeId);
            if (r == null) return false;

            SplitterRecipes.EvalResult preview = SplitterRecipes.Evaluate(tank, r, wantOutUl);
            if (!preview.CanRun) return false;

            if (!DrawPower(batterySlot.childItem)) return false;

            if (!SplitterRecipes.Execute(tank, r, wantOutUl, out _)) return false;
            tank.SaveTo(machine);

            AudioManager.Instance?.Play2("blender");
            OverlayHandler.current?.UpdateInventoryStateUI();
            return true;
        }

        // ---------- Tooltips (live numbers only, zero tutorial/explanation text) ----------

        public static void OnTooltip(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null) return;

            if (IsUniversalSolvent(item))
            {
                long u = GetSolventBottleUnits(item);
                builder.AddLine(
                    Loc.T("tip_solvent_remaining", SplitterTank.FormatSolventMl(u, false), "1000 mL"),
                    ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);
                return;
            }

            if (!IsSplitter(item)) return;

            SplitterTank t = SplitterTank.LoadFrom(item);
            builder.AddLine(
                t.UpgradeCount > 0
                    ? Loc.T("tip_splitter_capacity_up",
                        SplitterTank.FormatVolume(t.TotalStoredUl),
                        SplitterTank.FormatCapacityLiters(t.CapacityUl),
                        t.UpgradeCount)
                    : Loc.T("tip_splitter_capacity",
                        SplitterTank.FormatVolume(t.TotalStoredUl),
                        SplitterTank.FormatCapacityLiters(t.CapacityUl)),
                ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);

            builder.AddLine(
                t.Lossless ? Loc.T("tip_splitter_lossless")
                    : t.NoSolventNeeded ? Loc.T("ui_solvent_free")
                    : Loc.T("tip_splitter_solvent", SplitterTank.FormatSolventMl(t.SolventUnits, alwaysFourDecimals: false)),
                ignoreEmpty: true,
                t.HasSolventBudget ? RenderHandler.ColorPalette.LightGreen : RenderHandler.ColorPalette.LightOrange);

            if (t.Layers.Count > 0)
            {
                FluidLayer bottom = t.Layers[0];
                builder.AddLine(
                    Loc.T("tip_splitter_bottom", t.Layers.Count, Loc.LiquidName(bottom.LiquidId), SplitterTank.FormatVolume(bottom.AmountUl)),
                    ignoreEmpty: true, RenderHandler.ColorPalette.Yellow);
            }
        }

        // ---------- 复用原版 ChemFinisherUIManager 的滚动弹窗：选配方、选预设、选液体 ----------

        internal sealed class PopupEntry
        {
            public string Id;
            public string Title;
            public string Detail = "";
            public string Status = "";
            public bool Selected;
            // 下面几样只有选配方的表格用
            public SplitterRecipes.Recipe Recipe; // 分组标题没有
            public string Product;                // 做出来的是哪种液体，按它放图
            public bool Ready;                    // 现在能不能做
        }

        private static List<PopupEntry> BuildPresetEntries(GameItem machine, MixRecipe current)
        {
            var keys = new List<string>();
            foreach (int id in MixPresets.LoadSaved(machine).Keys) keys.Add(MixPresets.SavedKey(id));
            for (int grade = 0; grade < MixPresets.WATER_COUNT; grade++) keys.Add(MixPresets.WaterKey(grade));
            keys.Add(MixPresets.KEY_BLANK);

            SplitterTank tank = SplitterTank.LoadFrom(machine);
            var entries = new List<PopupEntry>();
            foreach (string key in keys)
            {
                List<MixPart> parts = MixPresets.GetParts(key, machine);
                var detail = new System.Text.StringBuilder();
                string missing = null;
                for (int i = 0; i < parts.Count; i++)
                {
                    string name = Loc.LiquidName(parts[i].LiquidId);
                    if (i < 3)
                    {
                        if (i > 0) detail.Append(" + ");
                        detail.Append(name).Append(' ')
                            .Append((parts[i].Share * 100.0).ToString("0.##", CultureInfo.InvariantCulture)).Append('%');
                    }
                    else if (i == 3) detail.Append(" + ...");
                    if (missing == null && tank.GetAmountUl(parts[i].LiquidId) <= 0L) missing = name;
                }
                entries.Add(new PopupEntry
                {
                    Id = key,
                    Title = MixPresets.DisplayName(key, machine),
                    Detail = detail.ToString(),
                    Status = missing == null ? "" : Loc.T("status_missing_input", missing),
                    Selected = current.PresetKey == key
                });
            }
            return entries;
        }

        private static List<PopupEntry> BuildLiquidEntries(GameItem machine, MixRecipe current)
        {
            var entries = new List<PopupEntry>();
            foreach (FluidLayer layer in SplitterTank.LoadFrom(machine).Layers)
            {
                if (current.IndexOf(layer.LiquidId) >= 0) continue;
                entries.Add(new PopupEntry
                {
                    Id = layer.LiquidId,
                    Title = Loc.LiquidName(layer.LiquidId),
                    Detail = SplitterTank.FormatVolume(layer.AmountUl)
                });
            }
            return entries;
        }

        private static List<PopupEntry> BuildRecipeEntries(GameItem machine)
        {
            SplitterTank tank = SplitterTank.LoadFrom(machine);
            var entries = new List<PopupEntry>();

            void Add(SplitterRecipes.Recipe r, string title)
            {
                SplitterRecipes.EvalResult ev = SplitterRecipes.Evaluate(tank, r);
                string status;
                if (ev.CanRun)
                    status = SplitterTank.FormatVolume(ev.Output1Ul);
                else
                    status = string.IsNullOrEmpty(ev.FailArg)
                        ? Loc.T(ev.FailKey ?? "status_no_recipe")
                        : Loc.T(ev.FailKey, ev.FailArg);
                entries.Add(new PopupEntry
                {
                    Id = r.Id,
                    Title = title,
                    Detail = r.Detail,
                    Status = status,
                    Selected = tank.SelectedRecipeId == r.Id,
                    Recipe = r,
                    Product = r.PrimaryOutputId,
                    Ready = ev.CanRun
                });
            }

            if (RecipeBar.Search != "")
            {
                foreach (SplitterRecipes.Recipe r in SplitterRecipes.Find(RecipeBar.Search)) Add(r, r.Name);
                return entries;
            }

            // 加了星的放最前面
            foreach (SplitterRecipes.Recipe r in RecipeBook.Starred) Add(r, r.Name);
            if (RecipeBar.OnlyStarred)
            {
                // 只看加星的时候，正在用的那条没加星也留着
                SplitterRecipes.Recipe current = SplitterRecipes.FindById(tank.SelectedRecipeId);
                if (current != null && !RecipeBook.IsStarred(current)) Add(current, current.Name);
                return entries;
            }

            string group = null;
            int step = 0;
            foreach (SplitterRecipes.Recipe r in SplitterRecipes.All)
            {
                if (!SplitterRecipes.IsAvailable(r)) continue;
                // 分组里的加了星也留在原来的位置，步骤才连得上
                if (r.GroupKey == null && RecipeBook.IsStarred(r)) continue;

                // 同组的配方在表里是挨着的，碰到新的一组先放一行标题
                if (!string.Equals(r.GroupKey, group, StringComparison.Ordinal))
                {
                    group = r.GroupKey;
                    step = 0;
                    if (group != null)
                    {
                        List<SplitterRecipes.Recipe> steps = SplitterRecipes.All
                            .Where(x => x.GroupKey == group && SplitterRecipes.IsAvailable(x)).ToList();
                        entries.Add(new PopupEntry
                        {
                            Id = POPUP_GROUP_PREFIX + group,
                            Title = Loc.T(openGroups.Contains(group) ? "ui_popup_group_open_fmt" : "ui_popup_group_closed_fmt", Loc.T(group + "_name")),
                            Detail = Loc.T(group + "_desc"),
                            Status = Loc.T("ui_popup_steps_fmt", steps.Count),
                            Product = steps[steps.Count - 1].PrimaryOutputId
                        });
                    }
                }
                step++;
                if (group != null && !openGroups.Contains(group)) continue;
                Add(r, group == null ? r.Name : Loc.T("ui_popup_step_fmt", step, r.Name));
            }

            foreach (SplitterRecipes.Recipe r in RecipeBook.Found
                .Where(r => SplitterRecipes.IsAvailable(r) && !RecipeBook.IsStarred(r))
                .OrderBy(r => r.Name, StringComparer.CurrentCulture)) Add(r, r.Name);
            return entries;
        }

        private static void OpenRecipePopup(GameItem machine, Action onChanged)
        {
            // 每次打开都收着，只展开正在用的那一组
            openGroups.Clear();
            string current = SplitterRecipes.FindById(SplitterTank.LoadFrom(machine).SelectedRecipeId)?.GroupKey;
            if (current != null) openGroups.Add(current);

            OpenPopup(machine, Loc.T("ui_popup_title"), BuildRecipeEntries(machine), id =>
            {
                if (SplitterRecipes.FindById(id) == null) return;
                SplitterTank t = SplitterTank.LoadFrom(machine);
                t.SelectedRecipeId = id;
                t.SaveTo(machine);
                onChanged?.Invoke();
            }, () => BuildRecipeEntries(machine));
        }

        private static void OpenPopup(GameItem machine, string title, List<PopupEntry> entries, Action<string> onSelect,
            Func<List<PopupEntry>> rebuild = null)
        {
            // 配方弹窗里一条都没加星也要能打开，不然没法再加回来
            if (machine == null || (entries.Count == 0 && rebuild == null)) return;
            if (ChemFinisherUIManager.Instance != null)
            {
                popupTitle = title;
                popupEntries = entries;
                popupSelect = onSelect;
                popupRebuild = rebuild;
                ChemFinisherUIManager.Instance.OpenUI(machine);
                return;
            }
            // 没有弹窗可用的场景：直接切到下一项
            entries.RemoveAll(e => e.Id.StartsWith(POPUP_GROUP_PREFIX, StringComparison.Ordinal));
            if (entries.Count == 0) return;
            int cur = entries.FindIndex(e => e.Selected);
            onSelect(entries[(cur + 1) % entries.Count].Id);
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
            popupEntries = null;
            popupSelect = null;
            popupRebuild = null;
            RecipeBar.Hide(ChemFinisherUIManager.Instance);
        }

        // 弹窗现在开着的是不是我们的「选择配方」（只有它能重新列）
        internal static bool IsRecipePopup(ChemFinisherUIManager ui) =>
            ui != null && popupEntries != null && popupRebuild != null && IsSplitter(ui.currentItem);

        internal static void RefreshRecipePopup(ChemFinisherUIManager ui, bool toTop)
        {
            if (!IsRecipePopup(ui)) return;
            popupEntries = popupRebuild();
            FillPopup(ui);
            if (toTop) ScrollToTop(ui);
        }

        private static void ScrollToTop(ChemFinisherUIManager ui)
        {
            ScrollRect sr = ui.LayoutGroup.GetComponentInParent<ScrollRect>(includeInactive: true);
            if (sr == null || sr.content != ui.LayoutGroup.transform) return;
            sr.StopMovement();
            RectTransform rt = (RectTransform)ui.LayoutGroup.transform;
            rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, 0f);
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
            if (popupEntries == null) return false;

            ui.UIPanel.gameObject.SetActive(true);
            EmporiumAudioPlayer.Instance?.audioButton1?.Play();
            ui.currentItem = machine;

            TextMeshProUGUI header = FindHeaderTmp(ui);
            if (header != null)
            {
                if (!headerOwnedByUs) savedHeaderTitle = header.text;
                header.text = popupTitle;
                headerOwnedByUs = true;
            }

            if (popupRebuild != null) RecipeBar.Show(ui);
            else RecipeBar.Hide(ui);
            FillPopup(ui);
            ScrollToTop(ui);
            return false;
        }

        private static void ClearPopup(ChemFinisherUIManager ui)
        {
            for (int i = ui.LayoutGroup.transform.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(ui.LayoutGroup.transform.GetChild(i).gameObject);
        }

        private static void FillPopup(ChemFinisherUIManager ui)
        {
            ClearPopup(ui);
            if (popupRebuild != null)
            {
                try
                {
                    RecipeGrid.Fill(ui, popupEntries, id =>
                    {
                        EmporiumAudioPlayer.Instance?.audioButton2?.Play();
                        ui.OnChemRecipeSelected(POPUP_ENTRY_PREFIX + id);
                    });
                    return;
                }
                catch (Exception e)
                {
                    // 表格出了岔子就照原版那样一行行列，照样能选
                    ModEntry.Instance?.Log?.Error("recipe grid: " + e);
                    ClearPopup(ui);
                }
            }

            foreach (PopupEntry entry in popupEntries)
            {
                GameObject go = UnityEngine.Object.Instantiate(ui.ChemFinishElementPrefab, ui.LayoutGroup.transform);
                ChemFinishElement elem = go.GetComponent<ChemFinishElement>();
                if (elem == null) continue;

                elem.identifier = POPUP_ENTRY_PREFIX + entry.Id;
                if (elem.displayTMP != null)
                    elem.displayTMP.text = (entry.Selected ? Loc.T("ui_popup_selected_prefix") : "") + entry.Title;
                if (elem.volumeTMP != null) elem.volumeTMP.text = entry.Detail;
                if (elem.dryTMP != null) elem.dryTMP.text = entry.Status;
            }
        }

        internal static bool HandlePopupSelect(ChemFinisherUIManager ui, string identifier)
        {
            if (ui?.currentItem == null || !IsSplitter(ui.currentItem)) return true;
            if (string.IsNullOrEmpty(identifier) || !identifier.StartsWith(POPUP_ENTRY_PREFIX, StringComparison.Ordinal)) return true;

            string id = identifier.Substring(POPUP_ENTRY_PREFIX.Length);
            if (id.StartsWith(POPUP_GROUP_PREFIX, StringComparison.Ordinal))
            {
                // 点的是分组标题：展开或收起，弹窗不关，滚动位置也不动
                if (popupRebuild == null) return false;
                string group = id.Substring(POPUP_GROUP_PREFIX.Length);
                if (!openGroups.Remove(group)) openGroups.Add(group);
                RefreshRecipePopup(ui, toTop: false);
                return false;
            }

            Action<string> select = popupSelect;
            if (ui.UIPanel != null) ui.UIPanel.SetActive(false);
            RestoreHeaderIfOwned();
            select?.Invoke(id);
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
                    SyncPowerCost(item);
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
                else if (IsLosslessModule(item))
                {
                    item.name = Loc.T("lossless_module_name");
                    item.shortDescription = Loc.T("lossless_module_desc");
                    item.flavorText = "";
                    HookLosslessModuleInteractions(item);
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
