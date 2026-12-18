using System;
using System.Collections.Generic;

namespace HypertechFluidSplitter
{
    // Vanilla liquid-to-liquid synthesis & extraction recipes inside the Hypertech Fluid Splitter.
    // Follows exact vanilla stoichiometry and vanilla catalyst semantics (catalysts are required
    // in the tank, NOT consumed, and NOT counted toward raw material solvent cost; extraction
    // catalysts follow vanilla's 5:1 full-yield curve).
    public static class SplitterRecipes
    {
        public enum RecipeKind
        {
            Extraction,   // Mush + non-consumed solvent catalyst (5:1 full yield) -> Extract + Plant Matter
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
            public double CatalystFullRatio; // 5.0 for vanilla extractions, 0 for simple presence catalyst (lipobond)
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
                CatalystFullRatio = 5.0,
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
                CatalystFullRatio = 5.0,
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
                CatalystFullRatio = 5.0,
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
                CatalystFullRatio = 5.0,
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

        // Dry-run simulation (SIMULATE before EXECUTE). Never mutates the tank.
        public static EvalResult Evaluate(SplitterTank tank, Recipe r)
        {
            var res = new EvalResult();
            if (tank == null || r == null)
            {
                res.FailKey = "status_no_recipe";
                return res;
            }

            // 1. Check primary / secondary inputs exist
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

            // 2. Check catalyst layer exists (not consumed)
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

            // 3. Check solvent is non-empty
            if (tank.SolventUnits <= 0L)
            {
                res.FailKey = "status_no_solvent";
                return res;
            }

            long maxRawBySolvent = SplitterTank.MaxRawUlForSolvent(tank.SolventUnits);

            if (r.Kind == RecipeKind.Extraction)
            {
                long reactUl = Math.Min(avail1, maxRawBySolvent);
                while (reactUl > 0L && SplitterTank.CalcSolventUnits(reactUl) > tank.SolventUnits)
                    reactUl--;

                if (reactUl <= 0L)
                {
                    res.FailKey = "status_no_solvent";
                    return res;
                }

                double ratio = (double)availCat / (double)reactUl;
                double yield = ratio >= r.CatalystFullRatio
                    ? r.MaxYield
                    : Math.Max(0.0, r.MaxYield * (ratio / r.CatalystFullRatio));

                long out1 = (long)Math.Floor(reactUl * yield);
                long out2 = reactUl - out1;

                res.Input1Ul = reactUl;
                res.RawTotalUl = reactUl;
                res.Output1Ul = out1;
                res.Output2Ul = out2;
                res.NetVolumeDeltaUl = (out1 + out2) - reactUl; // 0
                res.SolventCostUnits = SplitterTank.CalcSolventUnits(res.RawTotalUl);
                res.CatalystRatio = ratio;
                res.EffectiveYield = yield;
                res.LowCatalystRatio = ratio < r.CatalystFullRatio;
                res.LimitedBySolvent = reactUl < avail1;
            }
            else if (r.Kind == RecipeKind.Nomore)
            {
                long maxByInputs = Math.Min(avail1, avail2);
                long maxBySolvent = maxRawBySolvent / 2L;
                long u = Math.Min(maxByInputs, maxBySolvent);
                while (u > 0L && SplitterTank.CalcSolventUnits(u * 2L) > tank.SolventUnits)
                    u--;

                if (u <= 0L)
                {
                    res.FailKey = "status_no_solvent";
                    return res;
                }

                long out1 = (u * 6L) / 10L;
                long out2 = u - out1;

                res.Input1Ul = u;
                res.Input2Ul = u;
                res.RawTotalUl = u * 2L;
                res.Output1Ul = out1;
                res.Output2Ul = out2;
                res.NetVolumeDeltaUl = (out1 + out2) - res.RawTotalUl; // -u
                res.SolventCostUnits = SplitterTank.CalcSolventUnits(res.RawTotalUl);
                res.EffectiveYield = 0.60;
                res.LimitedBySolvent = u < maxByInputs;
            }
            else // RecipeKind.Fanta: 1 methylol + 0.75 reducing_agent -> 0.1 fanta
            {
                long maxByReducing = (avail2 * 4L) / 3L;
                long maxByInputs = Math.Min(avail1, maxByReducing);
                long maxBySolvent = (maxRawBySolvent * 4L) / 7L;
                long u = Math.Min(maxByInputs, maxBySolvent);

                // Snap to clean 20 uL multiples when >= 20 uL (20:15 -> 2 exact), or 10 uL when 10..19
                if (u >= 20L)
                    u = (u / 20L) * 20L;
                else if (u >= 10L)
                    u = 10L;
                else
                    u = 0L;

                long rNeed = u > 0L ? (u * 3L + 3L) / 4L : 0L;
                while (u >= 10L && (rNeed > avail2 || SplitterTank.CalcSolventUnits(u + rNeed) > tank.SolventUnits))
                {
                    u -= 10L;
                    rNeed = u > 0L ? (u * 3L + 3L) / 4L : 0L;
                }

                if (u < 10L)
                {
                    res.FailKey = maxByInputs < 10L ? "status_input_too_small" : "status_no_solvent";
                    return res;
                }

                long out1 = u / 10L;
                res.Input1Ul = u;
                res.Input2Ul = rNeed;
                res.RawTotalUl = u + rNeed;
                res.Output1Ul = out1;
                res.Output2Ul = 0L;
                res.NetVolumeDeltaUl = out1 - res.RawTotalUl;
                res.SolventCostUnits = SplitterTank.CalcSolventUnits(res.RawTotalUl);
                res.EffectiveYield = 0.10;
                res.LimitedBySolvent = u < maxByInputs && maxBySolvent < maxByInputs;
            }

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

        // Executes an already-validated recipe atomically on the tank.
        public static bool Execute(SplitterTank tank, Recipe r, out EvalResult eval)
        {
            eval = Evaluate(tank, r);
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
