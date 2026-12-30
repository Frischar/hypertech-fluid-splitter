using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HypertechFluidSplitter
{
    // 查到的配方和加了星的配方，都跟着存档走。
    public static class RecipeBook
    {
        private const string FOUND_PREFIX = "f:";

        private static string foundText = "";
        private static List<SplitterRecipes.Recipe> found = new List<SplitterRecipes.Recipe>();
        private static string starsText = "";
        private static List<string> stars = new List<string>();

        // 编号里带分隔符的液体存不进罐子，也写不进配方
        public static bool IsPlainId(string id) =>
            !string.IsNullOrEmpty(id) && id.IndexOfAny(new[] { ':', ';', ',', '/', '+', '>' }) < 0;

        // ---------- 查到的配方 ----------

        public static List<SplitterRecipes.Recipe> Found
        {
            get
            {
                string text = ModHelper.GetModData(Ids.MOD, Ids.DATA_FOUND_RECIPES) ?? "";
                if (text != foundText)
                {
                    foundText = text;
                    // 重复的只留一条，加过星的优先
                    var list = new List<SplitterRecipes.Recipe>();
                    foreach (SplitterRecipes.Recipe r in text.Split(';').Select(Parse).Where(r => r != null))
                    {
                        int at = list.FindIndex(x => IsTwin(x, r));
                        if (at < 0) list.Add(r);
                        else if (IsStarred(r) && !IsStarred(list[at])) list[at] = r;
                    }
                    found = list;
                }
                return found;
            }
        }

        // 新查到的并进来。乱炖有运气，这回没碰上的旧配方留着；配比变了的按新的算
        public static void Merge(List<SplitterRecipes.Recipe> fresh)
        {
            var all = new List<SplitterRecipes.Recipe>(Found);
            foreach (SplitterRecipes.Recipe r in fresh)
            {
                if (SplitterRecipes.All.Any(own => SplitterRecipes.IsAvailable(own) && Same(own, r))) continue;
                int at = all.FindIndex(x => IsTwin(x, r));
                if (at < 0) all.Add(r);
                else if (all[at].PrimaryOutputId == r.PrimaryOutputId) all[at] = r;
                else
                {
                    // 只是两样产物换了先后，留着原来那条
                    all[at].TempFrom = r.TempFrom;
                    all[at].TempTo = r.TempTo;
                }
            }
            ModHelper.SetModData(Ids.MOD, Ids.DATA_FOUND_RECIPES, string.Join(";", all.Select(Write)));
        }

        // 本来就有的配方：原料、催化剂一样，也做得出它的主产物
        private static bool Same(SplitterRecipes.Recipe own, SplitterRecipes.Recipe r) =>
            (own.PrimaryOutputId == r.PrimaryOutputId || own.ByproductOutputId == r.PrimaryOutputId)
            && new HashSet<string>(Needs(own)).SetEquals(Needs(r));

        // 查到的两条其实是一条：原料一样，主产物也一样，或者只是两样产物换了先后。同样的原料出别的，是另一条
        private static bool IsTwin(SplitterRecipes.Recipe a, SplitterRecipes.Recipe b) =>
            NeedsKey(a) == NeedsKey(b) && (a.PrimaryOutputId == b.PrimaryOutputId
                || (a.PrimaryOutputId == b.ByproductOutputId && a.ByproductOutputId == b.PrimaryOutputId));

        public static IEnumerable<string> Needs(SplitterRecipes.Recipe r) =>
            new[] { r.PrimaryInputId, r.SecondaryInputId, r.ThirdInputId, r.CatalystId }.Where(id => !string.IsNullOrEmpty(id));

        private static string NeedsKey(SplitterRecipes.Recipe r) =>
            string.Join("+", Needs(r).OrderBy(id => id, StringComparer.Ordinal));

        public static SplitterRecipes.Recipe Create(
            List<KeyValuePair<string, long>> used, string catalyst, List<KeyValuePair<string, long>> made)
        {
            var r = new SplitterRecipes.Recipe
            {
                Kind = SplitterRecipes.RecipeKind.Parts,
                Found = true,
                PrimaryInputId = used[0].Key,
                Parts1 = used[0].Value,
                CatalystId = string.IsNullOrEmpty(catalyst) ? null : catalyst,
                PrimaryOutputId = made[0].Key,
                OutParts = made[0].Value,
            };
            if (used.Count > 1)
            {
                r.SecondaryInputId = used[1].Key;
                r.Parts2 = used[1].Value;
            }
            if (used.Count > 2)
            {
                r.ThirdInputId = used[2].Key;
                r.Parts3 = used[2].Value;
            }
            if (made.Count > 1)
            {
                r.ByproductOutputId = made[1].Key;
                r.ByParts = made[1].Value;
            }
            r.MaxYield = (double)(r.OutParts + r.ByParts) / r.PartsIn;
            r.Id = FOUND_PREFIX + NeedsKey(r) + ">" + r.PrimaryOutputId;
            return r;
        }

        // 一条写成「原料:份,原料:份/催化剂/产物:份,产物:份/最低温,最高温」，温度没有就不写
        private static string Write(SplitterRecipes.Recipe r)
        {
            string Side(params (string Id, long Parts)[] side) =>
                string.Join(",", side.Where(p => !string.IsNullOrEmpty(p.Id))
                    .Select(p => p.Id + ":" + p.Parts.ToString(CultureInfo.InvariantCulture)));
            return Side((r.PrimaryInputId, r.Parts1), (r.SecondaryInputId, r.Parts2), (r.ThirdInputId, r.Parts3))
                + "/" + r.CatalystId + "/" + Side((r.PrimaryOutputId, r.OutParts), (r.ByproductOutputId, r.ByParts))
                + (r.TempFrom == null && r.TempTo == null ? "" : "/" + WriteTemp(r.TempFrom) + "," + WriteTemp(r.TempTo));
        }

        private static SplitterRecipes.Recipe Parse(string text)
        {
            string[] f = text.Split('/');
            if (f.Length != 3 && f.Length != 4) return null; // 1.1.8 存的没有温度
            List<KeyValuePair<string, long>> used = ParseSide(f[0]), made = ParseSide(f[2]);
            if (used == null || made == null || used.Count > 3 || made.Count > 2) return null;
            SplitterRecipes.Recipe r = Create(used, f[1], made);
            string[] temps = f.Length > 3 ? f[3].Split(',') : new string[0];
            if (temps.Length == 2)
            {
                r.TempFrom = ParseTemp(temps[0]);
                r.TempTo = ParseTemp(temps[1]);
            }
            return r;
        }

        private static string WriteTemp(int? temp) => temp?.ToString(CultureInfo.InvariantCulture) ?? "";

        private static int? ParseTemp(string text) =>
            int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;

        private static List<KeyValuePair<string, long>> ParseSide(string text)
        {
            var side = new List<KeyValuePair<string, long>>();
            foreach (string part in text.Split(','))
            {
                string[] f = part.Split(':');
                if (f.Length != 2 || !IsPlainId(f[0])
                    || !long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n <= 0L || n > 100_000L) return null;
                side.Add(new KeyValuePair<string, long>(f[0], n));
            }
            return side;
        }

        // ---------- 加星 ----------

        // 加了星的编号，先加的在前
        private static List<string> Stars
        {
            get
            {
                string text = ModHelper.GetModData(Ids.MOD, Ids.DATA_RECIPE_STARS) ?? "";
                if (text != starsText)
                {
                    starsText = text;
                    stars = text.Split(';').Where(s => s.Length > 1 && s[0] == '+').Select(s => s.Substring(1)).Distinct().ToList();
                }
                return stars;
            }
        }

        // 加了星的配方，新加的在前。对应的模组没开着的先不列，星还留着
        public static List<SplitterRecipes.Recipe> Starred =>
            Stars.AsEnumerable().Reverse().Select(SplitterRecipes.FindById).Where(r => r != null).ToList();

        public static bool IsStarred(SplitterRecipes.Recipe r) => Stars.Contains(r.Id);

        public static void SetStar(SplitterRecipes.Recipe r, bool on)
        {
            List<string> next = Stars.Where(id => id != r.Id).ToList();
            if (on) next.Add(r.Id);
            ModHelper.SetModData(Ids.MOD, Ids.DATA_RECIPE_STARS, string.Join(";", next.Select(id => "+" + id)));
        }
    }
}
