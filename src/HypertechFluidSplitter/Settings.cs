using System;

namespace HypertechFluidSplitter
{
    // 游戏自带的模组设置页里的四项，默认值就是不调时的数值。
    // 设置页的滑块旁边不显示数字，所以不给范围、用输入框，填超了由 Limit 收回来。
    internal static class Settings
    {
        private static ConfigEntry<int> price;
        private static ConfigEntry<int> power;
        private static ConfigEntry<int> solvent;
        private static ConfigEntry<int> restock;

        public static int PricePercent => Limit(price, 100, 1, 1000);
        public static int PowerCost => Limit(power, Ids.POWER_COST, 0, 100);
        public static int SolventPercent => Limit(solvent, 100, 0, 1000);
        public static int RestockChance => Limit(restock, Ids.SPLITTER_RESTOCK_CHANCE, 0, 100);

        // 只在造出新物品时用；已有的物品保持买到时的价
        public static long Price(long baseValue) => Math.Max(1L, baseValue * PricePercent / 100L);

        public static void Register()
        {
            if (price != null) return;
            ModConfig config = ModHelper.GetConfig(Ids.MOD);
            price = Define(config, "price_percent", 100, 1, 1000, "settings_price", "settings_price_tip");
            power = Define(config, "power_cost", Ids.POWER_COST, 0, 100, "settings_power", null);
            solvent = Define(config, "solvent_percent", 100, 0, 1000, "settings_solvent", "settings_solvent_tip");
            restock = Define(config, "restock_chance", Ids.SPLITTER_RESTOCK_CHANCE, 0, 100, "settings_restock", "settings_restock_tip");
        }

        // 分组标题不能跟着语言变，窗口标题又已经是模组名，这里留空白
        private static ConfigEntry<int> Define(
            ModConfig config, string key, int defaultValue, int min, int max, string label, string tip)
        {
            ConfigEntry<int> entry = config.Define(key, defaultValue, " ", () => Loc.T(label, min, max),
                tooltip: tip == null ? (Func<string>)null : () => Loc.T(tip));
            entry.OnChanged += value =>
            {
                int limited = Math.Max(min, Math.Min(max, value));
                if (limited != value) entry.Set(limited);
            };
            return entry;
        }

        // 设置文件可能被手动改过，读的时候也要收
        private static int Limit(ConfigEntry<int> entry, int defaultValue, int min, int max) =>
            entry == null ? defaultValue : Math.Max(min, Math.Min(max, entry.Value));
    }
}
