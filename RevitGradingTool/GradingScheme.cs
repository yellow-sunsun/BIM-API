using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace RevitGradingTool
{
    public enum ScoreMode
    {
        百分制,
        等第制
    }

    // 一種錯誤的扣分明細
    public class ScoreLine
    {
        public ErrorType Type;
        public string TypeName;
        public int Count;
        public double PointsEach;
        public double Deduction;   // 加權、上限之後實際扣的分數
    }

    public class ScoreResult
    {
        public double Score;          // 分數（依滿分）
        public double Percent;        // 換算成 100 分制，用來對照等第門檻
        public string Letter;         // 等第（A+～F）
        public double TotalDeduction;
        public List<ScoreLine> Lines = new List<ScoreLine>();
        public bool UseLetter;

        // 依設定顯示：百分制 →「87 分」；等第制 →「B+」
        public string Display => UseLetter ? Letter : FormatScore(Score) + " 分";

        public static string FormatScore(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    // 評分標準：助教可以在面板的「評分標準設定」修改，存在「文件\BIM批改系統\評分標準.json」。
    // 分數 = 滿分 − Σ（每個錯誤的扣分 × 類別加權），不低於最低分；等第依「分數 ÷ 滿分 × 100」對照門檻。
    public class GradingScheme
    {
        [Category("1. 計分方式")]
        [DisplayName("計分方式")]
        [Description("百分制：顯示分數；等第制：顯示 A+～F（報告中仍會附上分數給助教參考）")]
        public ScoreMode Mode { get; set; } = ScoreMode.百分制;

        [Category("1. 計分方式")]
        [DisplayName("滿分")]
        [Description("沒有任何錯誤時的分數，例如 100")]
        public double FullScore { get; set; } = 100;

        [Category("1. 計分方式")]
        [DisplayName("最低分")]
        [Description("扣到最後不會低於這個分數，例如 0 或 1")]
        public double MinScore { get; set; } = 0;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("缺少構件")]
        [Description("標準模型有、學生模型沒有，每個扣幾分")]
        public double MissingPoints { get; set; } = 5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("多餘構件")]
        [Description("學生多畫了標準模型沒有的構件，每個扣幾分")]
        public double ExtraPoints { get; set; } = 3;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("屬性錯誤")]
        [Description("位置對了，但類型、尺寸、材質、高度、翻轉等設定錯，每個扣幾分")]
        public double AttrPoints { get; set; } = 2;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("旋轉錯誤")]
        [Description("位置對了，但方向不對，每個扣幾分")]
        public double RotationPoints { get; set; } = 2;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("位置偏移")]
        [Description("同一個構件放錯位置或高度，每個扣幾分")]
        public double PositionPoints { get; set; } = 2;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("同一種錯誤最多扣幾分")]
        [Description("避免同一種錯誤把分數扣光；0 = 不設上限")]
        public double MaxPerType { get; set; } = 0;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("建築")]
        [Description("牆、樓板、門窗、樓梯、欄杆等的扣分倍數，1 = 不加權")]
        public double WeightArchitecture { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("結構")]
        [Description("結構柱、梁等的扣分倍數，例如結構比較重要可設 1.5")]
        public double WeightStructure { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("基礎結構")]
        public double WeightFoundation { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("機械")]
        public double WeightMechanical { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("電氣")]
        public double WeightElectrical { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("配管")]
        [Description("衛浴設備等配管類的扣分倍數")]
        public double WeightPlumbing { get; set; } = 1;

        [Category("3. 類別加權（扣分 × 倍數）")]
        [DisplayName("其他")]
        [Description("不屬於上面分組的構件")]
        public double WeightOther { get; set; } = 1;

        [Category("4. 等第門檻")]
        [DisplayName("等第門檻")]
        [Description("格式「等第:最低分」，用逗號分隔，分數以 100 分制計。例如 A+:90, A:85, A-:80, B+:77, B:73, B-:70, C+:67, C:63, C-:60, F:0")]
        public string LetterThresholds { get; set; } = DefaultThresholds;

        public const string DefaultThresholds = "A+:90, A:85, A-:80, B+:77, B:73, B-:70, C+:67, C:63, C-:60, F:0";

        public GradingScheme Clone() => (GradingScheme)MemberwiseClone();

        // 設定有問題時回傳說明文字，沒問題回傳 null
        public string Validate()
        {
            if (FullScore <= 0) return "滿分要大於 0。";
            if (MinScore < 0 || MinScore >= FullScore) return "最低分要介於 0 和滿分之間。";
            if (new[] { MissingPoints, ExtraPoints, AttrPoints, RotationPoints, PositionPoints, MaxPerType }.Any(v => v < 0))
                return "扣分不能是負數。";
            if (new[] { WeightArchitecture, WeightStructure, WeightFoundation, WeightMechanical, WeightElectrical, WeightPlumbing, WeightOther }.Any(v => v < 0))
                return "加權倍數不能是負數。";
            string err;
            ParseThresholds(LetterThresholds, out err);
            return err;
        }

        public double PointsOf(ErrorType t)
        {
            switch (t)
            {
                case ErrorType.Missing: return MissingPoints;
                case ErrorType.Extra: return ExtraPoints;
                case ErrorType.WrongRotation: return RotationPoints;
                case ErrorType.WrongPosition: return PositionPoints;
                default: return AttrPoints;
            }
        }

        public double WeightOf(string group)
        {
            switch (group ?? "")
            {
                case "建築": return WeightArchitecture;
                case "結構": return WeightStructure;
                case "基礎結構": return WeightFoundation;
                case "機械": return WeightMechanical;
                case "電氣": return WeightElectrical;
                case "配管": return WeightPlumbing;
                default: return WeightOther;
            }
        }

        // 單一錯誤扣幾分（未套用「同一種錯誤最多扣幾分」）
        public double DeductionOf(CompareError e) => e == null ? 0 : PointsOf(e.Type) * WeightOf(e.Group);

        public ScoreResult Score(IList<CompareError> errors)
        {
            var result = new ScoreResult { UseLetter = Mode == ScoreMode.等第制 };
            errors = errors ?? new List<CompareError>();

            foreach (ErrorType t in new[] { ErrorType.Missing, ErrorType.Extra, ErrorType.WrongAttr, ErrorType.WrongRotation, ErrorType.WrongPosition })
            {
                var list = errors.Where(e => e.Type == t).ToList();
                double deduction = list.Sum(e => DeductionOf(e));
                if (MaxPerType > 0) deduction = Math.Min(deduction, MaxPerType);
                result.Lines.Add(new ScoreLine
                {
                    Type = t,
                    TypeName = ExcelExporter.TypeName(t),
                    Count = list.Count,
                    PointsEach = PointsOf(t),
                    Deduction = Math.Round(deduction, 2)
                });
            }

            result.TotalDeduction = Math.Round(result.Lines.Sum(l => l.Deduction), 2);
            double score = Math.Max(MinScore, FullScore - result.TotalDeduction);
            result.Score = Math.Round(score, MidpointRounding.AwayFromZero);
            result.Percent = result.Score / FullScore * 100;
            result.Letter = LetterOf(result.Percent);
            return result;
        }

        public string LetterOf(double percent)
        {
            string err;
            var list = ParseThresholds(LetterThresholds, out err);
            if (err != null) list = ParseThresholds(DefaultThresholds, out err);
            foreach (var item in list)
                if (percent >= item.Value - 1e-9) return item.Key;
            return list.Count > 0 ? list[list.Count - 1].Key : "";
        }

        // 「A+:90, A:85, …」→ 依門檻由高到低排序
        public static List<KeyValuePair<string, double>> ParseThresholds(string text, out string error)
        {
            error = null;
            var list = new List<KeyValuePair<string, double>>();
            var items = (text ?? "").Split(new[] { ',', '，', ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in items)
            {
                var item = raw.Trim();
                if (item.Length == 0) continue;
                var parts = item.Split(new[] { ':', '：', '=' }, 2);
                double min;
                if (parts.Length != 2 || parts[0].Trim().Length == 0 ||
                    !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out min) ||
                    min < 0 || min > 100)
                {
                    error = "等第門檻格式不對：「" + item + "」。請用「等第:最低分」，例如 A+:90，分數介於 0～100。";
                    return list;
                }
                list.Add(new KeyValuePair<string, double>(parts[0].Trim(), min));
            }
            if (list.Count == 0) error = "至少要設定一個等第，例如 A+:90, F:0。";
            return list.OrderByDescending(kv => kv.Value).ToList();
        }

        // 報告「評分標準」頁用：把設定列成文字
        public List<object[]> DescribeRows()
        {
            var rows = new List<object[]>();
            rows.Add(new object[] { "計分方式", Mode.ToString() });
            rows.Add(new object[] { "滿分", FullScore });
            rows.Add(new object[] { "最低分", MinScore });
            rows.Add(new object[] { "缺少構件（每個）", MissingPoints });
            rows.Add(new object[] { "多餘構件（每個）", ExtraPoints });
            rows.Add(new object[] { "屬性錯誤（每個）", AttrPoints });
            rows.Add(new object[] { "旋轉錯誤（每個）", RotationPoints });
            rows.Add(new object[] { "位置偏移（每個）", PositionPoints });
            rows.Add(new object[] { "同一種錯誤最多扣", MaxPerType > 0 ? (object)MaxPerType : "不設上限" });
            rows.Add(new object[] { "類別加權", "建築 ×" + WeightArchitecture + "、結構 ×" + WeightStructure + "、基礎結構 ×" + WeightFoundation +
                                                  "、機械 ×" + WeightMechanical + "、電氣 ×" + WeightElectrical + "、配管 ×" + WeightPlumbing + "、其他 ×" + WeightOther });
            rows.Add(new object[] { "等第門檻（100 分制）", LetterThresholds });
            rows.Add(new object[] { "計算方式", "分數 = 滿分 − Σ（每個錯誤的扣分 × 類別加權），不低於最低分；等第依「分數 ÷ 滿分 × 100」對照門檻" });
            return rows;
        }
    }
}
