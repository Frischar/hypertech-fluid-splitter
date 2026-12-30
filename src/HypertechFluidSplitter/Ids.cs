namespace HypertechFluidSplitter
{
    public static class Ids
    {
        public const string MOD = "hypertech_fluid_splitter";

        // Registered mod item IDs (persisted in saves; never rename)
        public const string SPLITTER = MOD + ".hypertech_fluid_splitter";
        public const string SOLVENT = MOD + ".universal_solvent";
        public const string LOSSLESS_MODULE = MOD + ".lossless_separation_module";

        // Sprite keys under Textures/Items/ (native 1x = 16 px/cell)
        public const string SPRITE_SPLITTER = "hypertech_fluid_splitter";
        public const string SPRITE_SOLVENT = "universal_solvent";
        public const string SPRITE_LOSSLESS_MODULE = "lossless_separation_module";

        // Persistent GameItem TagState keys
        public const string TAG_SPLITTER = "HFS_SPLITTER_TAG";
        public const string TAG_SOLVENT = "HFS_UNIVERSAL_SOLVENT_TAG";
        public const string TAG_LAYERS_STR = "HFS_LAYERS_STR";               // Ordered bottom->top: "id:ul;id2:ul2"
        public const string TAG_STORED_UL_LONG = "HFS_STORED_UL_LONG";       // Cached total stored uL for O(1) hover checks
        public const string TAG_UPGRADES_INT = "HFS_UPGRADES_INT";           // Count of hypertech_electronic upgrades
        public const string TAG_SOLVENT_UNITS_LONG = "HFS_SOLVENT_TENTHS_UL";// Solvent in 0.0001 mL (0.1 uL) units
        public const string TAG_RECIPE_STR = "HFS_SELECTED_RECIPE_STR";      // Selected in-tank synthesis recipe ID
        public const string TAG_LOSSLESS_MODULE = "HFS_LOSSLESS_MODULE_TAG"; // 无损液滴分离模组（物品自身的标记）
        public const string TAG_LOSSLESS_BOOL = "HFS_LOSSLESS_BOOL";         // 分流器已装无损模组，不再消耗万能溶剂
        public const string TAG_MIX_STR = "HFS_MIX_STR";                     // 调配页当前的配方
        public const string TAG_MIX_PRESETS_STR = "HFS_MIX_PRESETS_STR";     // 玩家存在这台机器上的调配预设
        public const string TAG_MIX_PRESET_NAMES_STR = "HFS_MIX_PRESET_NAMES_STR"; // 上面那些预设的自定义名字

        // 随存档保存的模组数据：必出的那一台分流器是否已经上过柜台
        public const string DATA_FIRST_SPLITTER_DONE = "first_splitter_done";
        // 随存档保存的模组数据：查到的配方、加了星的配方
        public const string DATA_FOUND_RECIPES = "found_recipes";
        public const string DATA_RECIPE_STARS = "recipe_stars";

        // Gameplay constants (verified against user specification)
        // 价格、耗电、溶剂消耗、出现概率是设置页的默认值，用的时候走 Settings
        public const long BASE_CAPACITY_UL = 1_000_000_000L;     // 1000 L
        public const long UPGRADE_STEP_UL = 200_000_000L;        // +200 L per hypertech_electronic
        public const long SOLVENT_BOTTLE_UNITS = 10_000_000L;    // 1000.0000 mL (1 unit = 0.0001 mL)
        public const int POWER_COST = 24;                        // 24 kJ per export or synthesis
        public const long SPLITTER_VALUE = 60000L;               // Base value 60000
        public const long SOLVENT_VALUE = 2000L;                 // Base value 2000 (1000 mL)
        public const long LOSSLESS_MODULE_VALUE = 55000L;        // 无损液滴分离模组售价
        public const int SPLITTER_RESTOCK_CHANCE = 50;           // 首次必出之后，每次来访带分流器的概率（%）
        public const int SOLVENT_CONTRABAND_LEVEL = 4;           // CONTRABAND_LEVEL_CRITICAL (highest vanilla tier)

        // Vanilla reference IDs
        public const string VANILLA_HYPERTECH_ELECTRONIC = "hypertech_electronic";
        public const string VANILLA_HYPERTECH_BATTERY = "energy_credit_hyp";
    }
}
