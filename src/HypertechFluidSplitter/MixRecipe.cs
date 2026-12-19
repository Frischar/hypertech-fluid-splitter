using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HypertechFluidSplitter
{
    public struct MixPart
    {
        public string LiquidId;
        public double Share; // 占总量的比例，0～1

        public MixPart(string liquidId, double share)
        {
            LiquidId = liquidId;
            Share = share;
        }
    }

    // 一份调配方案：总量 + 各成分占比。各成分互不牵动，合计不到 100% 时不能倒出。
    public sealed class MixRecipe
    {
        public const int MAX_PARTS = 7;
        public const long DEFAULT_TOTAL_UL = 1_000_000L;
        private const double SHARE_SCALE = 1e12;
        private const double COMPLETE_TOLERANCE = 0.0005; // 合计差 0.05% 以内算配满，如三个 33.33%

        public string PresetKey = MixPresets.KEY_BLANK;
        public bool Modified;
        public long TotalUl = DEFAULT_TOTAL_UL;
        public readonly List<MixPart> Parts = new List<MixPart>();

        public MixRecipe Clone()
        {
            var c = new MixRecipe { PresetKey = PresetKey, Modified = Modified, TotalUl = TotalUl };
            c.Parts.AddRange(Parts);
            return c;
        }

        public int IndexOf(string liquidId)
        {
            for (int i = 0; i < Parts.Count; i++)
            {
                if (Parts[i].LiquidId == liquidId) return i;
            }
            return -1;
        }

        private void SetShare(int i, double share) =>
            Parts[i] = new MixPart(Parts[i].LiquidId, share > 0.0 ? share : 0.0);

        private void Normalize()
        {
            if (Parts.Count == 0) return;
            double sum = 0.0;
            for (int i = 0; i < Parts.Count; i++) sum += Math.Max(0.0, Parts[i].Share);
            for (int i = 0; i < Parts.Count; i++)
                SetShare(i, sum > 0.0 ? Math.Max(0.0, Parts[i].Share) / sum : 1.0 / Parts.Count);
        }

        public double ShareSum()
        {
            double sum = 0.0;
            for (int i = 0; i < Parts.Count; i++) sum += Parts[i].Share;
            return sum;
        }

        // 合计是否为 100%
        public bool IsComplete => Math.Abs(ShareSum() - 1.0) <= COMPLETE_TOLERANCE;

        // 各成分的实际体积（uL）。配满时先向下取整，零头按小数部分从大到小补齐，总和与总量完全相等；
        // 没配满时各算各的。
        public long[] ComputeAmounts()
        {
            var amounts = new long[Parts.Count];
            if (Parts.Count == 0 || TotalUl <= 0L) return amounts;

            if (!IsComplete)
            {
                for (int i = 0; i < Parts.Count; i++) amounts[i] = (long)Math.Round(TotalUl * Parts[i].Share);
                return amounts;
            }
            double shareSum = ShareSum();

            var fraction = new double[Parts.Count];
            long used = 0L;
            for (int i = 0; i < Parts.Count; i++)
            {
                double exact = TotalUl * (Parts[i].Share / shareSum);
                amounts[i] = (long)Math.Floor(exact);
                fraction[i] = exact - amounts[i];
                used += amounts[i];
            }
            for (long left = TotalUl - used; left > 0L; left--)
            {
                int best = -1;
                for (int i = 0; i < Parts.Count; i++)
                {
                    if (Parts[i].Share > 0.0 && (best < 0 || fraction[i] > fraction[best])) best = i;
                }
                if (best < 0) break;
                amounts[best]++;
                fraction[best] -= 1.0;
            }
            return amounts;
        }

        // 改总量：占比不变，各成分等比缩放
        public void SetTotal(long totalUl) => TotalUl = Math.Max(0L, totalUl);

        // 改某一项的百分比：只动这一项，总量和其余成分都不变
        public void SetPercent(int index, double percent)
        {
            if (index < 0 || index >= Parts.Count) return;
            SetShare(index, Math.Min(1.0, percent / 100.0));
        }

        // 改某一项的体积：其余成分的体积不变，总量和百分比跟着变
        public void SetAmount(int index, long amountUl)
        {
            if (index < 0 || index >= Parts.Count) return;
            long[] amounts = ComputeAmounts();
            amounts[index] = Math.Max(0L, amountUl);
            long sum = 0L;
            for (int i = 0; i < amounts.Length; i++) sum += amounts[i];
            TotalUl = sum;
            if (sum <= 0L) return; // 全部清零时保留原来的占比，之后改总量还能恢复
            for (int i = 0; i < amounts.Length; i++) SetShare(i, (double)amounts[i] / sum);
        }

        public bool AddPart(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId) || Parts.Count >= MAX_PARTS || IndexOf(liquidId) >= 0) return false;
            Parts.Add(new MixPart(liquidId, Parts.Count == 0 ? 1.0 : 0.0));
            return true;
        }

        public void RemovePart(int index)
        {
            if (index < 0 || index >= Parts.Count) return;
            Parts.RemoveAt(index);
        }

        public void ReplaceParts(List<MixPart> parts)
        {
            Parts.Clear();
            if (parts == null) return;
            for (int i = 0; i < parts.Count && Parts.Count < MAX_PARTS; i++) Parts.Add(parts[i]);
        }

        // 在罐内存量、容器空位、溶剂三者限制下最多能倒多少；缺任何一种成分时为 0。
        // 没配满时按各成分现有的相互比例估算。
        public long MaxTotalUl(SplitterTank tank, long containerFreeUl)
        {
            if (tank == null || ShareSum() <= 0.0 || containerFreeUl <= 0L) return 0L;
            MixRecipe probe = Clone();
            probe.Normalize();
            double limit = Math.Min((double)containerFreeUl, (double)tank.MaxRawUlBySolvent());
            for (int i = 0; i < probe.Parts.Count; i++)
            {
                if (probe.Parts[i].Share > 0.0)
                    limit = Math.Min(limit, tank.GetAmountUl(probe.Parts[i].LiquidId) / probe.Parts[i].Share);
            }
            probe.TotalUl = (long)Math.Floor(limit);
            // 补零头可能让某一项多出 1 uL，往回退几步就能满足
            for (int guard = 0; guard < 64 && probe.TotalUl > 0L; guard++)
            {
                if (probe.FirstShortage(tank, probe.ComputeAmounts()) < 0) return probe.TotalUl;
                probe.TotalUl--;
            }
            return 0L;
        }

        public int FirstShortage(SplitterTank tank, long[] amounts)
        {
            for (int i = 0; i < Parts.Count; i++)
            {
                if (amounts[i] > tank.GetAmountUl(Parts[i].LiquidId)) return i;
            }
            return -1;
        }

        // ---------- 存取：预设键[*]|总量|成分:占比;成分:占比 ----------

        public string Serialize() =>
            PresetKey + (Modified ? "*" : "") + "|"
            + TotalUl.ToString(CultureInfo.InvariantCulture) + "|" + SerializeParts(Parts);

        public static MixRecipe Parse(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string[] seg = raw.Split('|');
            if (seg.Length != 3) return null;
            var mix = new MixRecipe { Modified = seg[0].EndsWith("*", StringComparison.Ordinal) };
            mix.PresetKey = seg[0].TrimEnd('*');
            if (long.TryParse(seg[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long total))
                mix.TotalUl = Math.Max(0L, total);
            mix.ReplaceParts(ParseParts(seg[2]));
            return mix;
        }

        internal static string SerializeParts(List<MixPart> parts)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (sb.Length > 0) sb.Append(';');
                sb.Append(parts[i].LiquidId).Append(':')
                    .Append(((long)Math.Round(parts[i].Share * SHARE_SCALE)).ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        internal static List<MixPart> ParseParts(string raw)
        {
            var list = new List<MixPart>();
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string entry in raw.Split(';'))
            {
                int sep = entry.LastIndexOf(':');
                if (sep <= 0) continue;
                if (!long.TryParse(entry.Substring(sep + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) continue;
                list.Add(new MixPart(entry.Substring(0, sep), Math.Max(0L, v) / SHARE_SCALE));
            }
            return list;
        }
    }

    // 预设：游戏里的 6 种水（杂质配比直接读原版数据）、空白配方、玩家存在这台机器上的配方
    public static class MixPresets
    {
        public const string KEY_BLANK = "blank";
        public const string DEFAULT_KEY = "w5"; // 沟渠水
        public const int WATER_COUNT = 6;
        public const int MAX_SAVED = 20;
        public const int MAX_NAME = 12;
        private const string WATER_PREFIX = "w";
        private const string SAVED_PREFIX = "c";

        // 各等级取的水占比，都落在原版该等级的纯度区间内（下限依次为 99.9 / 99 / 98 / 96 / 90 / 35）
        private static readonly double[] WaterShare = { 0.9995, 0.992, 0.982, 0.965, 0.93, 0.60 };

        public static string WaterKey(int grade) => WATER_PREFIX + grade.ToString(CultureInfo.InvariantCulture);

        public static bool IsSaved(string key) => TryParseId(key, SAVED_PREFIX, out _);

        private static bool TryParseId(string key, string prefix, out int id)
        {
            id = 0;
            return !string.IsNullOrEmpty(key) && key.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out id);
        }

        public static string DisplayName(string key, GameItem machine)
        {
            if (TryParseId(key, WATER_PREFIX, out int grade) && grade < WATER_COUNT)
                return WaterFeatureHelper.GetWaterDisplayName((int)Math.Round(WaterShare[grade] * 10000.0));
            if (TryParseId(key, SAVED_PREFIX, out int id))
                return LoadNames(machine).TryGetValue(id, out string name) ? name : Loc.T("ui_mix_saved_fmt", id);
            return Loc.T("ui_mix_blank");
        }

        public static List<MixPart> GetParts(string key, GameItem machine)
        {
            if (TryParseId(key, WATER_PREFIX, out int grade) && grade < WATER_COUNT) return BuildWater(grade);
            if (TryParseId(key, SAVED_PREFIX, out int id) && LoadSaved(machine).TryGetValue(id, out List<MixPart> parts)) return parts;
            return new List<MixPart>();
        }

        // 与原版 WaterHelper.AddWater 选用的杂质表一致
        private static List<MixPart> BuildWater(int grade)
        {
            Dictionary<string, float> dist =
                grade == 2 ? WaterPremadeHelper.baseWaterContaminantDistribution
                : grade == 4 ? WaterPremadeHelper.rustWaterContaminantDistribution
                : grade == 5 ? WaterPremadeHelper.gutterflowContaminantDistribution
                : WaterPremadeHelper.waterContaminantDistribution;

            var parts = new List<MixPart> { new MixPart(Liquid.LIQUID_WATER, WaterShare[grade]) };
            foreach (KeyValuePair<string, float> kv in dist)
            {
                Liquid liq = Liquid.Liquids.Find(l => l.currentPart == kv.Key);
                if (liq != null && kv.Value > 0f)
                    parts.Add(new MixPart(liq.identifier, (1.0 - WaterShare[grade]) * Math.Round(kv.Value, 4)));
            }

            double sum = 0.0;
            for (int i = 0; i < parts.Count; i++) sum += parts[i].Share;
            for (int i = 0; i < parts.Count; i++) parts[i] = new MixPart(parts[i].LiquidId, parts[i].Share / sum);
            return parts;
        }

        public static MixRecipe CreateDefault()
        {
            var mix = new MixRecipe { PresetKey = DEFAULT_KEY };
            mix.ReplaceParts(BuildWater(WATER_COUNT - 1));
            return mix;
        }

        // ---------- 玩家存的预设：编号=成分:占比;…|编号=… ----------

        public static SortedDictionary<int, List<MixPart>> LoadSaved(GameItem machine)
        {
            var saved = new SortedDictionary<int, List<MixPart>>();
            string raw = machine?.GetTagReadonly(Ids.TAG_MIX_PRESETS_STR).GetString();
            if (string.IsNullOrEmpty(raw)) return saved;
            foreach (string entry in raw.Split('|'))
            {
                int eq = entry.IndexOf('=');
                if (eq <= 0 || !int.TryParse(entry.Substring(0, eq), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
                List<MixPart> parts = MixRecipe.ParseParts(entry.Substring(eq + 1));
                if (parts.Count > 0) saved[id] = parts;
            }
            return saved;
        }

        private static void StoreSaved(GameItem machine, SortedDictionary<int, List<MixPart>> saved)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<int, List<MixPart>> kv in saved)
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('=').Append(MixRecipe.SerializeParts(kv.Value));
            }
            string raw = sb.ToString();
            machine.ModifyTag(Ids.TAG_MIX_PRESETS_STR, s => s.Enable().SetString(raw), skipValidate: true);
            machine.SyncModifiedState();
        }

        public static string SaveNew(GameItem machine, MixRecipe mix)
        {
            SortedDictionary<int, List<MixPart>> saved = LoadSaved(machine);
            if (mix.Parts.Count == 0 || saved.Count >= MAX_SAVED) return null;
            int id = 1;
            while (saved.ContainsKey(id)) id++;
            saved[id] = new List<MixPart>(mix.Parts);
            StoreSaved(machine, saved);
            SetName(machine, id, "");
            return SAVED_PREFIX + id.ToString(CultureInfo.InvariantCulture);
        }

        public static void Delete(GameItem machine, string key)
        {
            if (!TryParseId(key, SAVED_PREFIX, out int id)) return;
            SortedDictionary<int, List<MixPart>> saved = LoadSaved(machine);
            if (saved.Remove(id)) StoreSaved(machine, saved);
            SetName(machine, id, "");
        }

        // ---------- 预设的名字：编号=名字|编号=…，没改过名的不存 ----------

        // 分隔符不能进存档，尖括号会被当成富文本标记，表情符号字体里没有
        public static bool IsNameChar(char c) =>
            !char.IsControl(c) && !char.IsSurrogate(c) && c != '|' && c != '=' && c != '<' && c != '>';

        public static string CleanName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "")
            {
                if (IsNameChar(c)) sb.Append(c);
            }
            string clean = sb.ToString().Trim();
            return clean.Length > MAX_NAME ? clean.Substring(0, MAX_NAME).Trim() : clean;
        }

        private static SortedDictionary<int, string> LoadNames(GameItem machine)
        {
            var names = new SortedDictionary<int, string>();
            string raw = machine?.GetTagReadonly(Ids.TAG_MIX_PRESET_NAMES_STR).GetString();
            if (string.IsNullOrEmpty(raw)) return names;
            foreach (string entry in raw.Split('|'))
            {
                int eq = entry.IndexOf('=');
                if (eq <= 0 || !int.TryParse(entry.Substring(0, eq), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
                string name = CleanName(entry.Substring(eq + 1));
                if (name.Length > 0) names[id] = name;
            }
            return names;
        }

        private static void SetName(GameItem machine, int id, string name)
        {
            SortedDictionary<int, string> names = LoadNames(machine);
            names.TryGetValue(id, out string old);
            if (string.Equals(old ?? "", name, StringComparison.Ordinal)) return;
            if (name.Length > 0) names[id] = name;
            else names.Remove(id);

            var sb = new StringBuilder();
            foreach (KeyValuePair<int, string> kv in names)
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('=').Append(kv.Value);
            }
            string raw = sb.ToString();
            machine.ModifyTag(Ids.TAG_MIX_PRESET_NAMES_STR, s => s.Enable().SetString(raw), skipValidate: true);
            machine.SyncModifiedState();
        }

        // 玩家起的名字；没改过名时为空
        public static string CustomName(string key, GameItem machine) =>
            TryParseId(key, SAVED_PREFIX, out int id) && LoadNames(machine).TryGetValue(id, out string name) ? name : "";

        // 留空则恢复默认名字
        public static void Rename(string key, GameItem machine, string name)
        {
            if (TryParseId(key, SAVED_PREFIX, out int id) && LoadSaved(machine).ContainsKey(id))
                SetName(machine, id, CleanName(name));
        }

        public static string SavedKey(int id) => SAVED_PREFIX + id.ToString(CultureInfo.InvariantCulture);
    }
}
