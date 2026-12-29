using System;
using System.Collections.Generic;
using System.Linq;

namespace HypertechFluidSplitter
{
    // 查找化学配方：拿一个谁也看不见的容器，把现有的液体随机乱炖，看会反应出什么，再一样样拿掉，剩下的就是配方。
    // 只调游戏自己的反应入口，装着的模组怎么挂上去的都算数，不用认识它们。
    public sealed class RecipeFinder : IDisposable
    {
        private const int POTS = 20000;      // 一共炖多少锅
        private const int MAX_POT = 60;      // 一锅最多几种液体
        private const int FAVOR = 4;         // 当过原料的液体，最多多放几倍
        private const int COLD = 15;         // 百分之多少的锅是冷的
        private const int BASED = 40;        // 百分之多少的锅拿一样当底，别的都是少量
        private const int MEASURE_UL = 4_000_000; // 量比例时放大到这么多，免得取整差太多
        private const int MIN_POT = 3;
        private const int MIN_UL = 1000;
        private const int MAX_UL = 600_000;
        private const float POTS_SHARE = 0.85f; // 乱炖在进度条里占多少，剩下的是量比例

        // 炖锅的温度：常温到 160 度最密，冷的和烧的各留几档
        private static readonly double[] Temps = new[] { -15.0, 5.0 }
            .Concat(Enumerable.Range(0, 29).Select(k => 20.0 + 5 * k))
            .Concat(new[] { 180.0, 210.0, 260.0, 320.0 }).ToArray();

        // 每种液体先单独在这几个温度煮一遍
        private static readonly double[] Alone = { -15.0, 60.0, 90.0, 120.0, 160.0, 320.0 };

        private static readonly double[] Scales = { 1 / 30.0, 0.1, 0.3, 3.0, 10.0, 30.0 };

        // 只剩这些的反应不算配方
        private static readonly HashSet<string> Waste = new HashSet<string>
        {
            "debris", "plant_matter", "physical_contaminant", "chemical_contaminant", "water",
            "ia_ice", "nc_fission_products"
        };

        // 一起出来时让位给别的产物
        private static readonly HashSet<string> Plain = new HashSet<string> { "acid", "base", "mineral" };

        // 试煮用的容器。补丁靠它认人，跳过刷新贴图
        public static GameItem Box { get; private set; }

        private struct Part
        {
            public int Liquid;
            public int Ul;
        }

        private sealed class Find
        {
            public int[] Need;         // 从小到大
            public int Product;
            public int Temp;           // Temps 里的第几档
            public List<Part> Pot;
            public bool[] Seen = new bool[Temps.Length];  // 乱炖时确认过，这一档温度它自己就能反应
            public bool[] Works;       // 每一档温度能不能反应
            public bool Real;          // 不是几条别的反应连起来的
        }

        private readonly Random random;
        private readonly string[] ids;
        private readonly TagState[] tags;
        private readonly TagState temperature;
        private readonly Liquid[] volatiles;   // 会蒸发的液体
        private readonly double[] boilingPoints;
        private readonly HashSet<string> ownTags;
        private readonly int[] result;
        private readonly List<Find> finds = new List<Find>();
        private readonly Dictionary<int, List<Find>> byProduct = new Dictionary<int, List<Find>>();
        private readonly IEnumerator<int> work;
        private readonly int[] favor;  // 每种液体当过几条配方的原料
        private int ticks = 1; // 有的模组能把反应调慢，那时一次要多煮几下

        public float Progress { get; private set; }
        public int Boiled { get; private set; }
        public int Failed { get; private set; }
        public string FirstError { get; private set; }
        public List<SplitterRecipes.Recipe> Recipes { get; private set; }

        public RecipeFinder(GameItem box, int seed)
        {
            Box = box;
            random = new Random(seed);
            var liquids = Liquid.Liquids.Where(l => l != null && RecipeBook.IsPlainId(l.identifier)).ToList();
            ids = liquids.Select(l => l.identifier).ToArray();
            tags = liquids.Select(l => box.state.GetTag(l.currentPart).Enable()).ToArray();
            volatiles = Liquid.Liquids.Where(l => l != null && l.isEvaporative).ToArray();
            boilingPoints = volatiles.Select(l => l.boilingPoint).ToArray();
            result = new int[ids.Length];
            favor = new int[ids.Length];
            temperature = box.state.GetTag(ChemicalHelper.CONTAINER_TEMP_TAG).Enable();
            box.SyncModifiedState();
            ownTags = new HashSet<string>(box.state.dict.Keys);
            work = Work().GetEnumerator();
        }

        // 往下煮一次；都煮完了返回 false
        public bool Step() => work.MoveNext();

        public void Dispose()
        {
            GameItem box = Box;
            Box = null;
            box?.Destroy();
        }

        // ---------- 煮 ----------

        // wanted：在等哪样产物。反应被调慢时要多煮几下，它一出来就停，免得又接着变成别的，把比例带偏
        private void Boil(List<Part> pot, double temp, int wanted = -1)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                tags[i].valueInt = 0;
                tags[i].valueEnabled = true;
            }
            foreach (Part p in pot) tags[p.Liquid].valueInt = p.Ul;
            temperature.valueDouble = temp;
            // 煮的这一下先把沸点抬到够不着，免得把蒸掉的当成用掉的；煮完马上还原
            foreach (Liquid l in volatiles) l.boilingPoint = double.MaxValue;
            try
            {
                for (int k = 0; k < ticks; k++)
                {
                    Boiled++;
                    ChemicalHelper.HandleTemperatureReaction(Box);
                    if (wanted >= 0 && tags[wanted].valueInt > 0) break;
                }
            }
            catch (Exception e)
            {
                Failed++;
                if (FirstError == null) FirstError = e.ToString();
            }
            finally
            {
                for (int i = 0; i < volatiles.Length; i++) volatiles[i].boilingPoint = boilingPoints[i];
            }
            for (int i = 0; i < tags.Length; i++) result[i] = tags[i].valueInt;

            // 反应时顺手记在容器上的东西（冻了多久之类）不带到下一锅
            DropNewTags(Box.state);
            if (Box.modifiedState != Box.state) DropNewTags(Box.modifiedState);
        }

        private void DropNewTags(TagSystem state)
        {
            if (state.dict.Count == ownTags.Count) return;
            foreach (string key in state.dict.Keys.Where(k => !ownTags.Contains(k)).ToList()) state.dict.Remove(key);
        }

        private bool Makes(List<Part> pot, double temp, int product)
        {
            Boil(pot, temp, product);
            return result[product] > 0;
        }

        // ---------- 乱炖、拆、量 ----------

        private IEnumerable<int> Work()
        {
            foreach (int _ in CheckPace()) yield return 0;

            int alone = ids.Length * Alone.Length;
            for (int n = 0; n < alone + POTS; n++)
            {
                Progress = POTS_SHARE * n / (alone + POTS);
                List<Part> pot;
                int temp;
                if (n < alone)
                {
                    pot = new List<Part> { new Part { Liquid = n / Alone.Length, Ul = MAX_UL } };
                    temp = Array.IndexOf(Temps, Alone[n % Alone.Length]);
                }
                else
                {
                    pot = RandomPot();
                    // 冷的只有两档，单独多煮些
                    temp = random.Next(100) < COLD ? random.Next(2) : 2 + random.Next(Temps.Length - 2);
                }
                Boil(pot, Temps[temp]);
                yield return 0;

                var inPot = new HashSet<int>(pot.Select(p => p.Liquid));
                List<int> fresh = Enumerable.Range(0, result.Length).Where(x => result[x] > 0 && !inPot.Contains(x)).ToList();
                foreach (int product in fresh)
                {
                    bool explained = false;
                    if (byProduct.TryGetValue(product, out List<Find> known))
                    {
                        foreach (Find f in known)
                        {
                            if (!f.Need.All(inPot.Contains)) continue;
                            if (!f.Seen[temp])
                            {
                                f.Seen[temp] = Makes(pot.Where(p => f.Need.Contains(p.Liquid)).ToList(), Temps[temp], product);
                                yield return 0;
                            }
                            explained = f.Seen[temp];
                            if (explained) break;
                        }
                    }
                    if (explained) continue;

                    var least = new List<Part>(pot);
                    foreach (int _ in Reduce(least, temp, product)) yield return 0;
                    Note(least, temp, product);
                }
            }

            foreach (int _ in Unchain()) yield return 0;

            for (int n = 0; n < finds.Count; n++)
            {
                Progress = POTS_SHARE + (1f - POTS_SHARE) * n / finds.Count;
                foreach (int _ in Scan(finds[n])) yield return 0;
            }
            foreach (int _ in KeepRealOnes()) yield return 0;

            var recipes = new List<SplitterRecipes.Recipe>();
            foreach (IGrouping<string, Find> group in finds.Where(f => f.Real).GroupBy(f => string.Join("+", f.Need)))
            {
                Find main = group.Where(f => !Waste.Contains(ids[f.Product]))
                    .OrderBy(f => Plain.Contains(ids[f.Product]) ? 1 : 0)
                    .ThenByDescending(f => f.Works.Count(w => w)) // 温度范围窄的多半是它又变成的
                    .ThenBy(f => ids[f.Product], StringComparer.Ordinal).FirstOrDefault();
                if (main == null || (main.Need.Length == 1 && ids[main.Product] == "mineral")) continue; // 烧剩的灰不算
                foreach (int _ in Tune(main)) yield return 0;
                SplitterRecipes.Recipe r = Measure(main);
                if (r != null) recipes.Add(r);
            }
            Recipes = recipes;
            Progress = 1f;
        }

        // 反应被调慢时，同一锅连煮几次结果会时有时无。找出一次要煮几下才稳
        private IEnumerable<int> CheckPace()
        {
            foreach (int pace in new[] { 1, 2, 5, 10 })
            {
                ticks = pace;
                bool steady = true;
                for (int n = 0; n < 40 && steady; n++)
                {
                    List<Part> pot = RandomPot();
                    double temp = Temps[random.Next(Temps.Length)];
                    string first = null;
                    for (int k = 0; k < 4 && steady; k++)
                    {
                        Boil(pot, temp);
                        yield return 0;
                        var inPot = new HashSet<int>(pot.Select(p => p.Liquid));
                        string made = string.Join(",", Enumerable.Range(0, result.Length).Where(x => result[x] > 0 && !inPot.Contains(x)));
                        if (first == null) first = made;
                        steady = made == first;
                    }
                }
                if (steady) break;
            }
        }

        private List<Part> RandomPot()
        {
            int most = Math.Min(MAX_POT, ids.Length);
            int size = (int)Math.Round(MIN_POT * Math.Exp(random.NextDouble() * Math.Log(most / (double)MIN_POT)));
            var picked = new HashSet<int>();
            while (picked.Count < size)
            {
                int i = random.Next(ids.Length);
                if (random.Next(1 + FAVOR) <= Math.Min(FAVOR, favor[i])) picked.Add(i);
            }
            List<Part> pot = picked.Select(i => new Part
            {
                Liquid = i,
                Ul = (int)(MIN_UL * Math.Exp(random.NextDouble() * Math.Log(MAX_UL / (double)MIN_UL)))
            }).ToList();
            if (random.Next(100) < BASED)
            {
                // 三样里挑最常当原料的那样当底
                int k = Enumerable.Range(0, 3).Select(_ => random.Next(pot.Count)).OrderByDescending(j => favor[pot[j].Liquid]).First();
                double others = pot.Sum(p => (double)p.Ul) - pot[k].Ul;
                pot[k] = new Part { Liquid = pot[k].Liquid, Ul = (int)(others * (1.0 + 3.0 * random.NextDouble())) + 1 };
            }
            return pot;
        }

        // 成半成半地拿掉用不上的，再试试能不能拿别的原料顶替（只是用来冲淡的那些）
        private IEnumerable<int> Reduce(List<Part> pot, int temp, int product)
        {
            double t = Temps[temp];
            for (int chunk = Math.Max(1, pot.Count / 2); ;)
            {
                bool cut = false;
                for (int at = 0; at < pot.Count && pot.Count > 1;)
                {
                    List<Part> rest = pot.Take(at).Concat(pot.Skip(at + chunk)).ToList();
                    bool ok = rest.Count > 0 && Makes(rest, t, product);
                    yield return 0;
                    if (ok)
                    {
                        pot.Clear();
                        pot.AddRange(rest);
                        cut = true;
                    }
                    else at += chunk;
                }
                if (chunk == 1 && !cut) break;
                chunk = Math.Max(1, chunk / 2);
            }

            for (bool again = true; again && pot.Count > 1;)
            {
                again = false;
                foreach (Part gone in pot.ToList())
                {
                    List<Part> rest = pot.Where(p => p.Liquid != gone.Liquid).ToList();
                    for (int k = 0; k < rest.Count && !again; k++)
                    {
                        var filled = new List<Part>(rest);
                        filled[k] = new Part { Liquid = rest[k].Liquid, Ul = rest[k].Ul + gone.Ul };
                        again = Makes(filled, t, product);
                        yield return 0;
                        if (!again) continue;
                        pot.Clear();
                        pot.AddRange(filled);
                    }
                    if (again) break;
                }
            }
        }

        private void Note(List<Part> pot, int temp, int product)
        {
            int[] need = pot.Select(p => p.Liquid).OrderBy(i => i).ToArray();
            if (!byProduct.TryGetValue(product, out List<Find> known)) byProduct[product] = known = new List<Find>();
            if (known.Any(f => f.Need.SequenceEqual(need))) return;
            var find = new Find { Need = need, Product = product, Temp = temp, Pot = pot };
            find.Seen[temp] = true;
            foreach (int i in need) favor[i]++;
            known.Add(find);
            finds.Add(find);
        }

        // 两步连在一锅里反应的，把头一步的产物直接放进去，看能不能省掉头一步的原料
        private IEnumerable<int> Unchain()
        {
            for (int n = 0; n < finds.Count; n++)
            {
                Find f = finds[n];
                if (f.Need.Length < 2) continue;
                foreach (Find first in finds.ToList())
                {
                    if (first.Product == f.Product || f.Need.Contains(first.Product) || !first.Need.All(f.Need.Contains)) continue;
                    foreach (int gone in first.Need)
                    {
                        List<Part> pot = f.Pot.Select(p => p.Liquid == gone ? new Part { Liquid = first.Product, Ul = p.Ul } : p).ToList();
                        bool ok = Makes(pot, Temps[f.Temp], f.Product);
                        yield return 0;
                        if (!ok) continue;
                        foreach (int _ in Reduce(pot, f.Temp, f.Product)) yield return 0;
                        Note(pot, f.Temp, f.Product);
                    }
                }
            }
        }

        private IEnumerable<int> Scan(Find f)
        {
            f.Works = new bool[Temps.Length];
            for (int t = 0; t < Temps.Length; t++)
            {
                f.Works[t] = Makes(f.Pot, Temps[t], f.Product);
                yield return 0;
            }
        }

        // 同一个温度下，几条小反应连起来也能得到的，就不是单独一条配方
        private IEnumerable<int> KeepRealOnes()
        {
            for (int t = 0; t < Temps.Length; t++)
            {
                List<Find> now = finds.Where(f => f.Works[t]).ToList();
                now = now.Where(f => !now.Any(o => o.Product == f.Product && o.Need.Length < f.Need.Length
                    && o.Need.All(f.Need.Contains))).ToList();
                var keep = new List<Find>(now);
                foreach (Find f in now.OrderByDescending(f => f.Need.Length))
                {
                    var have = new HashSet<int>(f.Need);
                    for (bool more = true; more && !have.Contains(f.Product);)
                    {
                        more = false;
                        foreach (Find o in keep)
                        {
                            if (o == f || have.Contains(o.Product) || !o.Need.All(have.Contains)) continue;
                            have.Add(o.Product);
                            more = true;
                        }
                    }
                    if (have.Contains(f.Product)) keep.Remove(f);
                }
                foreach (Find f in keep)
                {
                    if (!f.Real) f.Temp = t;
                    f.Real = true;
                }
                yield return 0;
            }
        }

        // 调各样原料的量，直到出得最多、垫着的最少
        private IEnumerable<int> Tune(Find f)
        {
            Boil(f.Pot, Temps[f.Temp], f.Product);
            Score(f, f.Pot, out double yield, out double spare);
            yield return 0;
            for (int t = 0; t < Temps.Length; t++)
            {
                if (!f.Works[t] || t == f.Temp) continue;
                Boil(f.Pot, Temps[t], f.Product);
                yield return 0;
                if (!Score(f, f.Pot, out double y, out double s) || !Better(y, s, yield, spare)) continue;
                f.Temp = t;
                yield = y;
                spare = s;
            }
            for (int round = 0; round < 3; round++)
            {
                bool better = false;
                for (int k = 0; k < f.Pot.Count; k++)
                {
                    foreach (double scale in Scales)
                    {
                        double ul = f.Pot[k].Ul * scale;
                        if (ul < MIN_UL || ul > MAX_UL * 2) continue;
                        var pot = new List<Part>(f.Pot);
                        pot[k] = new Part { Liquid = pot[k].Liquid, Ul = (int)ul };
                        Boil(pot, Temps[f.Temp], f.Product);
                        yield return 0;
                        if (!Score(f, pot, out double y, out double s) || !Better(y, s, yield, spare)) continue;
                        f.Pot = pot;
                        yield = y;
                        spare = s;
                        better = true;
                    }
                }
                if (!better) break;
            }
        }

        private static bool Better(double yield, double spare, double oldYield, double oldSpare) =>
            yield > oldYield * 1.002 || (yield > oldYield * 0.998 && spare < oldSpare * 0.99);

        // yield：每用掉一份原料出多少产物；spare：没用掉的有多少
        private bool Score(Find f, List<Part> pot, out double yield, out double spare)
        {
            double used = 0.0, left = 0.0;
            foreach (Part p in pot)
            {
                int d = p.Ul - result[p.Liquid];
                if (d > 0) used += d;
                else left += p.Ul;
            }
            yield = used > 0.0 ? result[f.Product] / used : 0.0;
            spare = used > 0.0 ? left / used : 0.0;
            return result[f.Product] > 0;
        }

        // 把一锅的增减化成整数配比。分流器一条配方最多三样原料、一样催化剂、两样产物，装不下的不要
        private SplitterRecipes.Recipe Measure(Find f)
        {
            double grow = MEASURE_UL / (double)f.Pot.Max(p => p.Ul);
            List<Part> pot = f.Pot.Select(p => new Part { Liquid = p.Liquid, Ul = (int)(p.Ul * grow) }).ToList();
            if (!Makes(pot, Temps[f.Temp], f.Product))
            {
                pot = f.Pot;
                if (!Makes(pot, Temps[f.Temp], f.Product)) return null;
            }

            var used = new List<KeyValuePair<string, long>>();
            string catalyst = null;
            foreach (Part p in pot.OrderBy(p => ids[p.Liquid], StringComparer.Ordinal))
            {
                long d = p.Ul - result[p.Liquid];
                if (d > 0L) used.Add(new KeyValuePair<string, long>(ids[p.Liquid], d));
                else if (catalyst == null) catalyst = ids[p.Liquid];
                else return null;
            }
            var made = new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>(ids[f.Product], result[f.Product]) };
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] > 0 && i != f.Product && !f.Need.Contains(i))
                    made.Add(new KeyValuePair<string, long>(ids[i], result[i]));
            }
            if (used.Count == 0 || used.Count > 3 || made.Count > 2) return null;

            long[] parts = ToParts(used.Concat(made).Select(p => p.Value).ToArray());
            if (parts == null) return null;
            return RecipeBook.Create(
                used.Select((p, k) => new KeyValuePair<string, long>(p.Key, parts[k])).ToList(), catalyst,
                made.Select((p, k) => new KeyValuePair<string, long>(p.Key, parts[used.Count + k])).ToList());
        }

        // 化成最小的整数比；游戏里每次反应按微升取整，差一点点算对上
        internal static long[] ToParts(long[] amounts)
        {
            double least = amounts.Min();
            if (least <= 0.0) return null;
            for (int m = 1; m <= 40; m++)
            {
                double[] scaled = amounts.Select(a => a * m / least).ToArray();
                double slack = m < 20 ? 0.03 : 0.0;
                if (scaled.All(v => Math.Abs(v - Math.Round(v)) <= slack * Math.Max(1.0, v) + 0.02 && v < 1000.0))
                    return scaled.Select(v => (long)Math.Round(v)).ToArray();
            }
            return null;
        }
    }
}
