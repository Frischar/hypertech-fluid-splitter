using System;
using System.Collections.Generic;
using System.Linq;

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
            Charcoal,     // 2 植物质 -> 1 木炭，另一半烧掉了
            Saltpeter,    // 40 有机废物 + 1 矿物质 + 不消耗的催化菌种 -> 10 硝石 + 30 不溶性碎屑
            Parts,        // 按整份配比反应，份数写在配方里
        }

        // [AZ]原版化学拓展的模组编号
        private const string AZ_CHEMISTRY = "amkce.vanilla_chemistry_expansion";

        public sealed class Recipe
        {
            public string Id;
            public string NameKey;
            public string DescKey;
            public RecipeKind Kind;
            public string PrimaryInputId;
            public string SecondaryInputId;
            public string ThirdInputId;
            public string CatalystId;
            public double CatalystFullRatio; // 满产率所需的催化剂倍数；0 = 罐里有就行
            public double MaxYield;
            public string PrimaryOutputId;
            public string ByproductOutputId;
            public string ModId;   // 联动配方：只在启用了这个模组时出现；空 = 一直有
            public string GroupKey; // 同一条路线的几步写同一个组名，选配方时收成一行；空 = 单独一行
            public long Parts1, Parts2, Parts3, OutParts, ByParts; // 每份用多少原料、出多少产物，只给 Parts 用

            public bool Found; // 「查找化学配方」查到的，没有写好的名字和说明
            public int? TempFrom, TempTo; // 查到的配方在多少度之间能反应；空 = 这一边没有限制，或者没记

            public long PartsIn => Parts1 + Parts2 + Parts3;

            public string Name => Found ? Loc.T("recipe_found_name_fmt", Loc.LiquidName(PrimaryOutputId)) : Loc.T(NameKey);

            public string Detail
            {
                get
                {
                    if (!Found) return Loc.T(DescKey);
                    string Side(params (string Id, long Parts)[] side) =>
                        string.Join(" + ", side.Where(p => !string.IsNullOrEmpty(p.Id))
                            .Select(p => (p.Parts > 0L ? p.Parts + " " : "") + Loc.LiquidName(p.Id)));
                    return Side((PrimaryInputId, Parts1), (SecondaryInputId, Parts2), (ThirdInputId, Parts3), (CatalystId, 0L))
                        + TempText + "\n-> " + Side((PrimaryOutputId, OutParts), (ByproductOutputId, ByParts));
                }
            }

            private string TempText
            {
                get
                {
                    if (TempFrom == null && TempTo == null) return "";
                    string text = TempTo == null ? Loc.T("recipe_temp_above_fmt", TempFrom)
                        : TempFrom == null ? Loc.T("recipe_temp_below_fmt", TempTo)
                        : TempFrom == TempTo ? Loc.T("recipe_temp_about_fmt", TempFrom)
                        : Loc.T("recipe_temp_between_fmt", TempFrom, TempTo);
                    return " (" + text + ")";
                }
            }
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
            public long Input3Ul;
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
            new Recipe
            {
                Id = "charcoal",
                NameKey = "recipe_charcoal_name",
                DescKey = "recipe_charcoal_desc",
                Kind = RecipeKind.Charcoal,
                PrimaryInputId = Liquid.LIQUID_PLANT_MATTER,
                MaxYield = 0.50,
                PrimaryOutputId = Liquid.LIQUID_CHAR,
            },
            new Recipe
            {
                Id = "saltpeter",
                NameKey = "recipe_saltpeter_name",
                DescKey = "recipe_saltpeter_desc",
                Kind = RecipeKind.Saltpeter,
                PrimaryInputId = Liquid.LIQUID_ORGANIC_WASTE,
                SecondaryInputId = Liquid.LIQUID_MINERAL,
                CatalystId = Liquid.LIQUID_CATALYTIC_CULTURE,
                MaxYield = 0.25,
                PrimaryOutputId = Liquid.LIQUID_SALTPETER,
                ByproductOutputId = Liquid.LIQUID_DEBRIS,
            },
            new Recipe
            {
                Id = "black_powder",
                NameKey = "recipe_black_powder_name",
                DescKey = "recipe_black_powder_desc",
                Kind = RecipeKind.Parts,
                PrimaryInputId = Liquid.LIQUID_SALTPETER,
                SecondaryInputId = Liquid.LIQUID_CHAR,
                ThirdInputId = Liquid.LIQUID_SULFUR,
                Parts1 = 15,
                Parts2 = 3,
                Parts3 = 2,
                OutParts = 20,
                MaxYield = 1.0,
                PrimaryOutputId = Liquid.LIQUID_BLACK_POWDER,
            },
            // 以下照 [AZ]原版化学拓展的反应配比，一条配方只做一步反应
            new Recipe
            {
                Id = "az_aromatic_salt",
                NameKey = "recipe_az_aromatic_salt_name",
                DescKey = "recipe_az_aromatic_salt_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_aspirin",
                PrimaryInputId = "az_vce_phenol",
                SecondaryInputId = Liquid.LIQUID_BASE,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 2,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_aromatic_salt",
            },
            new Recipe
            {
                Id = "az_salicylate",
                NameKey = "recipe_az_salicylate_name",
                DescKey = "recipe_az_salicylate_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_aspirin",
                PrimaryInputId = "az_vce_aromatic_salt",
                Parts1 = 1,
                OutParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_salicylate",
            },
            new Recipe
            {
                Id = "az_salicylic",
                NameKey = "recipe_az_salicylic_name",
                DescKey = "recipe_az_salicylic_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_aspirin",
                PrimaryInputId = "az_vce_salicylate",
                SecondaryInputId = Liquid.LIQUID_ACID,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 1,
                ByParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_salicylic",
                ByproductOutputId = Liquid.LIQUID_WATER,
            },
            new Recipe
            {
                Id = "az_aspirin",
                NameKey = "recipe_az_aspirin_name",
                DescKey = "recipe_az_aspirin_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_aspirin",
                PrimaryInputId = "az_vce_salicylic",
                SecondaryInputId = Liquid.LIQUID_ACID,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 1,
                ByParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_aspirin",
                ByproductOutputId = Liquid.LIQUID_WATER,
            },
            new Recipe
            {
                Id = "az_nitro",
                NameKey = "recipe_az_nitro_name",
                DescKey = "recipe_az_nitro_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_paracetamol",
                PrimaryInputId = "az_vce_phenol",
                SecondaryInputId = Liquid.LIQUID_ACID,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 1,
                ByParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_nitro_aromatic",
                ByproductOutputId = Liquid.LIQUID_WATER,
            },
            new Recipe
            {
                Id = "az_amino",
                NameKey = "recipe_az_amino_name",
                DescKey = "recipe_az_amino_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_paracetamol",
                PrimaryInputId = "az_vce_nitro_aromatic",
                SecondaryInputId = Liquid.LIQUID_REDUCING_AGENT,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 1,
                ByParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_amino_aromatic",
                ByproductOutputId = Liquid.LIQUID_WATER,
            },
            new Recipe
            {
                Id = "az_paracetamol",
                NameKey = "recipe_az_paracetamol_name",
                DescKey = "recipe_az_paracetamol_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                GroupKey = "recipe_group_paracetamol",
                PrimaryInputId = "az_vce_amino_aromatic",
                SecondaryInputId = Liquid.LIQUID_ACID,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 1,
                ByParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_paracetamol",
                ByproductOutputId = Liquid.LIQUID_WATER,
            },
            new Recipe
            {
                Id = "az_soap",
                NameKey = "recipe_az_soap_name",
                DescKey = "recipe_az_soap_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                PrimaryInputId = Liquid.LIQUID_FAT,
                SecondaryInputId = Liquid.LIQUID_BASE,
                Parts1 = 1,
                Parts2 = 1,
                OutParts = 2,
                MaxYield = 1.0,
                PrimaryOutputId = "az_vce_soap",
            },
            new Recipe
            {
                Id = "az_sugar",
                NameKey = "recipe_az_sugar_name",
                DescKey = "recipe_az_sugar_desc",
                Kind = RecipeKind.Parts,
                ModId = AZ_CHEMISTRY,
                PrimaryInputId = Liquid.LIQUID_STARCH,
                CatalystId = Liquid.LIQUID_CATALYTIC_CULTURE,
                Parts1 = 1,
                OutParts = 1,
                MaxYield = 1.0,
                PrimaryOutputId = Liquid.LIQUID_SUGAR,
            },
        };

        public static Recipe FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < All.Length; i++)
            {
                if (All[i].Id == id) return IsAvailable(All[i]) ? All[i] : null;
            }
            foreach (Recipe r in RecipeBook.Found)
            {
                if (r.Id == id) return IsAvailable(r) ? r : null;
            }
            return null;
        }

        // 现在能选的全部配方：写好的在前，查到的在后
        public static IEnumerable<Recipe> Available => All.Concat(RecipeBook.Found).Where(IsAvailable);

        public static int AvailableFound => RecipeBook.Found.Count(IsAvailable);

        // 搜配方：先列能做出它的，再列要用到它的
        public static List<Recipe> Find(string text)
        {
            bool Hit(string s) => !string.IsNullOrEmpty(s) && s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            bool Makes(Recipe r) => Hit(r.Name) || Hit(Loc.LiquidName(r.PrimaryOutputId)) || Hit(Loc.LiquidName(r.ByproductOutputId));
            List<Recipe> all = Available.ToList();
            return all.Where(Makes)
                .Concat(all.Where(r => !Makes(r) && RecipeBook.Needs(r).Any(id => Hit(Loc.LiquidName(id))))).ToList();
        }

        // 联动和查到的配方：对方模组没启用，或者它的液体没注册上，就当这条配方不存在
        public static bool IsAvailable(Recipe r)
        {
            if (string.IsNullOrEmpty(r.ModId) && !r.Found) return true;
            if (!string.IsNullOrEmpty(r.ModId) && !ModLoader.IsModEnabled(r.ModId)) return false;
            return LiquidExists(r.PrimaryInputId) && LiquidExists(r.SecondaryInputId) && LiquidExists(r.ThirdInputId)
                && LiquidExists(r.CatalystId) && LiquidExists(r.PrimaryOutputId) && LiquidExists(r.ByproductOutputId);
        }

        private static bool LiquidExists(string id) =>
            string.IsNullOrEmpty(id) || (Liquid.LiquidDict != null && Liquid.LiquidDict.ContainsKey(id));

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

            // 1. 原料都要有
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

            long avail3 = 0L;
            if (!string.IsNullOrEmpty(r.ThirdInputId))
            {
                avail3 = tank.GetAmountUl(r.ThirdInputId);
                if (avail3 <= 0L)
                {
                    res.FailKey = "status_missing_input";
                    res.FailArg = Loc.LiquidName(r.ThirdInputId);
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
            else if (r.Kind == RecipeKind.Charcoal)
            {
                uMax = Math.Min(avail1, maxRawBySolvent);
                if (uMax < 2L)
                {
                    res.FailKey = avail1 < 2L ? "status_input_too_small" : "status_no_solvent";
                    return res;
                }
                limitedBySolvent = uMax < avail1;
            }
            else if (r.Kind == RecipeKind.Saltpeter)
            {
                long maxByInputs = Math.Min(avail1, avail2 * 40L);
                // 每 40 份有机废物搭 1 份矿物质；先除后乘，装了无损模组时也不会溢出
                long maxBySolvent = maxRawBySolvent / 41L * 40L + maxRawBySolvent % 41L * 40L / 41L;
                uMax = Math.Min(maxByInputs, maxBySolvent);
                if (uMax < 4L)
                {
                    res.FailKey = maxByInputs < 4L ? "status_input_too_small" : "status_no_solvent";
                    return res;
                }
                limitedBySolvent = uMax < maxByInputs;
            }
            else if (r.Kind == RecipeKind.Parts)
            {
                long batches = avail1 / r.Parts1;
                if (r.Parts2 > 0L) batches = Math.Min(batches, avail2 / r.Parts2);
                if (r.Parts3 > 0L) batches = Math.Min(batches, avail3 / r.Parts3);
                long affordable = maxRawBySolvent / r.PartsIn;
                uMax = Math.Min(batches, affordable) * r.Parts1;
                if (uMax <= 0L)
                {
                    res.FailKey = batches <= 0L ? "status_input_too_small" : "status_no_solvent";
                    return res;
                }
                limitedBySolvent = affordable < batches;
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

        private static long SaltpeterMineralFor(long u) => (u + 39L) / 40L;

        // 主料用量取整到配方能整除的档位；没有档位要求的配方原样返回
        private static long Snap(Recipe r, long u)
        {
            switch (r.Kind)
            {
                case RecipeKind.Fanta: return SnapFanta(u);
                case RecipeKind.Parts: return u / r.Parts1 * r.Parts1;
                default: return u;
            }
        }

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
                case RecipeKind.Charcoal: return u / 2L;
                case RecipeKind.Saltpeter: return u / 4L;
                case RecipeKind.Parts: return u / r.Parts1 * r.OutParts;
                default: return u / 10L;
            }
        }

        // 在 [1, uMax] 里二分找出产物 >= wantOutUl 的最少主料用量
        private static long UnitsFor(Recipe r, long wantOutUl, long uMax, long availCat)
        {
            long lo = 1L, hi = uMax;
            while (lo < hi)
            {
                long mid = lo + (hi - lo) / 2L;
                if (Output1For(r, Snap(r, mid), availCat) >= wantOutUl) hi = mid;
                else lo = mid + 1L;
            }
            return Snap(r, lo);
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
            else if (r.Kind == RecipeKind.Charcoal)
            {
                res.Input1Ul = u;
                res.RawTotalUl = u;
                res.Output1Ul = u / 2L;
                res.EffectiveYield = 0.50;
            }
            else if (r.Kind == RecipeKind.Saltpeter)
            {
                long mineral = SaltpeterMineralFor(u);
                res.Input1Ul = u;
                res.Input2Ul = mineral;
                res.RawTotalUl = u + mineral;
                res.Output1Ul = u / 4L;
                res.Output2Ul = u - res.Output1Ul;
                res.EffectiveYield = 0.25;
            }
            else if (r.Kind == RecipeKind.Parts)
            {
                long batches = u / r.Parts1;
                res.Input1Ul = u;
                res.Input2Ul = batches * r.Parts2;
                res.Input3Ul = batches * r.Parts3;
                res.RawTotalUl = batches * r.PartsIn;
                res.Output1Ul = batches * r.OutParts;
                res.Output2Ul = batches * r.ByParts;
                res.EffectiveYield = r.MaxYield;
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
            if (eval.Input3Ul > 0L && !string.IsNullOrEmpty(r.ThirdInputId))
                tank.RemoveFluid(r.ThirdInputId, eval.Input3Ul);

            if (eval.Output1Ul > 0L && !string.IsNullOrEmpty(r.PrimaryOutputId))
                tank.FillLayer(r.PrimaryOutputId, eval.Output1Ul);
            if (eval.Output2Ul > 0L && !string.IsNullOrEmpty(r.ByproductOutputId))
                tank.FillLayer(r.ByproductOutputId, eval.Output2Ul);

            return true;
        }
    }
}
