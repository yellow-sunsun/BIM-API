using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevitGradingTool
{
    // 問題摘要的一項：同樣的錯合成一項（例如「【牆】牆高不對」33 處算 1 項，說明裡列出最常見的寫法）
    public class Issue
    {
        public int Rank;
        public int Tier;                                  // 1 = 缺少（沒做）、2 = 做錯、3 = 些微錯誤
        public string Title;
        public string Action;                             // 怎麼改（固定的說明）
        public string Floors = "";                        // 「FL2（13）、FL3（19）」
        public double Weight;                             // 排序用：這一項所有錯誤原本的扣分加總（不計上限）
        public List<CompareError> Errors = new List<CompareError>();
        public List<int> Numbers = new List<int>();       // 對應錯誤清單的編號（從 1 開始）
        public List<string> Variants = new List<string>();// 這一項裡各種寫法（例：「牆高應為 3100 mm，學生的是 3400 mm」），依次數排序
        public List<int> VariantCounts = new List<int>();

        public int Count => Errors.Count;

        public string TierName => Tier == 1 ? "缺少（沒做）" : Tier == 2 ? "做錯" : "些微錯誤";

        // 「先修」：排在前 5 項、而且不是些微錯誤；些微錯誤「有空再修」
        public string Priority => Tier == 3 ? "有空再修" : Rank <= 5 ? "先修" : "再修";

        // 怎麼改＋最常見的幾種情況
        public string Hint
        {
            get
            {
                string s = Action;
                if (Variants.Count > 0)
                {
                    var parts = Variants.Take(3).Select((v, i) => Variants.Count == 1 && VariantCounts[i] == Count ? v : v + "（" + VariantCounts[i] + " 處）");
                    s += "：" + string.Join("；", parts) + (Variants.Count > 3 ? "；…另有 " + (Variants.Count - 3) + " 種" : "");
                }
                if (Errors.Select(e => e.Level).Where(l => !string.IsNullOrEmpty(l)).Distinct().Count() >= 2 && Count >= 2)
                    s += "。好幾層都有，可能是複製樓層時一起帶過去，改好一層再複製會比較快";
                return s;
            }
        }

        public string NumberText(int max = 8)
        {
            string s = string.Join("、", Numbers.Take(max).Select(n => "#" + n));
            return Numbers.Count > max ? s + "…（共 " + Numbers.Count + " 個）" : s;
        }
    }

    // 問題摘要：學生看到幾百個錯誤會不知道從哪裡開始修。
    // 把同樣的錯合成一項（同一類構件、同一種錯），依影響大小排序（每個錯誤原本的扣分加總：缺少 3、做錯 1.5…），
    // 前 5 項標「先修」，些微錯誤排最後。只整理顯示方式，不影響比對結果和分數
    public static class IssueSummary
    {
        public static List<Issue> Build(IList<CompareError> errors, GradingScheme scheme)
        {
            scheme = scheme ?? new GradingScheme();
            errors = errors ?? new List<CompareError>();
            var byKey = new Dictionary<string, Issue>();
            var all = new List<Issue>();
            var variantCount = new Dictionary<Issue, Dictionary<string, int>>();
            for (int i = 0; i < errors.Count; i++)
            {
                var e = errors[i];
                if (e == null) continue;
                string key = Classify(e, scheme, out string title, out string action, out int tier, out string variant);
                if (!byKey.TryGetValue(key, out var issue))
                {
                    issue = new Issue { Tier = tier, Title = title, Action = action };
                    byKey[key] = issue;
                    all.Add(issue);
                    variantCount[issue] = new Dictionary<string, int>();
                }
                issue.Errors.Add(e);
                issue.Numbers.Add(i + 1);
                issue.Weight += scheme.DeductionOf(e);
                if (!string.IsNullOrEmpty(variant))
                    variantCount[issue][variant] = (variantCount[issue].TryGetValue(variant, out int c) ? c : 0) + 1;
            }

            foreach (var issue in all)
            {
                foreach (var kv in variantCount[issue].OrderByDescending(kv => kv.Value))
                {
                    issue.Variants.Add(kv.Key);
                    issue.VariantCounts.Add(kv.Value);
                }
                var floors = issue.Errors.Where(e => !string.IsNullOrEmpty(e.Level))
                    .GroupBy(e => e.Level).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
                issue.Floors = string.Join("、", floors.Select(g => issue.Count == 1 ? g.Key : g.Key + "（" + g.Count() + "）"));
            }

            var sorted = all.OrderBy(t => t.Tier == 3 ? 1 : 0).ThenByDescending(t => t.Weight).ThenByDescending(t => t.Count).ToList();
            for (int i = 0; i < sorted.Count; i++) sorted[i].Rank = i + 1;
            return sorted;
        }

        // 合併用的鍵、這一項的標題、怎麼改、這個錯誤屬於哪一種寫法（列在說明裡）
        private static string Classify(CompareError e, GradingScheme scheme, out string title, out string action,
                                       out int tier, out string variant)
        {
            string cat = string.IsNullOrEmpty(e.Category) ? "構件" : e.Category;
            string desc = string.IsNullOrEmpty(e.FamilyName) || e.FamilyName == e.FamilyType
                ? (e.FamilyType ?? "") : (e.FamilyName + " " + e.FamilyType);
            string core = Core(e.Detail);

            if (e.Type == ErrorType.Missing)
            {
                tier = 1;
                title = $"少了【{cat}】";
                action = "照標準模型補畫（位置見錯誤清單）";
                variant = desc;
                return "M|" + cat;
            }
            if (scheme.IsMinor(e))
            {
                tier = 3;
                string kind = e.Type == ErrorType.WrongPosition ? "位置" : "尺寸";
                title = $"【{cat}】{kind}只差一點（差距 ≤ {ScoreResult.FormatScore(scheme.MinorThreshold)} mm）";
                action = "有空再修";
                variant = e.Type == ErrorType.WrongPosition ? null : core;
                return "m|" + cat + "|" + kind;
            }
            tier = 2;
            switch (e.Type)
            {
                case ErrorType.Extra:
                    title = $"多畫了【{cat}】";
                    action = "標準模型沒有：確認是不是畫錯位置、畫錯樓層，或不需要畫";
                    variant = desc;
                    return "E|" + cat;
                case ErrorType.WrongRotation:
                    title = $"【{cat}】方向不對";
                    action = "轉到和標準模型相同的方向";
                    variant = core;
                    return "R|" + cat;
                case ErrorType.WrongPosition:
                    bool heightOnly = (e.Detail ?? "").Contains("標高不同");
                    title = heightOnly ? $"【{cat}】高度（標高）放錯" : $"【{cat}】位置放錯";
                    action = heightOnly ? "改成標準模型的高度（各處的高度見錯誤清單）" : "移到標準模型的位置（各處的座標見錯誤清單）";
                    variant = null;
                    return "P|" + cat + "|" + (heightOnly ? "Z" : "XY");
            }

            // 屬性錯誤：依「錯在哪幾項」合併（牆高、類型、材質…），各種數值列在說明裡
            variant = Regex.Replace(Regex.Replace(core, @"^【[^】]*】", ""), @"^(外形不同|畫法和標準不同)：", "");
            if ((e.Detail ?? "").StartsWith("【樓層】"))
            {
                title = "【樓層】高程不對";
                action = "改正樓層高程";
                return "L";
            }
            var keys = e.DiffKeys ?? new List<string>();
            var parts = new List<string>();
            if (keys.Contains("類型") || keys.Contains("族群")) parts.Add("類型選錯");
            if (keys.Contains("材質")) parts.Add("材質不對");
            if (keys.Contains("畫法")) parts.Add("畫法和標準不同");
            if (keys.Any(ShapeKeys.IsShapeKey) || (e.Detail ?? "").Contains("外形不同")) parts.Add("外形和標準不同");
            var nums = keys.Where(k => k != "類型" && k != "族群" && k != "材質" && k != "畫法" && !ShapeKeys.IsShapeKey(k)).ToList();
            if (nums.Count > 0) parts.Add(string.Join("、", nums) + "不對");
            if (parts.Count == 0) parts.Add("設定不對");
            title = $"【{cat}】" + string.Join("、", parts);
            action = parts[0] == "類型選錯" ? "換成標準模型用的族群、類型"
                   : parts[0] == "材質不對" ? "改成標準模型的材質"
                   : parts[0] == "畫法和標準不同" || parts[0] == "外形和標準不同" ? "對照標準模型重畫"
                   : "修改類型或參數，改成標準模型的數值";
            return "A|" + cat + "|" + title;
        }

        // 說明的主要部分：去掉最後括號裡的補充（跟著改變的構件、類型修改說明）和「位置也差了」
        private static string Core(string detail)
        {
            string s = (detail ?? "").Trim();
            s = Regex.Replace(s, @"；位置也差了 [\d.]+ mm", "");
            string prev;
            do
            {
                prev = s;
                s = Regex.Replace(s, @"（[^（）]*）$", "").Trim();
            } while (s != prev);
            return s;
        }
    }
}
