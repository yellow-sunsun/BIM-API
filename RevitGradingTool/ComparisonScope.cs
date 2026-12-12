using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGradingTool
{
    // 比對範圍：作業分階段繳交時，有些構件（地形、車道、管道間…）不在這一階段的評分範圍，
    // 學生先畫了或還沒畫都不該算錯。被排除的構件在標準模型和學生模型都不比對：不顯示錯誤、不扣分。
    // 每個標準模型（每個階段）各存一份設定（ComparisonScopeStore）。
    // 不引用 Revit API，離線驗證工具也能用。
    public class ComparisonScope
    {
        // 不比對的構件類別：類別名稱（例如「地形實體」），也接受 Revit 類別代碼（例如 OST_Toposolid）
        public List<string> IgnoreCategories { get; set; } = new List<string>();

        // 族群或類型名稱含有這些字的構件不比對（例如「車道」：車道的樓板、梁、空心、地形都會一起排除）
        public List<string> IgnoreKeywords { get; set; } = new List<string>();

        // 學生畫到標準模型沒有的樓層：不算多餘（例如這一階段只要地下室，學生已經先畫了一樓）
        public bool IgnoreExtraFloors { get; set; }

        public bool IsEmpty =>
            Clean(IgnoreCategories).Count == 0 && Clean(IgnoreKeywords).Count == 0 && !IgnoreExtraFloors;

        public ComparisonScope Clone() => new ComparisonScope
        {
            IgnoreCategories = Clean(IgnoreCategories),
            IgnoreKeywords = Clean(IgnoreKeywords),
            IgnoreExtraFloors = IgnoreExtraFloors
        };

        // 這個構件是否因為類別或名稱被排除
        public bool Excludes(ElementSnapshot e)
        {
            if (e == null) return false;
            foreach (var c in Clean(IgnoreCategories))
                if (c == e.Category || c == e.CategoryKey) return true;
            string name = (e.FamilyName ?? "") + " " + (e.FamilyType ?? "");
            foreach (var k in Clean(IgnoreKeywords))
                if (name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // 套用到一對模型，回傳實際要比對的標準模型與學生模型（原本的快照不會被修改）
        public void Apply(ModelSnapshot standard, ModelSnapshot student,
            out ModelSnapshot scopedStandard, out ModelSnapshot scopedStudent)
        {
            scopedStandard = Filter(standard, e => !Excludes(e));
            var floors = IgnoreExtraFloors ? StandardFloors(scopedStandard, student) : null;
            scopedStudent = Filter(student, e => !Excludes(e) && (floors == null || !OnOtherFloor(e, floors)));
        }

        // 標準模型有構件的樓層。學生的樓層名稱和標準完全對不上（例如自己改了樓層名稱）時回傳 null、
        // 不做樓層判斷，避免整份作業被排除
        private static HashSet<string> StandardFloors(ModelSnapshot standard, ModelSnapshot student)
        {
            if (standard?.Elements == null || student?.Elements == null) return null;
            var floors = new HashSet<string>(standard.Elements
                .Where(e => !string.IsNullOrEmpty(e.Level)).Select(e => e.Level));
            if (floors.Count == 0) return null;
            return student.Elements.Any(e => e.Level != null && floors.Contains(e.Level)) ? floors : null;
        }

        private static bool OnOtherFloor(ElementSnapshot e, HashSet<string> floors) =>
            !string.IsNullOrEmpty(e.Level) && !floors.Contains(e.Level);

        private static ModelSnapshot Filter(ModelSnapshot s, Func<ElementSnapshot, bool> keep)
        {
            if (s == null) return null;
            return new ModelSnapshot
            {
                ModelName = s.ModelName,
                Elements = (s.Elements ?? new List<ElementSnapshot>()).Where(keep).ToList(),
                Levels = s.Levels
            };
        }

        // 排除了幾個構件（面板顯示用）
        public void CountExcluded(ModelSnapshot standard, ModelSnapshot student, out int standardCount, out int studentCount)
        {
            // 和比對時一樣，先把學生的樓層名稱、高程換算成標準的（樓層名稱打錯時，樓層規則才判斷得對）
            List<CompareError> levelErrors;
            student = LevelCheck.Normalize(standard, student, ComparisonEngine.EffectiveTolerances.Height, out levelErrors);
            ModelSnapshot s, t;
            Apply(standard, student, out s, out t);
            standardCount = (standard?.Elements?.Count ?? 0) - (s?.Elements?.Count ?? 0);
            studentCount = (student?.Elements?.Count ?? 0) - (t?.Elements?.Count ?? 0);
        }

        // 文字說明（面板、Excel 用）
        public string Describe()
        {
            if (IsEmpty) return "全部比對（沒有排除任何構件）";
            var parts = new List<string>();
            var cats = Clean(IgnoreCategories);
            if (cats.Count > 0) parts.Add("不比對類別：" + string.Join("、", cats));
            var keys = Clean(IgnoreKeywords);
            if (keys.Count > 0) parts.Add("名稱含" + string.Join("", keys.Select(k => "「" + k + "」")) + "的構件不比對");
            if (IgnoreExtraFloors) parts.Add("學生畫到標準模型沒有的樓層不算多餘");
            return string.Join("；", parts);
        }

        // 面板錯誤詳細最上面的一行
        public string PanelNote(ModelSnapshot standard, ModelSnapshot student)
        {
            int s, t;
            CountExcluded(standard, student, out s, out t);
            return "比對範圍：" + Describe() + "（排除標準模型 " + s + " 個、這位學生 " + t + " 個構件）";
        }

        // 「車道、管道間, 豎井」→ 車道／管道間／豎井
        public static List<string> ParseKeywords(string text) =>
            Clean((text ?? "").Split(new[] { ',', '，', '、', ';', '；', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));

        private static List<string> Clean(IEnumerable<string> items) =>
            (items ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim()).Distinct().ToList();
    }
}
