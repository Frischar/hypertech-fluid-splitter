using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace HypertechFluidSplitter
{
    // Minimal, idempotent Harmony patches for:
    // 1. Vanilla hypertech_electronic targeting our Splitter (+200 L per upgrade).
    // 2. Vanilla LIQUID_CONTAINER_TAG click-to-pour onto our Splitter (free, 0 kJ, 0 solvent).
    // 3. 超科技走私贩的额外货物：万能溶剂和无损模组每次都有；分流器第一次必出，之后按概率出。
    // 4. Safe ChemFinisherUIManager popup reuse (strictly scoped to Ids.SPLITTER).
    public static class HypertechPatches
    {
        private sealed class Marker { }

        private static readonly ConditionalWeakTable<GameItem, Marker> PatchedElectronics =
            new ConditionalWeakTable<GameItem, Marker>();
        private static readonly ConditionalWeakTable<GameItem, Marker> PatchedContainers =
            new ConditionalWeakTable<GameItem, Marker>();

        // 原来的判断里有一个允许就算允许，再加上我们自己的判断。
        // 不用 Delegate.Combine：别的模组包一层再调用时，只会拿到最后一个判断的结果。
        private static Func<GameItem, GameItem, bool> AlsoAllow(
            Func<GameItem, GameItem, bool> prev, Func<GameItem, GameItem, bool> extra)
        {
            if (prev == null) return extra;
            Delegate[] checks = prev.GetInvocationList();
            return (source, target) =>
            {
                foreach (Delegate check in checks)
                {
                    if (((Func<GameItem, GameItem, bool>)check)(source, target)) return true;
                }
                return extra(source, target);
            };
        }

        // NOTE: MaterialDirectory.HypertechElectronic() runs BEFORE ItemDirectory assigns item.identifier,
        // so skipIdCheck MUST be true when called from the factory Postfix.
        public static void AttachHypertechElectronic(GameItem item, bool skipIdCheck = false)
        {
            if (item == null) return;
            if (!skipIdCheck && item.identifier != Ids.VANILLA_HYPERTECH_ELECTRONIC) return;
            if (PatchedElectronics.TryGetValue(item, out _)) return;
            PatchedElectronics.Add(item, new Marker());

            item.mayThisTargetItemFunc = AlsoAllow(item.mayThisTargetItemFunc, SplitterMachine.CanUpgradeWithHypertechElectronic);
            item.canThisTargetItemFunc = AlsoAllow(item.canThisTargetItemFunc, SplitterMachine.CanUpgradeWithHypertechElectronic);

            item.onThisTargetItemFunc = (Action<GameItem, GameItem>)Delegate.Combine(
                item.onThisTargetItemFunc,
                (Action<GameItem, GameItem>)((s, t) =>
                {
                    if (SplitterMachine.CanUpgradeWithHypertechElectronic(s, t))
                        SplitterMachine.UpgradeWithHypertechElectronic(s, t);
                }));
        }

        public static void AttachLiquidContainerPour(GameItem item)
        {
            if (item == null || !item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG)) return;
            if (PatchedContainers.TryGetValue(item, out _)) return;
            PatchedContainers.Add(item, new Marker());

            item.mayThisTargetItemFunc = AlsoAllow(item.mayThisTargetItemFunc, SplitterMachine.CanPourContainerIntoSplitter);
            item.canThisTargetItemFunc = AlsoAllow(item.canThisTargetItemFunc, SplitterMachine.CanPourContainerIntoSplitter);

            item.onThisTargetItemFunc = (Action<GameItem, GameItem>)Delegate.Combine(
                item.onThisTargetItemFunc,
                (Action<GameItem, GameItem>)((s, t) =>
                {
                    if (SplitterMachine.CanPourContainerIntoSplitter(s, t))
                        SplitterMachine.PourContainerIntoSplitter(s, t);
                }));
        }

        public static void RefreshSavedTargetHooks()
        {
            void Touch(GameItem item)
            {
                if (item == null) return;
                if (item.identifier == Ids.VANILLA_HYPERTECH_ELECTRONIC)
                    AttachHypertechElectronic(item, skipIdCheck: false);
                if (item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                    AttachLiquidContainerPour(item);
            }

            if (EmporiumEntry.Instance != null)
            {
                foreach (GameItem item in EmporiumEntry.Instance.GetAllItems()) Touch(item);
            }
            foreach (GameItem item in HiddenStashHelper.GetParkedItems()) Touch(item);
        }
    }

    [HarmonyPatch(typeof(MaterialDirectory), "HypertechElectronic")]
    public static class PatchHypertechElectronic
    {
        public static void Postfix(GameItem __result) =>
            HypertechPatches.AttachHypertechElectronic(__result, skipIdCheck: true);
    }

    [HarmonyPatch(typeof(WaterHelper), nameof(WaterHelper.InitLiquidContainerItem))]
    public static class PatchWaterContainerPour
    {
        public static void Postfix(GameItem item) => HypertechPatches.AttachLiquidContainerPour(item);
    }

    // 在原版 5 件随机货物之前先摆上模组货物，保证 18x4 的柜台放得下：
    // 分流器（4x4，首次必出，之后 SPLITTER_RESTOCK_CHANCE%）、万能溶剂（2x3）、无损模组（2x2）。
    [HarmonyPatch(typeof(StoreClientListSupplier), nameof(StoreClientListSupplier.CreateHypertechSmuggler))]
    public static class PatchHypertechSmugglerStock
    {
        public static void Postfix(StoreClient __result)
        {
            if (__result?.mainDialogue == null) return;
            Dialogue tail = __result.mainDialogue;
            int guard = 0;
            while (tail.nextDialogue != null && guard++ < 16)
                tail = tail.nextDialogue;

            Action origEnd = tail.endAction;
            tail.endAction = () =>
            {
                if (PlayerStore.Instance != null)
                {
                    OfferSplitter();
                    PlayerStore.Instance.AddDirectSellingItemToTable(Ids.SOLVENT);
                    PlayerStore.Instance.AddDirectSellingItemToTable(Ids.LOSSLESS_MODULE);
                }
                origEnd?.Invoke();
            };
        }

        // 只有真正摆上了柜台才算用掉「第一次必出」；柜台满了没放下，下次来访仍然必出。
        private static void OfferSplitter()
        {
            bool firstDone = ModHelper.GetModDataBool(Ids.MOD, Ids.DATA_FIRST_SPLITTER_DONE);
            if (firstDone && !RNG.Roll(Ids.SPLITTER_RESTOCK_CHANCE)) return;
            if (PlayerStore.Instance.TryAddDirectSellingItemToTable(Ids.SPLITTER) && !firstDone)
                ModHelper.SetModDataBool(Ids.MOD, Ids.DATA_FIRST_SPLITTER_DONE, true);
        }
    }

    [HarmonyPatch(typeof(ChemFinisherUIManager), nameof(ChemFinisherUIManager.OpenUI))]
    public static class PatchSplitterPopupOpen
    {
        public static bool Prefix(ChemFinisherUIManager __instance, GameItem chemFinisherMachine) =>
            SplitterMachine.HandlePopupOpen(__instance, chemFinisherMachine);
    }

    [HarmonyPatch(typeof(ChemFinisherUIManager), nameof(ChemFinisherUIManager.OnChemRecipeSelected))]
    public static class PatchSplitterPopupSelect
    {
        public static bool Prefix(ChemFinisherUIManager __instance, string identifier) =>
            SplitterMachine.HandlePopupSelect(__instance, identifier);
    }

    // 查找配方时试煮的那个容器不用刷新纯度和贴图。
    // ChemicalHelper 里的方法不要打补丁：游戏一看到就会关掉「没变化的容器跳过反应」，夜里结算会变慢
    [HarmonyPatch(typeof(WaterFeatureHelper), nameof(WaterFeatureHelper.OnLiquidChanged))]
    public static class PatchTrialRefresh
    {
        public static bool Prefix(GameItem target) => target == null || target != RecipeFinder.Box;
    }

    [HarmonyPatch(typeof(ChemFinisherUIManager), nameof(ChemFinisherUIManager.HideUI))]
    public static class PatchSplitterPopupHide
    {
        public static void Postfix() => SplitterMachine.RestoreHeaderIfOwned();
    }
}
