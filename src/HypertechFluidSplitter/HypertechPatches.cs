using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace HypertechFluidSplitter
{
    // Minimal, idempotent Harmony patches for:
    // 1. Vanilla hypertech_electronic targeting our Splitter (+200 L per upgrade).
    // 2. Vanilla LIQUID_CONTAINER_TAG click-to-pour onto our Splitter (free, 0 kJ, 0 solvent).
    // 3. Vanilla Hypertech Smuggler guaranteed extra shelf stock (1 Splitter + 1 Universal Solvent per visit).
    // 4. Safe ChemFinisherUIManager popup reuse (strictly scoped to Ids.SPLITTER).
    public static class HypertechPatches
    {
        private sealed class Marker { }

        private static readonly ConditionalWeakTable<GameItem, Marker> PatchedElectronics =
            new ConditionalWeakTable<GameItem, Marker>();
        private static readonly ConditionalWeakTable<GameItem, Marker> PatchedContainers =
            new ConditionalWeakTable<GameItem, Marker>();

        // NOTE: MaterialDirectory.HypertechElectronic() runs BEFORE ItemDirectory assigns item.identifier,
        // so skipIdCheck MUST be true when called from the factory Postfix.
        public static void AttachHypertechElectronic(GameItem item, bool skipIdCheck = false)
        {
            if (item == null) return;
            if (!skipIdCheck && item.identifier != Ids.VANILLA_HYPERTECH_ELECTRONIC) return;
            if (PatchedElectronics.TryGetValue(item, out _)) return;
            PatchedElectronics.Add(item, new Marker());

            item.mayThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                item.mayThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)SplitterMachine.CanUpgradeWithHypertechElectronic);

            item.canThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                item.canThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)SplitterMachine.CanUpgradeWithHypertechElectronic);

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

            item.mayThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                item.mayThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)SplitterMachine.CanPourContainerIntoSplitter);

            item.canThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                item.canThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)SplitterMachine.CanPourContainerIntoSplitter);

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

    // Add guaranteed Splitter (4x4) + Universal Solvent (2x3) onto the Hypertech Smuggler's table
    // BEFORE the 5 vanilla random picks so the 18x4 front counter always has room for both.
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
                    PlayerStore.Instance.AddDirectSellingItemToTable(Ids.SPLITTER);
                    PlayerStore.Instance.AddDirectSellingItemToTable(Ids.SOLVENT);
                }
                origEnd?.Invoke();
            };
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

    [HarmonyPatch(typeof(ChemFinisherUIManager), nameof(ChemFinisherUIManager.HideUI))]
    public static class PatchSplitterPopupHide
    {
        public static void Postfix() => SplitterMachine.RestoreHeaderIfOwned();
    }
}
