using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HypertechFluidSplitter
{
    public struct FluidLayer
    {
        public string LiquidId;
        public long AmountUl;

        public FluidLayer(string liquidId, long amountUl)
        {
            LiquidId = liquidId;
            AmountUl = amountUl;
        }
    }

    // Ordered multi-fluid tank modeled after Tinkers' Construct SmelteryTank:
    // - Index 0 is the BOTTOM layer (drained on export).
    // - Filling merges into an existing layer in place, or appends a new species on TOP (end of list).
    // - Clicking any layer moves it to index 0 (MoveToBottom) without draining.
    // - Stored using 64-bit longs in uL (safe far beyond 2147 L) and 0.0001 mL exact integer ticks for solvent.
    public sealed class SplitterTank
    {
        public readonly List<FluidLayer> Layers = new List<FluidLayer>();
        public int UpgradeCount;
        public long SolventUnits; // 1 unit = 0.0001 mL = 0.1 uL; 10,000 units = 1 mL; 10,000,000 = 1000 mL
        public string SelectedRecipeId = "";
        public bool Lossless;     // 已装无损液滴分离模组：导出与合成只耗电，不耗溶剂

        public long CapacityUl => Ids.BASE_CAPACITY_UL + (long)Math.Max(0, UpgradeCount) * Ids.UPGRADE_STEP_UL;

        public long TotalStoredUl
        {
            get
            {
                long sum = 0L;
                for (int i = 0; i < Layers.Count; i++)
                {
                    if (Layers[i].AmountUl > 0L) sum += Layers[i].AmountUl;
                }
                return sum;
            }
        }

        public long FreeCapacityUl => Math.Max(0L, CapacityUl - TotalStoredUl);

        // 100 mL raw (100,000 uL) -> 1 mL solvent (10,000 units of 0.0001 mL) => exact ratio: 10 uL raw = 1 unit.
        // Rounded half-up to nearest 0.0001 mL. 设置里的溶剂消耗百分比在这里乘上，100% 时和原来一样。
        public static long CalcSolventUnits(long rawUl)
        {
            if (rawUl <= 0L) return 0L;
            return (rawUl * Settings.SolventPercent + 500L) / 1000L;
        }

        // Exact raw uL budget affordable by current solvent units.
        // Zero solvent always stops export & synthesis cleanly (no sub-5 uL freebie exploit).
        public static long MaxRawUlForSolvent(long solventUnits)
        {
            if (solventUnits <= 0L) return 0L;
            if (solventUnits > long.MaxValue / 16000L) return long.MaxValue / 16L;
            return solventUnits * 1000L / Math.Max(1, Settings.SolventPercent);
        }

        // 装了无损模组，或者设置里把溶剂消耗调成了 0
        public bool NoSolventNeeded => Lossless || Settings.SolventPercent <= 0;

        // 以下三项考虑不耗溶剂的情况：溶剂费用恒为 0、可处理量不受溶剂限制。
        // 上限取 long.MaxValue / 16，给配方里的乘 4 运算留足余量，避免溢出。
        public bool HasSolventBudget => NoSolventNeeded || SolventUnits > 0L;

        public long SolventCostFor(long rawUl) => NoSolventNeeded ? 0L : CalcSolventUnits(rawUl);

        public long MaxRawUlBySolvent() => NoSolventNeeded ? long.MaxValue / 16L : MaxRawUlForSolvent(SolventUnits);

        public long GetAmountUl(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId)) return 0L;
            for (int i = 0; i < Layers.Count; i++)
            {
                if (Layers[i].LiquidId == liquidId) return Layers[i].AmountUl;
            }
            return 0L;
        }

        public int IndexOf(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId)) return -1;
            for (int i = 0; i < Layers.Count; i++)
            {
                if (Layers[i].LiquidId == liquidId) return i;
            }
            return -1;
        }

        // Tinkers' SmelteryTank.fill semantics: merge existing species in place, append new species on top.
        public long FillLayer(string liquidId, long amountUl)
        {
            if (string.IsNullOrEmpty(liquidId) || amountUl <= 0L) return 0L;
            long free = FreeCapacityUl;
            if (free <= 0L) return 0L;
            long add = Math.Min(amountUl, free);
            if (add <= 0L) return 0L;

            int idx = IndexOf(liquidId);
            if (idx >= 0)
            {
                FluidLayer existing = Layers[idx];
                existing.AmountUl += add;
                Layers[idx] = existing;
            }
            else
            {
                Layers.Add(new FluidLayer(liquidId, add));
            }
            return add;
        }

        // Tinkers' SmelteryTank.moveFluidToBottom semantics.
        public bool MoveToBottom(int index)
        {
            if (index <= 0 || index >= Layers.Count) return false;
            FluidLayer target = Layers[index];
            Layers.RemoveAt(index);
            Layers.Insert(0, target);
            return true;
        }

        // Drain from bottom layer (index 0) only.
        public long DrainBottom(long amountUl)
        {
            if (Layers.Count == 0 || amountUl <= 0L) return 0L;
            FluidLayer bottom = Layers[0];
            long take = Math.Min(bottom.AmountUl, amountUl);
            if (take <= 0L) return 0L;

            bottom.AmountUl -= take;
            if (bottom.AmountUl <= 0L)
                Layers.RemoveAt(0);
            else
                Layers[0] = bottom;
            return take;
        }

        // Targeted fluid deduction for in-tank synthesis.
        public long RemoveFluid(string liquidId, long amountUl)
        {
            if (string.IsNullOrEmpty(liquidId) || amountUl <= 0L) return 0L;
            int idx = IndexOf(liquidId);
            if (idx < 0) return 0L;

            FluidLayer layer = Layers[idx];
            long take = Math.Min(layer.AmountUl, amountUl);
            if (take <= 0L) return 0L;

            layer.AmountUl -= take;
            if (layer.AmountUl <= 0L)
                Layers.RemoveAt(idx);
            else
                Layers[idx] = layer;
            return take;
        }

        public void AddSolvent(long units)
        {
            if (units <= 0L) return;
            if (SolventUnits > long.MaxValue - units)
                SolventUnits = long.MaxValue;
            else
                SolventUnits += units;
        }

        public bool DeductSolvent(long units)
        {
            if (units < 0L) return false;
            if (units == 0L) return true;
            if (SolventUnits < units) return false;
            SolventUnits -= units;
            return true;
        }

        // O(1) zero-allocation capacity check for frequent item-target hover queries.
        public static bool HasFreeCapacityFast(GameItem machine)
        {
            if (machine == null) return false;
            int upgrades = Math.Max(0, machine.GetTagReadonly(Ids.TAG_UPGRADES_INT).GetInt());
            long cap = Ids.BASE_CAPACITY_UL + (long)upgrades * Ids.UPGRADE_STEP_UL;
            if (machine.IsTag(Ids.TAG_STORED_UL_LONG))
            {
                long stored = Math.Max(0L, machine.GetTagReadonly(Ids.TAG_STORED_UL_LONG).GetLong());
                return stored < cap;
            }
            string raw = machine.GetTagReadonly(Ids.TAG_LAYERS_STR).GetString();
            if (string.IsNullOrEmpty(raw)) return cap > 0L;
            long sum = SumRawLayersNoAlloc(raw);
            return sum < cap;
        }

        public static bool IsLosslessFast(GameItem machine) =>
            machine != null && machine.IsTag(Ids.TAG_LOSSLESS_BOOL)
            && machine.GetTagReadonly(Ids.TAG_LOSSLESS_BOOL).GetBool();

        private static long SumRawLayersNoAlloc(string raw)
        {
            long sum = 0L;
            int i = 0;
            int len = raw.Length;
            while (i < len)
            {
                int colon = raw.IndexOf(':', i);
                if (colon < 0) break;
                int semi = raw.IndexOf(';', colon + 1);
                if (semi < 0) semi = len;
                long val = 0L;
                for (int p = colon + 1; p < semi; p++)
                {
                    char c = raw[p];
                    if (c < '0' || c > '9') { val = 0L; break; }
                    val = val * 10L + (c - '0');
                }
                if (val > 0L) sum += val;
                i = semi + 1;
            }
            return sum;
        }

        // ---------- Persistence via GameItem TagState ----------

        public static SplitterTank LoadFrom(GameItem machine)
        {
            var tank = new SplitterTank();
            if (machine == null) return tank;

            tank.UpgradeCount = Math.Max(0, machine.GetTagReadonly(Ids.TAG_UPGRADES_INT).GetInt());
            tank.SolventUnits = Math.Max(0L, machine.GetTagReadonly(Ids.TAG_SOLVENT_UNITS_LONG).GetLong());
            tank.SelectedRecipeId = machine.GetTagReadonly(Ids.TAG_RECIPE_STR).GetString() ?? "";
            tank.Lossless = IsLosslessFast(machine);

            string raw = machine.GetTagReadonly(Ids.TAG_LAYERS_STR).GetString();
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split(';');
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < parts.Length; i++)
                {
                    string entry = parts[i];
                    if (string.IsNullOrEmpty(entry)) continue;
                    int sep = entry.IndexOf(':');
                    if (sep <= 0 || sep >= entry.Length - 1) continue;
                    string id = entry.Substring(0, sep);
                    string amtStr = entry.Substring(sep + 1);
                    if (!long.TryParse(amtStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ul)) continue;
                    if (ul <= 0L) continue;
                    if (seen.Add(id))
                    {
                        tank.Layers.Add(new FluidLayer(id, ul));
                    }
                    else
                    {
                        int idx = tank.IndexOf(id);
                        if (idx >= 0)
                        {
                            FluidLayer cur = tank.Layers[idx];
                            cur.AmountUl += ul;
                            tank.Layers[idx] = cur;
                        }
                    }
                }
            }
            return tank;
        }

        public void SaveTo(GameItem machine)
        {
            if (machine == null) return;
            var sb = new StringBuilder();
            for (int i = 0; i < Layers.Count; i++)
            {
                if (Layers[i].AmountUl <= 0L || string.IsNullOrEmpty(Layers[i].LiquidId)) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(Layers[i].LiquidId);
                sb.Append(':');
                sb.Append(Layers[i].AmountUl.ToString(CultureInfo.InvariantCulture));
            }
            string serialized = sb.ToString();
            long totalStored = TotalStoredUl;
            int upgrades = Math.Max(0, UpgradeCount);
            long solvent = Math.Max(0L, SolventUnits);
            string recipe = SelectedRecipeId ?? "";
            bool lossless = Lossless;

            machine.ModifyTag(Ids.TAG_LAYERS_STR, s => s.Enable().SetString(serialized), skipValidate: true);
            machine.ModifyTag(Ids.TAG_STORED_UL_LONG, s => s.Enable().SetLong(totalStored), skipValidate: true);
            machine.ModifyTag(Ids.TAG_UPGRADES_INT, s => s.Enable().SetInt(upgrades), skipValidate: true);
            machine.ModifyTag(Ids.TAG_SOLVENT_UNITS_LONG, s => s.Enable().SetLong(solvent), skipValidate: true);
            machine.ModifyTag(Ids.TAG_RECIPE_STR, s => s.Enable().SetString(recipe), skipValidate: true);
            if (lossless)
                machine.ModifyTag(Ids.TAG_LOSSLESS_BOOL, s => s.Enable().SetBool(true), skipValidate: true);
            machine.SyncModifiedState();
        }

        // ---------- Clean ASCII-safe formatting (avoids missing pixel font glyphs like Greek mu) ----------

        public static string FormatVolume(long ul)
        {
            if (ul <= 0L) return "0 mL";
            if (ul >= 1_000_000L)
            {
                double liters = ul / 1_000_000.0;
                if (ul % 1_000_000L == 0L)
                    return (ul / 1_000_000L).ToString(CultureInfo.InvariantCulture) + " L";
                return liters.ToString("0.##", CultureInfo.InvariantCulture) + " L";
            }
            double ml = ul / 1000.0;
            if (ul % 1000L == 0L)
                return (ul / 1000L).ToString(CultureInfo.InvariantCulture) + " mL";
            if (ul >= 10_000L)
                return ml.ToString("0.##", CultureInfo.InvariantCulture) + " mL";
            return ml.ToString("0.###", CultureInfo.InvariantCulture) + " mL";
        }

        public static string FormatCapacityLiters(long ul)
        {
            if (ul % 1_000_000L == 0L)
                return (ul / 1_000_000L).ToString(CultureInfo.InvariantCulture) + " L";
            return (ul / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + " L";
        }

        public static string FormatSolventMl(long units, bool alwaysFourDecimals = false)
        {
            if (units <= 0L) return alwaysFourDecimals ? "0.0000 mL" : "0 mL";
            long whole = units / 10_000L;
            long frac = units % 10_000L;
            if (alwaysFourDecimals)
                return whole.ToString(CultureInfo.InvariantCulture) + "." + frac.ToString("0000", CultureInfo.InvariantCulture) + " mL";
            if (frac == 0L)
                return whole.ToString(CultureInfo.InvariantCulture) + " mL";
            string f = frac.ToString("0000", CultureInfo.InvariantCulture).TrimEnd('0');
            if (f.Length < 2) f = f.PadRight(2, '0');
            return whole.ToString(CultureInfo.InvariantCulture) + "." + f + " mL";
        }
    }
}
