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
        private const int HOT = 15;          // 百分之多少的锅在 160 度以上
        private const int BASED = 40;        // 百分之多少的锅拿一样当底，别的都是少量
        private const int MEASURE_UL = 4_000_000; // 量比例时放大到这么多，免得取整差太多
        private const double ROUND_UL = 2.0;      // 量出来的每个数最多差几微升
        private const int MIN_POT = 3;
        private const int MIN_UL = 1000;
        private const int MAX_UL = 600_000;
        private const float POTS_SHARE = 0.85f; // 乱炖在进度条里占多少，剩下的是量比例

        // 炖锅的温度：冷的两档，常温到 160 度每 5 度一档，再往上到 320 度每 10 度一档
        private const int COLD_TEMPS = 2;
        private const int HOT_TEMPS = 16;
        private static readonly double[] Temps = new[] { -15.0, 5.0 }
            .Concat(Enumerable.Range(0, 29).Select(k => 20.0 + 5 * k))
            .Concat(Enumerable.Range(1, HOT_TEMPS).Select(k => 160.0 + 10 * k)).ToArray();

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
            public bool[] Use;         // 写成配方时，在哪几档温度里挑
            public int From, To;       // 写成的配方从第几档到第几档都对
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
                    // 冷的、烧的档少又分得开，单独留几成给它们
                    int roll = random.Next(100);
                    temp = roll < COLD ? random.Next(COLD_TEMPS)
                        : roll < COLD + HOT ? Temps.Length - 1 - random.Next(HOT_TEMPS)
                        : COLD_TEMPS + random.Next(Temps.Length - COLD_TEMPS - HOT_TEMPS);
                }
                Boil(pot, Temps[temp]);
                yield return 0;
                foreach (int _ in Learn(pot, temp)) yield return 0;
            }

            // 扫温度时会冒出新的，拆连着的反应时也会，所以扫两遍
            int scanned = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (; scanned < finds.Count; scanned++)
                {
                    Progress = Math.Max(Progress, POTS_SHARE + (1f - POTS_SHARE) * scanned / finds.Count);
                    foreach (int _ in Scan(finds[scanned])) yield return 0;
                }
                if (pass > 0) break;
                foreach (int _ in Unchain()) yield return 0;
            }
            foreach (int _ in KeepRealOnes()) yield return 0;

            var recipes = new List<SplitterRecipes.Recipe>();
            foreach (IGrouping<string, Find> group in finds.Where(f => f.Real).GroupBy(f => string.Join("+", f.Need)))
            {
                // 同样的原料换个温度可能出别的东西：前面的配方里没有的产物，单独再写一条
                List<Find> made = group.Where(f => !Waste.Contains(ids[f.Product])).ToList();
                var all = new HashSet<int>(made.Select(f => f.Product));
                var written = new HashSet<int>();
                var taken = new bool[Temps.Length];
                foreach (Find f in made.OrderBy(f => Plain.Contains(ids[f.Product]) ? 1 : 0)
                    .ThenBy(f => Direct(f, all).Contains(true) ? 0 : 1)
                    .ThenByDescending(f => f.Works.Count(w => w))
                    .ThenBy(f => ids[f.Product], StringComparer.Ordinal))
                {
                    if (written.Contains(f.Product)) continue;
                    if (f.Need.Length == 1 && ids[f.Product] == "mineral") continue; // 烧剩的灰不算
                    f.Use = written.Count == 0 ? f.Works : Direct(f, written);
                    if (!f.Use.Contains(true)) continue;
                    // 有别的都不出、只出它的温度，就只在那些温度里挑
                    bool[] own = f.Use.Select((w, t) => w && !taken[t]).ToArray();
                    if (own.Contains(true)) f.Use = own;
                    if (!f.Use[f.Temp]) f.Temp = Array.IndexOf(f.Use, true);
                    foreach (int _ in Tune(f)) yield return 0;
                    foreach (int _ in Span(f)) yield return 0;
                    SplitterRecipes.Recipe r = Measure(f);
                    if (r == null) continue;
                    recipes.Add(r);
                    written.Add(f.Product);
                    if (r.ByproductOutputId != null) written.Add(Array.IndexOf(ids, r.ByproductOutputId));
                    for (int t = 0; t < taken.Length; t++) taken[t] |= f.Works[t];
                }
            }
            Recipes = recipes;
            Progress = 1f;
        }

        // 看刚煮的这锅冒出了什么。已知的配方解释不了的，拆到最少要哪几样，记下来
        private IEnumerable<int> Learn(List<Part> pot, int temp)
        {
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

        // 每一档温度都试一遍，顺便看这锅换个温度会不会出别的
        private IEnumerable<int> Scan(Find f)
        {
            f.Works = new bool[Temps.Length];
            for (int t = 0; t < Temps.Length; t++)
            {
                f.Works[t] = Makes(f.Pot, Temps[t], f.Product);
                f.Seen[t] |= f.Works[t];
                yield return 0;
                foreach (int _ in Learn(f.Pot, t)) yield return 0;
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

        // 哪几档温度是直接反应出来的。先出 others 里的哪样、那样自己又变成它的，不算
        private bool[] Direct(Find f, HashSet<int> others)
        {
            return f.Works.Select((works, t) =>
            {
                if (!works) return false;
                var have = new HashSet<int>(f.Need.Concat(others.Where(x => x != f.Product)));
                for (bool more = true; more;)
                {
                    more = false;
                    foreach (Find o in finds)
                    {
                        if (!o.Works[t] || have.Contains(o.Product) || !o.Need.All(have.Contains)) continue;
                        if (o.Product == f.Product && o.Need.All(f.Need.Contains)) continue;
                        have.Add(o.Product);
                        more = true;
                    }
                }
                return !have.Contains(f.Product);
            }).ToArray();
        }

        // 从最合适的温度往两边试，份数还对得上的都算
        private IEnumerable<int> Span(Find f)
        {
            Boil(f.Pot, Temps[f.Temp], f.Product);
            double[] best = Change(f.Pot);
            yield return 0;
            f.From = f.To = f.Temp;
            foreach (int side in new[] { -1, 1 })
            {
                for (int t = f.Temp + side; t >= 0 && t < Temps.Length && f.Use[t]; t += side)
                {
                    Boil(f.Pot, Temps[t], f.Product);
                    bool same = Change(f.Pot).Zip(best, (a, b) => Math.Abs(a - b) <= 0.01).All(ok => ok);
                    yield return 0;
                    if (!same) break;
                    if (side < 0) f.From = t;
                    else f.To = t;
                }
            }
        }

        // 刚煮的这锅，每用掉一份原料，各样液体多了、少了多少
        private double[] Change(List<Part> pot)
        {
            double[] change = result.Select(ul => (double)ul).ToArray();
            foreach (Part p in pot) change[p.Liquid] -= p.Ul;
            double used = pot.Sum(p => Math.Max(0.0, -change[p.Liquid]));
            return used > 0.0 ? change.Select(c => c / used).ToArray() : change;
        }

        // 调各样原料的量，直到出得最多、垫着的最少
        private IEnumerable<int> Tune(Find f)
        {
            Boil(f.Pot, Temps[f.Temp], f.Product);
            Score(f, f.Pot, out double yield, out double spare);
            yield return 0;
            for (int t = 0; t < Temps.Length; t++)
            {
                if (!f.Use[t] || t == f.Temp) continue;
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
            SplitterRecipes.Recipe r = RecipeBook.Create(
                used.Select((p, k) => new KeyValuePair<string, long>(p.Key, parts[k])).ToList(), catalyst,
                made.Select((p, k) => new KeyValuePair<string, long>(p.Key, parts[used.Count + k])).ToList());

            // 一直到头都对的，那一边不写
            if (f.From > 0) r.TempFrom = (int)Temps[f.From];
            if (f.To < Temps.Length - 1) r.TempTo = (int)Temps[f.To];
            return r;
        }

        // 化成最小的整数比。先按微升取整的误差严格凑，凑不出来再一步步放宽
        internal static long[] ToParts(long[] amounts)
        {
            double least = amounts.Min();
            if (least <= 0.0) return null;
            return Fit(100, (v, m, amount) => v * (0.001 + ROUND_UL / amount + ROUND_UL / least))
                ?? Fit(100, (v, m, amount) => v * 0.005)
                ?? Fit(40, (v, m, amount) => (m < 20 ? 0.03 : 0.0) * Math.Max(1.0, v) + 0.02);

            long[] Fit(int most, Func<double, int, double, double> slack)
            {
                for (int m = 1; m <= most; m++)
                {
                    double[] scaled = amounts.Select(a => a * m / least).ToArray();
                    if (scaled.Select((v, k) => v < 1000.0 && Math.Abs(v - Math.Round(v)) <= slack(v, m, amounts[k])).All(ok => ok))
                        return scaled.Select(v => (long)Math.Round(v)).ToArray();
                }
                return null;
            }
        }
    }
}
