using System;

namespace HypertechFluidSplitter
{
    public class ModEntry : IMod
    {
        public static ModEntry Instance { get; private set; }
        public ModManifest Manifest { get; private set; }
        public ModLog Log { get; private set; }

        public void Init(ModManifest manifest)
        {
            Instance = this;
            Manifest = manifest;
            Log = new ModLog(manifest);
        }

        public void OnEnable()
        {
            Settings.Register();
            ModHook.OnModItemDirectoryInit += SplitterMachine.RegisterItems;
            ModHook.OnModConfigApplied += SplitterMachine.OnConfigApplied;
            ModHook.OnGameLoadedLate += OnGameLoadedLate;
            ModHook.OnCreateTooltipLate += SplitterMachine.OnTooltip;
            ModHook.OnModAssetsLoaded += OnAssetsLoaded;

            RegisterDebug(false);
        }

        public void OnDisable()
        {
            ModHook.OnModItemDirectoryInit -= SplitterMachine.RegisterItems;
            ModHook.OnModConfigApplied -= SplitterMachine.OnConfigApplied;
            ModHook.OnGameLoadedLate -= OnGameLoadedLate;
            ModHook.OnCreateTooltipLate -= SplitterMachine.OnTooltip;
            ModHook.OnModAssetsLoaded -= OnAssetsLoaded;
            ModHelper.RemoveDebugFunctions(Ids.MOD);
            SplitterMachine.RestoreHeaderIfOwned();
        }

        private static void OnAssetsLoaded(LoadedMod mod)
        {
            if (mod?.Manifest?.ID != Ids.MOD) return;
            RegisterDebug(true);
        }

        private static void OnGameLoadedLate()
        {
            SplitterMachine.RefreshSavedItems();
            HypertechPatches.RefreshSavedTargetHooks();
            RegisterDebug(true);
        }

        private static void RegisterDebug(bool localized)
        {
            ModHelper.RemoveDebugFunctions(Ids.MOD);

            AddBtn(localized ? Loc.T("debug_spawn_splitter") : "hfs_spawn_splitter", () => SpawnOwned(Ids.SPLITTER));
            AddBtn(localized ? Loc.T("debug_spawn_solvent") : "hfs_spawn_solvent", () => SpawnOwned(Ids.SOLVENT));
            AddBtn(localized ? Loc.T("debug_spawn_lossless") : "hfs_spawn_lossless_module", () => SpawnOwned(Ids.LOSSLESS_MODULE));
            AddBtn(localized ? Loc.T("debug_call_smuggler") : "hfs_call_smuggler", CallHypertechSmuggler);
            AddBtn(localized ? Loc.T("debug_spawn_kit") : "hfs_spawn_test_kit", SpawnTestKit);
        }

        private static void AddBtn(string label, Action act) =>
            ModHelper.AddDebugFunction(Ids.MOD, ModHelper.DEBUG_CATEGORY_MODDING, label, act);

        private static GameItem SpawnOwned(string id)
        {
            if (EmporiumEntry.Instance == null) return null;
            GameItem item = ModHelper.SpawnItem(id);
            if (item == null) return null;
            ModHelper.SetItemOwnerShip(item, true);
            ModHelper.MoveItemToInventory(item);
            if (item.parentInventory == null)
            {
                item.Destroy();
                return null;
            }
            return item;
        }

        private static void CallHypertechSmuggler()
        {
            if (PlayerStore.Instance?.storeClientManager == null) return;
            StoreClient client = StoreClientListSupplier.CreateHypertechSmuggler();
            if (client != null) PlayerStore.Instance.storeClientManager.AddNextClient(client);
        }

        private static void SpawnTestKit()
        {
            if (EmporiumEntry.Instance == null) return;
            SpawnOwned(Ids.SPLITTER);
            SpawnOwned(Ids.SOLVENT);
            SpawnOwned(Ids.VANILLA_HYPERTECH_ELECTRONIC);

            // Spawn a Hypertech Energy Cell upgraded to 32 kJ output so 24 kJ works immediately
            GameItem cell = DirectoryMaster.Item(Ids.VANILLA_HYPERTECH_BATTERY);
            if (cell != null)
            {
                HypertechBatteryHelper.SetOutput(cell, 32);
                ModHelper.SetItemOwnerShip(cell, true);
                ModHelper.MoveItemToInventory(cell);
                if (cell.parentInventory == null) cell.Destroy();
            }

            // Spawn a sample mixed jug (dream_cap_mush + alcohol + methylol + reducing_agent + water + microbes)
            GameItem jug = DirectoryMaster.Item("large_bottled_water");
            if (jug != null)
            {
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_WATER, 400000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_ALCOHOL, 600000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_DREAM_CAP_MUSH, 100000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_METHYLOL, 200000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_REDUCING_AGENT, 200000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_LIPOBOND_AGENT, 50000);
                WaterHelper.AddLiquid(jug, Liquid.LIQUID_MICROBE, 50000);
                WaterFeatureHelper.OnLiquidChanged(jug, exposeFeature: true);
                SpriteHelper.UpdateWaterContainerSprite(jug);
                ModHelper.SetItemOwnerShip(jug, true);
                ModHelper.MoveItemToInventory(jug);
                if (jug.parentInventory == null) jug.Destroy();
            }

            // Spawn an empty 100 mL graduated cylinder for immediate export testing
            GameItem cyl = DirectoryMaster.Item("100ml_cylinder");
            if (cyl != null)
            {
                ModHelper.SetItemOwnerShip(cyl, true);
                ModHelper.MoveItemToInventory(cyl);
                if (cyl.parentInventory == null) cyl.Destroy();
            }
        }
    }
}
