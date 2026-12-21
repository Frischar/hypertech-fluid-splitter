using System;
using System.Collections.Generic;

namespace HypertechFluidSplitter
{
    // Vanilla liquid-to-liquid synthesis & extraction recipes inside the Hypertech Fluid Splitter.
    // Follows exact vanilla stoichiometry and vanilla catalyst semantics (catalysts are required
    // in the tank, NOT consumed, and NOT counted toward raw material solvent cost).
    // 酒精和水不消耗，分小批反复用本来就能全程满产率，所以四条萃取配方只要罐里有就直接满产率。
    public static class SplitterRecipes
    {
        public enum RecipeKind
        {
            Extraction,   // 菌糊 / 豆糊 + 不消耗的酒精或水 -> 萃取液 + 植物质
            Nomore,       // 1 dream_cap_extract + 1 reducing_agent + non-consumed lipobond_agent -> 0.6 nomore + 0.4 debris
            Fanta,        // 1 methylol + 0.75 reducing_agent -> 0.1 fanta
        }

        public sealed class Recipe
        {
            public string Id;
            public string NameKey;
            public string DescKey;
            public RecipeKind Kind;
            public string PrimaryInputId;
            public string SecondaryInputId;
            public string CatalystId;
            public double CatalystFullRatio; // 满产率所需的催化剂倍数；0 = 罐里有就行
            public double MaxYield;
            public string PrimaryOutputId;
            public string ByproductOutputId;
        }

        public struct EvalResult
        {
            public bool CanRun;
            public string FailKey;
            public string FailArg;
            public bool LowCatalystRatio;
            public double CatalystRatio;
            public double EffectiveYield;
            public long Input1Ul;
            public long Input2Ul;
            public long RawTotalUl;
            public long Output1Ul;
            public long Output2Ul;
            public long NetVolumeDeltaUl;
            public long SolventCostUnits;
            public bool LimitedBySolvent;
            public long CatalystUl;     // 罐里的催化剂量（不消耗，预览用）
            public long MaxOutput1Ul;   // 按罐里现有原料和溶剂，主产物最多能做多少
            public bool MaxLimitedBySolvent; // 上限是不是被溶剂卡住的
        }

        public static readonly Recipe[] All =
        {
            new Recipe
            {
                Id = "dream_cap_alc",
                NameKey = "recipe_dream_cap_alc_name",
                DescKey = "recipe_dream_cap_alc_desc",
                Kind = RecipeKind.Extraction,
                PrimaryInputId = Liquid.LIQUID_DREAM_CAP_MUSH,
                CatalystId = Liquid.LIQUID_ALCOHOL,
                CatalystFullRatio = 0.0,
                MaxYield = 0.50,
                PrimaryOutputId = Liquid.LIQUID_DREAM_CAP_EXTRACT,
                ByproductOutputId = Liquid.LIQUID_PLANT_MATTER,
            },
            new Recipe
            {
                Id = "nightmare_cap_alc",
                NameKey = "recipe_nightmare_cap_alc_name",
                DescKey = "recipe_nightmare_cap_alc_desc",
                Kind = RecipeKind.Extraction,
                PrimaryInputId = Liquid.LIQUID_NIGHTMARE_CAP_MUSH,
                CatalystId = Liquid.LIQUID_ALCOHOL,
                CatalystFullRatio = 0.0,
                MaxYield = 0.50,
                PrimaryOutputId = Liquid.LIQUID_NIGHTMARE_EXTRACT,
                ByproductOutputId = Liquid.LIQUID_PLANT_MATTER,
            },
            new Recipe
            {
                Id = "coffee_alc",
                NameKey = "recipe_coffee_alc_name",
                DescKey = "recipe_coffee_alc_desc",
                Kind = RecipeKind.Extraction,
                PrimaryInputId = Liquid.LIQUID_COFFEE_MUSH,
                CatalystId = Liquid.LIQUID_ALCOHOL,
                CatalystFullRatio = 0.0,
                MaxYield = 0.75,
                PrimaryOutputId = Liquid.LIQUID_CAFFEINE,
                ByproductOutputId = Liquid.LIQUID_PLANT_MATTER,
            },
            new Recipe
            {
                Id = "coffee_water",
                NameKey = "recipe_coffee_water_name",
                DescKey = "recipe_coffee_water_desc",
                Kind = RecipeKind.Extraction,
                PrimaryInputId = Liquid.LIQUID_COFFEE_MUSH,
                CatalystId = Liquid.LIQUID_WATER,
                CatalystFullRatio = 0.0,
                MaxYield = 0.125,
                PrimaryOutputId = Liquid.LIQUID_CAFFEINE,
                ByproductOutputId = Liquid.LIQUID_PLANT_MATTER,
            },
            new Recipe
            {
                Id = "nomore",
                NameKey = "recipe_nomore_name",
                DescKey = "recipe_nomore_desc",
                Kind = RecipeKind.Nomore,
                PrimaryInputId = Liquid.LIQUID_DREAM_CAP_EXTRACT,
                SecondaryInputId = Liquid.LIQUID_REDUCING_AGENT,
                CatalystId = Liquid.LIQUID_LIPOBOND_AGENT,
                CatalystFullRatio = 0.0,
                MaxYield = 0.60,
                PrimaryOutputId = Liquid.LIQUID_NOMORE,
                ByproductOutputId = Liquid.LIQUID_DEBRIS,
            },
            new Recipe
            {
                Id = "fanta",
                NameKey = "recipe_fanta_name",
                DescKey = "recipe_fanta_desc",
                Kind = RecipeKind.Fanta,
                PrimaryInputId = Liquid.LIQUID_METHYLOL,
                SecondaryInputId = Liquid.LIQUID_REDUCING_AGENT,
                CatalystId = null,
                CatalystFullRatio = 0.0,
                MaxYield = 0.10,
                PrimaryOutputId = Liquid.LIQUID_FANTA,
                ByproductOutputId = null,
            },
        };

        public static Recipe FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < All.Length; i++)
            {
                if (All[i].Id == id) return All[i];
            }
            return null;
        }

        // 试算（只算不动罐子）。wantOutUl 是想要的主产物量，long.MaxValue 表示按上限做。
        // 先按原料、溶剂算出上限，再找出够做出 wantOutUl 的最少原料量。
        public static EvalResult Evaluate(SplitterTank tank, Recipe r, long wantOutUl = long.MaxValue)
        {
            var res = new EvalResult();
            if (tank == null || r == null)
            {
                res.FailKey = "status_no_recipe";
                return res;
            }

            // 1. 主料、副料要有
            long avail1 = tank.GetAmountUl(r.PrimaryInputId);
            if (avail1 <= 0L)
            {
                res.FailKey = "status_missing_input";
                res.FailArg = Loc.LiquidName(r.PrimaryInputId);
                return res;
            }

            long avail2 = 0L;
            if (!string.IsNullOrEmpty(r.SecondaryInputId))
            {
                avail2 = tank.GetAmountUl(r.SecondaryInputId);
                if (avail2 <= 0L)
                {
                    res.FailKey = "status_missing_input";
                    res.FailArg = Loc.LiquidName(r.SecondaryInputId);
                    return res;
                }
            }

            // 2. 催化剂要有（不消耗）
            long availCat = 0L;
            if (!string.IsNullOrEmpty(r.CatalystId))
            {
                availCat = tank.GetAmountUl(r.CatalystId);
                if (availCat <= 0L)
                {
                    res.FailKey = "status_missing_catalyst";
                    res.FailArg = Loc.LiquidName(r.CatalystId);
                    return res;
                }
            }
            res.CatalystUl = availCat;

            // 3. 溶剂不能为空
            if (!tank.HasSolventBudget)
            {
                res.FailKey = "status_no_solvent";
                return res;
            }

            // 4. 上限：主料最多能投多少（u 指主料用量）
            long maxRawBySolvent = tank.MaxRawUlBySolvent();
            long uMax;
            bool limitedBySolvent;

            if (r.Kind == RecipeKind.Extraction)
            {
                uMax = Math.Min(avail1, maxRawBySolvent);
                while (uMax > 0L && tank.SolventCostFor(uMax) > tank.SolventUnits)
                    uMax--;

                if (uMax <= 0L)
                {
                    res.FailKey = "status_no_solvent";
                    return res;
                }
                limitedBySolvent = uMax < avail1;
            }
            else if (r.Kind == RecipeKind.Nomore)
            {
                long maxByInputs = Math.Min(avail1, avail2);
                uMax = Math.Min(maxByInputs, maxRawBySolvent / 2L);
                while (uMax > 0L && tank.SolventCostFor(uMax * 2L) > tank.SolventUnits)
                    uMax--;

                if (uMax <= 0L)
                {
                    res.FailKey = "status_no_solvent";
                    return res;
                }
                limitedBySolvent = uMax < maxByInputs;
            }
            else // RecipeKind.Fanta: 1 methylol + 0.75 reducing_agent -> 0.1 fanta
            {
                long maxByReducing = (avail2 * 4L) / 3L;
                long maxByInputs = Math.Min(avail1, maxByReducing);
                long maxBySolvent = (maxRawBySolvent * 4L) / 7L;
                uMax = SnapFanta(Math.Min(maxByInputs, maxBySolvent));

                // 和 1.1.2 一样每次退 10 µL，保证「最大」时的结果不变
                while (uMax >= 10L && (FantaReducingFor(uMax) > avail2 || tank.SolventCostFor(uMax + FantaReducingFor(uMax)) > tank.SolventUnits))
                    uMax -= 10L;

                if (uMax < 10L)
                {
                    res.FailKey = maxByInputs < 10L ? "status_input_too_small" : "status_no_solvent";
                    return res;
                }
                limitedBySolvent = uMax < maxByInputs && maxBySolvent < maxByInputs;
            }

            res.MaxOutput1Ul = Output1For(r, uMax, availCat);
            res.MaxLimitedBySolvent = limitedBySolvent;

            // 5. 按想要的产量缩到够用的最少原料
            if (wantOutUl <= 0L)
            {
                res.FailKey = "status_synth_no_amount";
                return res;
            }

            long u = wantOutUl >= res.MaxOutput1Ul ? uMax : UnitsFor(r, wantOutUl, uMax, availCat);
            Fill(ref res, tank, r, u, availCat);
            res.LimitedBySolvent = u == uMax && limitedBySolvent;

            if (res.NetVolumeDeltaUl > tank.FreeCapacityUl)
            {
                res.FailKey = "status_tank_full";
                return res;
            }

            if (res.SolventCostUnits > tank.SolventUnits)
            {
                res.FailKey = "status_no_solvent";
                return res;
            }

            res.CanRun = true;
            return res;
        }

        // 芬太按 20 µL 一档（20:15 正好整除），不到 20 µL 时只能做 10 µL
        private static long SnapFanta(long u)
        {
            if (u >= 20L) return (u / 20L) * 20L;
            if (u >= 10L) return 10L;
            return 0L;
        }

        private static long FantaReducingFor(long u) => u > 0L ? (u * 3L + 3L) / 4L : 0L;

        private static double ExtractionYield(Recipe r, long u, long availCat)
        {
            double ratio = (double)availCat / (double)u;
            return ratio >= r.CatalystFullRatio
                ? r.MaxYield
                : Math.Max(0.0, r.MaxYield * (ratio / r.CatalystFullRatio));
        }

        // 主料用量 u 能做出多少主产物；u 越大产物越多（不会变少）
        private static long Output1For(Recipe r, long u, long availCat)
        {
            if (u <= 0L) return 0L;
            switch (r.Kind)
            {
                case RecipeKind.Extraction: return (long)Math.Floor(u * ExtractionYield(r, u, availCat));
                case RecipeKind.Nomore: return (u * 6L) / 10L;
                default: return u / 10L;
            }
        }

        // 在 [1, uMax] 里二分找出产物 >= wantOutUl 的最少主料用量
        private static long UnitsFor(Recipe r, long wantOutUl, long uMax, long availCat)
        {
            bool fanta = r.Kind == RecipeKind.Fanta;
            long lo = 1L, hi = uMax;
            while (lo < hi)
            {
                long mid = lo + (hi - lo) / 2L;
                long um = fanta ? SnapFanta(mid) : mid;
                if (Output1For(r, um, availCat) >= wantOutUl) hi = mid;
                else lo = mid + 1L;
            }
            return fanta ? SnapFanta(lo) : lo;
        }

        private static void Fill(ref EvalResult res, SplitterTank tank, Recipe r, long u, long availCat)
        {
            if (r.Kind == RecipeKind.Extraction)
            {
                double yield = ExtractionYield(r, u, availCat);
                long out1 = (long)Math.Floor(u * yield);
                res.Input1Ul = u;
                res.RawTotalUl = u;
                res.Output1Ul = out1;
                res.Output2Ul = u - out1;
                res.CatalystRatio = (double)availCat / (double)u;
                res.EffectiveYield = yield;
                res.LowCatalystRatio = res.CatalystRatio < r.CatalystFullRatio;
            }
            else if (r.Kind == RecipeKind.Nomore)
            {
                long out1 = (u * 6L) / 10L;
                res.Input1Ul = u;
                res.Input2Ul = u;
                res.RawTotalUl = u * 2L;
                res.Output1Ul = out1;
                res.Output2Ul = u - out1;
                res.EffectiveYield = 0.60;
            }
            else
            {
                long rNeed = FantaReducingFor(u);
                res.Input1Ul = u;
                res.Input2Ul = rNeed;
                res.RawTotalUl = u + rNeed;
                res.Output1Ul = u / 10L;
                res.Output2Ul = 0L;
                res.EffectiveYield = 0.10;
            }
            res.NetVolumeDeltaUl = res.Output1Ul + res.Output2Ul - res.RawTotalUl;
            res.SolventCostUnits = tank.SolventCostFor(res.RawTotalUl);
        }

        // 执行前重新试算一遍，通过了才动罐子
        public static bool Execute(SplitterTank tank, Recipe r, long wantOutUl, out EvalResult eval)
        {
            eval = Evaluate(tank, r, wantOutUl);
            if (!eval.CanRun) return false;

            if (!tank.DeductSolvent(eval.SolventCostUnits)) return false;

            if (eval.Input1Ul > 0L)
                tank.RemoveFluid(r.PrimaryInputId, eval.Input1Ul);
            if (eval.Input2Ul > 0L && !string.IsNullOrEmpty(r.SecondaryInputId))
                tank.RemoveFluid(r.SecondaryInputId, eval.Input2Ul);

            if (eval.Output1Ul > 0L && !string.IsNullOrEmpty(r.PrimaryOutputId))
                tank.FillLayer(r.PrimaryOutputId, eval.Output1Ul);
            if (eval.Output2Ul > 0L && !string.IsNullOrEmpty(r.ByproductOutputId))
                tank.FillLayer(r.ByproductOutputId, eval.Output2Ul);

            return true;
        }
    }
}
