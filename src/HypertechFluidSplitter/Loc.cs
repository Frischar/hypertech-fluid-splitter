namespace HypertechFluidSplitter
{
    public static class Loc
    {
        public static string T(string key) => ModHelper.GetLocalized(Ids.MOD, key);

        public static string T(string key, params object[] args) => ModHelper.GetLocalized(Ids.MOD, key, args);

        public static string LiquidName(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId)) return "";
            if (Liquid.LiquidDict != null && Liquid.LiquidDict.TryGetValue(liquidId, out Liquid l)
                && l != null && !string.IsNullOrEmpty(l.displayName))
            {
                return l.displayName;
            }
            return liquidId;
        }
    }
}
