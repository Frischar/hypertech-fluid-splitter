namespace HypertechFluidSplitter
{
    public static class Ids
    {
        public const string MOD = "hypertech_fluid_splitter";

        // Registered mod item IDs (persisted in saves; never rename)
        public const string SPLITTER = MOD + ".hypertech_fluid_splitter";
        public const string SOLVENT = MOD + ".universal_solvent";

        // Sprite keys under Textures/Items/ (native 1x = 16 px/cell)
        public const string SPRITE_SPLITTER = "hypertech_fluid_splitter";
        public const string SPRITE_SOLVENT = "universal_solvent";

        // Persistent GameItem TagState keys
        public const string TAG_SPLITTER = "HFS_SPLITTER_TAG";
        public const string TAG_SOLVENT = "HFS_UNIVERSAL_SOLVENT_TAG";
        public const string TAG_LAYERS_STR = "HFS_LAYERS_STR";               // Ordered bottom->top: "id:ul;id2:ul2"
        public const string TAG_STORED_UL_LONG = "HFS_STORED_UL_LONG";       // Cached total stored uL for O(1) hover checks
        public const string TAG_UPGRADES_INT = "HFS_UPGRADES_INT";           // Count of hypertech_electronic upgrades
        public const string TAG_SOLVENT_UNITS_LONG = "HFS_SOLVENT_TENTHS_UL";// Solvent in 0.0001 mL (0.1 uL) units
        public const string TAG_RECIPE_STR = "HFS_SELECTED_RECIPE_STR";      // Selected in-tank synthesis recipe ID

        // Gameplay constants (verified against user specification)
        public const long BASE_CAPACITY_UL = 1_000_000_000L;     // 1000 L
        public const long UPGRADE_STEP_UL = 200_000_000L;        // +200 L per hypertech_electronic
        public const long SOLVENT_BOTTLE_UNITS = 10_000_000L;    // 1000.0000 mL (1 unit = 0.0001 mL)
        public const int POWER_COST = 24;                        // 24 kJ per export or synthesis
        public const long SPLITTER_VALUE = 60000L;               // Base value 60000
        public const long SOLVENT_VALUE = 2000L;                 // Base value 2000 (1000 mL)
        public const int SOLVENT_CONTRABAND_LEVEL = 4;           // CONTRABAND_LEVEL_CRITICAL (highest vanilla tier)

        // Vanilla reference IDs
        public const string VANILLA_HYPERTECH_ELECTRONIC = "hypertech_electronic";
        public const string VANILLA_HYPERTECH_BATTERY = "energy_credit_hyp";
    }
}
