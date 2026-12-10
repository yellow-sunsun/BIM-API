using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGradingTool
{
    // 一組疑似抄襲：兩位學生之間，或學生和標準答案之間
    public class PlagiarismPair
    {
        public string StudentA;
        public string StudentB;          // WithStandard = true 時是「標準答案」
        public bool WithStandard;
        public string Basis = PlagiarismChecker.BasisIds;   // 判斷依據：相同構件（UniqueId）／共同錯誤
        public int Shared;               // 相同構件：共用的構件數；共同錯誤：一模一樣的錯誤種類數
        public int CountA;               // 相同構件：比對用的構件數；共同錯誤：這位學生的錯誤種類數
        public int CountB;
        public double Similarity;        // 0～1：共用數 ÷ 比較少的那一份
        public string Verdict;           // 高度可疑／可疑
        public List<string> Evidence = new List<string>();   // 共同錯誤舉例（給助教開模型確認用）
    }

    public class PlagiarismReport
    {
        public List<PlagiarismPair> Pairs = new List<PlagiarismPair>();
        public bool HasIds;              // 快照裡有沒有 UniqueId（舊快照沒有）
        public bool HasErrors;           // 有沒有做共同錯誤比對（需要比對結果）
        public int StudentCount;
        public int CommonIgnored;        // 太多人共用、視為老師提供的起始內容而略過的構件數
        public int CommonErrorsIgnored;  // 太多人都犯、視為常見錯誤而略過的錯誤數

        public List<PlagiarismPair> For(string student)
        {
            return Pairs.Where(p => p.StudentA == student || (!p.WithStandard && p.StudentB == student)).ToList();
        }
    }

    // 抄襲檢查，兩種依據：
    // 一、相同構件（UniqueId）：Revit 建立構件時就固定、之後不會改變的身分證。
    //     各自從頭建模的兩個人，UniqueId 幾乎不可能相同；A 拿 B 的檔案修改時，沒被刪掉的構件 UniqueId 都一樣。
    //       1. 學生和標準答案：共用比例高 → 可能拿到標準答案檔修改
    //       2. 同學之間：先扣掉標準答案也有的構件，再看兩人共用的比例 → 可能互相拿檔案修改
    //     很多人都共用的構件（超過一半的學生）視為老師提供的起始檔內容，不算抄襲。
    //     弱點：把構件全選「複製貼上」到新專案，UniqueId 會全部重新產生，這個方法就抓不到。
    // 二、共同錯誤：兩個人犯的錯一模一樣（同一個構件、同樣的錯法：偏移量相同、填錯的類型相同、多畫在同一個位置…）。
    //     複製貼上到新檔也不會改變，用來補上面的弱點。
    //     同一種錯法（例如整層沒畫、整批牆用錯同一種類型）只算 1 種，避免一個習慣性錯誤被灌成很多個；
    //     超過兩成學生（至少 3 人）都犯的錯視為常見錯誤，不算證據。
    public static class PlagiarismChecker
    {
        public const string BasisIds = "相同構件";
        public const string BasisErrors = "共同錯誤";

        public const double Suspect = 0.30;   // 相同構件：相似度 30% 以上列為可疑
        public const double High = 0.60;      // 60% 以上列為高度可疑
        public const int MinShared = 10;      // 至少共用 10 個構件才列出，避免小模型誤判

        public const double ErrorSuspect = 0.50;   // 共同錯誤：佔錯誤比較少那一位的 50% 以上列為可疑
        public const double ErrorHigh = 0.80;      // 80% 以上列為高度可疑
        public const int MinSharedErrors = 3;      // 至少 3 種一模一樣的錯誤才列出
        public const double CommonErrorRate = 0.20;   // 超過兩成學生（至少 3 人）都犯的錯 = 常見錯誤

        public static PlagiarismReport Check(ModelSnapshot standard, IList<string> names, IList<ModelSnapshot> snapshots,
                                             IList<List<CompareError>> errors = null)
        {
            int n = Math.Min(names?.Count ?? 0, snapshots?.Count ?? 0);
            var report = new PlagiarismReport { StudentCount = n };

            CheckIds(report, standard, names, snapshots, n);
            if (errors != null)
                CheckErrors(report, names, errors, n);

            report.Pairs = report.Pairs
                .OrderBy(p => p.Verdict == "高度可疑" ? 0 : 1)
                .ThenByDescending(p => p.Similarity)
                .ThenByDescending(p => p.Shared)
                .ToList();
            return report;
        }

        // ---------------- 一、相同構件（UniqueId） ----------------

        private static void CheckIds(PlagiarismReport report, ModelSnapshot standard, IList<string> names,
                                     IList<ModelSnapshot> snapshots, int n)
        {
            var std = IdSet(standard);
            var sets = new List<HashSet<string>>();
            for (int i = 0; i < n; i++) sets.Add(IdSet(snapshots[i]));

            report.HasIds = std.Count > 0 || sets.Any(s => s.Count > 0);
            if (!report.HasIds) return;

            // 1. 學生 vs 標準答案
            for (int i = 0; i < n; i++)
            {
                if (sets[i].Count == 0) continue;
                int shared = sets[i].Count(id => std.Contains(id));
                double sim = shared / (double)sets[i].Count;
                if (shared >= MinShared && sim >= Suspect)
                {
                    report.Pairs.Add(new PlagiarismPair
                    {
                        StudentA = names[i],
                        StudentB = "標準答案",
                        WithStandard = true,
                        Basis = BasisIds,
                        Shared = shared,
                        CountA = sets[i].Count,
                        CountB = std.Count,
                        Similarity = sim,
                        Verdict = sim >= High ? "高度可疑" : "可疑"
                    });
                }
            }

            // 2. 同學之間：只看標準答案沒有的構件
            var own = new List<HashSet<string>>();
            for (int i = 0; i < n; i++)
                own.Add(new HashSet<string>(sets[i].Where(id => !std.Contains(id))));

            var owners = Owners(own.Select(s => (IEnumerable<string>)s).ToList());

            // 超過一半的學生（至少 3 人）都有的構件：老師發的起始檔內容，從兩邊的構件數一起扣掉
            int commonLimit = Math.Max(3, (n + 1) / 2);
            var shared2 = new Dictionary<long, int>();
            foreach (var kv in owners)
            {
                var list = kv.Value;
                if (list.Count < 2) continue;
                if (n >= 3 && list.Count >= commonLimit)
                {
                    report.CommonIgnored++;
                    foreach (int i in list) own[i].Remove(kv.Key);
                    continue;
                }
                foreach (long key in PairKeys(list, n))
                {
                    int c;
                    shared2.TryGetValue(key, out c);
                    shared2[key] = c + 1;
                }
            }

            foreach (var kv in shared2)
            {
                int i = (int)(kv.Key / n), j = (int)(kv.Key % n);
                int shared = kv.Value;
                int smaller = Math.Min(own[i].Count, own[j].Count);
                if (smaller == 0) continue;
                double sim = Math.Min(1.0, shared / (double)smaller);
                if (shared >= MinShared && sim >= Suspect)
                {
                    report.Pairs.Add(new PlagiarismPair
                    {
                        StudentA = names[i],
                        StudentB = names[j],
                        WithStandard = false,
                        Basis = BasisIds,
                        Shared = shared,
                        CountA = own[i].Count,
                        CountB = own[j].Count,
                        Similarity = sim,
                        Verdict = sim >= High ? "高度可疑" : "可疑"
                    });
                }
            }
        }

        // ---------------- 二、共同錯誤 ----------------

        private static void CheckErrors(PlagiarismReport report, IList<string> names, IList<List<CompareError>> errors, int n)
        {
            // 每位學生的錯誤指紋（同一個構件 + 同樣的錯法）→ 代表這個指紋的錯誤
            var prints = new List<Dictionary<string, CompareError>>();
            var styleOf = new Dictionary<string, string>();
            for (int i = 0; i < n; i++)
            {
                var d = new Dictionary<string, CompareError>();
                var list = i < errors.Count ? errors[i] : null;
                if (list != null)
                {
                    foreach (var e in list)
                    {
                        if (e == null) continue;
                        string fp = Fingerprint(e);
                        if (d.ContainsKey(fp)) continue;
                        d[fp] = e;
                        if (!styleOf.ContainsKey(fp)) styleOf[fp] = Style(e);
                    }
                }
                prints.Add(d);
            }
            report.HasErrors = prints.Any(p => p.Count > 0);
            if (!report.HasErrors) return;

            var owners = Owners(prints.Select(p => (IEnumerable<string>)p.Keys).ToList());

            // 超過兩成學生（至少 3 人）都犯的錯：常見錯誤，不算證據
            int commonLimit = Math.Max(3, (int)Math.Ceiling(n * CommonErrorRate));
            var ignored = new HashSet<string>();
            if (n >= 3)
                foreach (var kv in owners)
                    if (kv.Value.Count >= commonLimit) ignored.Add(kv.Key);
            report.CommonErrorsIgnored = ignored.Count;

            // 每位學生的「錯誤種類」（同一種錯法算 1 種）
            var styles = prints.Select(p => new HashSet<string>(
                p.Keys.Where(k => !ignored.Contains(k)).Select(k => styleOf[k]))).ToList();

            // 兩兩共同的錯誤指紋
            var sharedPrints = new Dictionary<long, List<string>>();
            foreach (var kv in owners)
            {
                if (kv.Value.Count < 2 || ignored.Contains(kv.Key)) continue;
                foreach (long key in PairKeys(kv.Value, n))
                {
                    List<string> l;
                    if (!sharedPrints.TryGetValue(key, out l)) { l = new List<string>(); sharedPrints[key] = l; }
                    l.Add(kv.Key);
                }
            }

            foreach (var kv in sharedPrints)
            {
                int i = (int)(kv.Key / n), j = (int)(kv.Key % n);
                var groups = kv.Value.GroupBy(fp => styleOf[fp]).ToList();
                int shared = groups.Count;
                int smaller = Math.Min(styles[i].Count, styles[j].Count);
                if (smaller == 0) continue;
                double sim = Math.Min(1.0, shared / (double)smaller);
                if (shared < MinSharedErrors || sim < ErrorSuspect) continue;

                var pair = new PlagiarismPair
                {
                    StudentA = names[i],
                    StudentB = names[j],
                    WithStandard = false,
                    Basis = BasisErrors,
                    Shared = shared,
                    CountA = styles[i].Count,
                    CountB = styles[j].Count,
                    Similarity = sim,
                    Verdict = sim >= ErrorHigh ? "高度可疑" : "可疑"
                };
                foreach (var g in groups.OrderByDescending(g => Strength(prints[i][g.First()])).Take(5))
                    pair.Evidence.Add(Describe(prints[i][g.First()], g.Count()));
                report.Pairs.Add(pair);
            }
        }

        // 錯誤指紋：同一個構件 + 同樣的錯法。座標都用「對齊標準模型後」的座標，整棟搬移過也一樣
        private static string Fingerprint(CompareError e)
        {
            string cat = Cat(e);
            switch (e.Type)
            {
                case ErrorType.Missing:
                    return e.StdElementId != 0
                        ? "M|" + e.StdElementId
                        : "M|" + cat + "|" + Grid(e.X, e.Y, e.Z, 100);
                case ErrorType.Extra:
                    // 多畫的構件：同類別、同類型、放在同一個位置（100mm 內）
                    return "E|" + cat + "|" + e.FamilyName + "|" + e.FamilyType + "|" + Grid(e.StudentX, e.StudentY, e.StudentZ, 100);
                case ErrorType.WrongPosition:
                    // 同一個構件、往同一個方向偏移同樣的距離（50mm 內）
                    return "P|" + e.StdElementId + "|" + Grid(e.StudentX - e.X, e.StudentY - e.Y, e.StudentZ - e.Z, 50);
                case ErrorType.WrongRotation:
                    return "R|" + e.StdElementId + "|" + e.Detail;
                default:
                    // 屬性錯誤：同一個構件、錯成一樣的值（說明裡有「應為…，學生的是…」）
                    return "A|" + e.StdElementId + "|" + e.Detail;
            }
        }

        // 錯誤種類：同一種錯法算 1 種，例如整層沒畫、整批牆用錯同一種類型、牆的定位線設錯造成整批偏移
        private static string Style(CompareError e)
        {
            string cat = Cat(e);
            switch (e.Type)
            {
                case ErrorType.Missing:
                    return "M|" + e.Level;
                case ErrorType.Extra:
                    return "E|" + cat + "|" + e.FamilyType + "|" + e.Level;
                case ErrorType.WrongPosition:
                    double dx = e.StudentX - e.X, dy = e.StudentY - e.Y, dz = e.StudentZ - e.Z;
                    return "P|" + cat + "|" + (long)Math.Round(Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0);
                case ErrorType.WrongRotation:
                    return "R|" + cat + "|" + StudentSide(e.Detail);
                default:
                    return "A|" + cat + "|" + StudentSide(e.Detail);
            }
        }

        // 舉例時優先列出最有說服力的：位置偏移量相同 > 多畫在同一處 > 填錯同樣的值 > 少畫同一個構件
        private static int Strength(CompareError e)
        {
            switch (e.Type)
            {
                case ErrorType.WrongPosition: return 4;
                case ErrorType.Extra: return 3;
                case ErrorType.WrongRotation: return 2;
                case ErrorType.WrongAttr: return 2;
                default: return 1;
            }
        }

        // 說明文字只留「學生的是…」那一段（正確值不同但錯成同一個值，算同一種錯法）
        private static string StudentSide(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return "";
            var parts = detail.Split('；').Select(s =>
            {
                int k = s.IndexOf("學生", StringComparison.Ordinal);
                return k >= 0 ? s.Substring(k) : s;
            });
            return string.Join("；", parts);
        }

        private static string Describe(CompareError e, int count)
        {
            string head = TypeText(e.Type) + "【" + e.Category + "】" + (string.IsNullOrEmpty(e.Level) ? "" : e.Level + " ");
            string detail = e.Detail ?? "";
            if (detail.Length > 70) detail = detail.Substring(0, 70) + "…";
            return head + detail + (count > 1 ? "（同樣錯法共 " + count + " 個構件）" : "");
        }

        private static string TypeText(ErrorType t)
        {
            switch (t)
            {
                case ErrorType.Missing: return "缺少";
                case ErrorType.Extra: return "多餘";
                case ErrorType.WrongRotation: return "旋轉錯誤";
                case ErrorType.WrongPosition: return "位置偏移";
                default: return "屬性錯誤";
            }
        }

        private static string Cat(CompareError e)
        {
            return string.IsNullOrEmpty(e.CategoryKey) ? (e.Category ?? "") : e.CategoryKey;
        }

        private static string Grid(double x, double y, double z, double step)
        {
            // 轉成整數：避免 -0 和 0 被當成不同（整棟搬移後的微小誤差會出現 -0.0001 這種值）
            return (long)Math.Round(x / step) + "," + (long)Math.Round(y / step) + "," + (long)Math.Round(z / step);
        }

        // ---------------- 共用 ----------------

        // 每個 key 出現在哪些學生（學生編號由小到大）
        private static Dictionary<string, List<int>> Owners(IList<IEnumerable<string>> keysPerStudent)
        {
            var owners = new Dictionary<string, List<int>>();
            for (int i = 0; i < keysPerStudent.Count; i++)
            {
                foreach (var k in keysPerStudent[i])
                {
                    List<int> list;
                    if (!owners.TryGetValue(k, out list)) { list = new List<int>(); owners[k] = list; }
                    list.Add(i);
                }
            }
            return owners;
        }

        private static IEnumerable<long> PairKeys(List<int> list, int n)
        {
            for (int a = 0; a < list.Count; a++)
                for (int b = a + 1; b < list.Count; b++)
                    yield return (long)list[a] * n + list[b];
        }

        // 給助教看的文字結果（面板對話框用）
        public static string ToText(PlagiarismReport report)
        {
            var lines = new List<string>();
            lines.Add("抄襲檢查結果（共 " + report.StudentCount + " 位學生）");
            lines.Add("");

            // 一、相同構件
            lines.Add("一、相同構件（UniqueId）");
            lines.Add("　比對 Revit 構件的 UniqueId（建立時就固定的身分證）。拿別人的檔案修改時，沒被刪掉的構件都會一樣。");
            lines.Add("　相似度 = 共用構件數 ÷ 構件比較少的那一份；30% 以上可疑、60% 以上高度可疑。");
            if (!report.HasIds)
            {
                lines.Add("　目前的快照沒有 UniqueId 資料，請重新建置外掛後再匯入一次學生模型。");
            }
            else
            {
                var ids = report.Pairs.Where(p => p.Basis == BasisIds).ToList();
                if (ids.Count == 0) lines.Add("　→ 沒有發現。");
                foreach (var p in ids)
                {
                    string who = p.WithStandard ? p.StudentA + "  ↔  標準答案" : p.StudentA + "  ↔  " + p.StudentB;
                    lines.Add("　[" + p.Verdict + "] " + who);
                    lines.Add("　　共用 " + p.Shared + " 個構件，相似度 " + Percent(p.Similarity) +
                              (p.WithStandard ? "（可能拿到標準答案檔修改）" : "（可能互相拿檔案修改）"));
                }
                if (report.CommonIgnored > 0)
                    lines.Add("　（有 " + report.CommonIgnored + " 個構件超過一半的學生都有，視為老師提供的起始檔內容，不計入）");
            }
            lines.Add("");

            // 二、共同錯誤
            lines.Add("二、共同錯誤");
            lines.Add("　比對兩人犯的錯是否一模一樣：同一個構件、同樣的錯法（偏移量相同、填錯同樣的類型、多畫在同一個位置…）。");
            lines.Add("　「複製貼上到新專案」會讓 UniqueId 全部換掉，但錯誤還是一樣，這一項可以補上。");
            lines.Add("　同一種錯法（例如整層沒畫、整批牆用錯同一種類型）只算 1 種；超過兩成學生（至少 3 人）都犯的錯視為常見錯誤，不算。");
            lines.Add("　至少 " + MinSharedErrors + " 種一模一樣的錯誤，而且佔錯誤比較少那一位的 50% 以上可疑、80% 以上高度可疑。");
            if (!report.HasErrors)
            {
                lines.Add("　沒有比對結果（或所有學生都沒有錯誤），無法比對共同錯誤。");
            }
            else
            {
                var errs = report.Pairs.Where(p => p.Basis == BasisErrors).ToList();
                if (errs.Count == 0) lines.Add("　→ 沒有發現。");
                foreach (var p in errs)
                {
                    lines.Add("　[" + p.Verdict + "] " + p.StudentA + "  ↔  " + p.StudentB);
                    lines.Add("　　一模一樣的錯誤 " + p.Shared + " 種（兩人各有 " + p.CountA + "、" + p.CountB + " 種），相似度 " +
                              Percent(p.Similarity));
                    foreach (var ev in p.Evidence) lines.Add("　　・" + ev);
                }
                if (report.CommonErrorsIgnored > 0)
                    lines.Add("　（有 " + report.CommonErrorsIgnored + " 個錯誤很多人都犯，視為常見錯誤，不計入）");
                lines.Add("　注意：錯誤很少（少於 " + MinSharedErrors + " 種）的學生無法用這個方法判斷。");
            }

            lines.Add("");
            lines.Add("提醒：這只是線索，請打開兩份模型確認後再判斷。");
            return string.Join(Environment.NewLine, lines);
        }

        public static string Percent(double v)
        {
            return Math.Round(v * 100) + "%";
        }

        private static HashSet<string> IdSet(ModelSnapshot s)
        {
            var set = new HashSet<string>();
            if (s?.Elements == null) return set;
            foreach (var e in s.Elements)
                if (!string.IsNullOrEmpty(e.UniqueId)) set.Add(e.UniqueId);
            return set;
        }
    }
}
