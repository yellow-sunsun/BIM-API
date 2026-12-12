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
        public bool Minor;         // 「些微錯誤」那一行（差距很小的位置偏移、尺寸錯誤）
    }

    public class ScoreResult
    {
        public double Score;          // 分數（依滿分）
        public double Percent;        // 換算成 100 分制，用來對照等第門檻
        public string Letter;         // 等第（A+～F）
        public double TotalDeduction;
        public List<ScoreLine> Lines = new List<ScoreLine>();
        public bool UseLetter;
        public double Completeness = 100;      // 完成度（%）：標準模型的構件中學生有畫的比例
        public bool LimitedByCompleteness;     // 分數被「不超過完成度」壓低

        // 依設定顯示：百分制 →「87 分」；等第制 →「B+」
        public string Display => UseLetter ? Letter : FormatScore(Score) + " 分";

        public static string FormatScore(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    // 評分標準：助教可以在面板的「評分標準設定」修改，存在「文件\BIM批改系統\評分標準.json」。
    // 錯誤依嚴重程度分三級：缺少（完全沒做）＞ 做錯（多餘、屬性、旋轉、偏移）＞ 些微錯誤（差距很小），扣分與上限依序遞減。
    // 分數 = 滿分 − Σ（每個錯誤的扣分 × 類別加權），每一種錯誤最多扣到各自的上限，不低於最低分；
    // 開啟「分數不超過完成度」時，分數最多到「完成度 × 滿分」。等第依「分數 ÷ 滿分 × 100」對照門檻。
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
        [DisplayName("缺少構件（沒做）")]
        [Description("標準模型有、學生模型沒有（完全沒做），每個扣幾分。建議比做錯重。預設 3 分。")]
        public double MissingPoints { get; set; } = 3;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("多餘構件")]
        [Description("學生多畫了標準模型沒有的構件（做錯），每個扣幾分。預設 1.5 分。")]
        public double ExtraPoints { get; set; } = 1.5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("屬性錯誤")]
        [Description("位置對了，但類型、尺寸、材質、高度、翻轉等設定錯（做錯），每個扣幾分。預設 1.5 分。")]
        public double AttrPoints { get; set; } = 1.5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("旋轉錯誤")]
        [Description("位置對了，但方向不對（做錯），每個扣幾分。預設 1.5 分。")]
        public double RotationPoints { get; set; } = 1.5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("位置偏移")]
        [Description("同一個構件放錯位置或高度（做錯），每個扣幾分。預設 1.5 分。")]
        public double PositionPoints { get; set; } = 1.5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("些微錯誤")]
        [Description("位置偏移或尺寸錯誤，但只差一點（不超過「些微錯誤範圍」）時，每個扣幾分。建議比做錯輕。預設 0.5 分。")]
        public double MinorPoints { get; set; } = 0.5;

        [Category("2. 每個錯誤扣幾分")]
        [DisplayName("些微錯誤範圍（mm）")]
        [Description("超過容差、但差距不超過這個值的位置偏移、尺寸（高度、厚度、長度…）錯誤算「些微錯誤」；" +
                     "類型、材質、旋轉、缺少、多餘不算些微。0 = 不區分，一律照錯誤類型扣分。預設 100 mm。")]
        public double MinorThreshold { get; set; } = 100;

        [Category("3. 扣分上限")]
        [DisplayName("缺少構件最多扣")]
        [Description("缺少構件加起來最多扣幾分；0 = 不設上限。預設 20 分。" +
                     "缺很多時（例如少畫兩成以上）由「分數不超過完成度」繼續往下壓。")]
        public double MissingCap { get; set; } = 20;

        [Category("3. 扣分上限")]
        [DisplayName("做錯最多扣（每一種）")]
        [Description("多餘、屬性錯誤、旋轉錯誤、位置偏移各自最多扣幾分，避免同一個習慣錯誤一路扣到極低分；0 = 不設上限。預設 5 分。")]
        public double WrongCap { get; set; } = 5;

        [Category("3. 扣分上限")]
        [DisplayName("些微錯誤最多扣")]
        [Description("些微錯誤加起來最多扣幾分；0 = 不設上限。預設 3 分。")]
        public double MinorCap { get; set; } = 3;

        [Category("3. 扣分上限")]
        [DisplayName("分數不超過完成度")]
        [Description("完成度 = 標準模型的構件中，學生有畫的比例（比對範圍排除的不算）。" +
                     "開啟時分數最多到「完成度 × 滿分」，例如少畫一半構件最多 50 分；" +
                     "避免設了扣分上限後，沒畫完的作業也拿到高分。預設開啟。")]
        public bool CompletenessCap { get; set; } = true;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("建築")]
        [Description("牆、樓板、門窗、樓梯、欄杆等的扣分倍數，1 = 不加權")]
        public double WeightArchitecture { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("結構")]
        [Description("結構柱、梁等的扣分倍數，例如結構比較重要可設 1.5")]
        public double WeightStructure { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("基礎結構")]
        public double WeightFoundation { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("機械")]
        public double WeightMechanical { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("電氣")]
        public double WeightElectrical { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("配管")]
        [Description("衛浴設備等配管類的扣分倍數")]
        public double WeightPlumbing { get; set; } = 1;

        [Category("4. 類別加權（扣分 × 倍數）")]
        [DisplayName("其他")]
        [Description("不屬於上面分組的構件")]
        public double WeightOther { get; set; } = 1;

        [Category("5. 等第門檻")]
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
            if (new[] { MissingPoints, ExtraPoints, AttrPoints, RotationPoints, PositionPoints, MinorPoints, MinorThreshold,
                        MissingCap, WrongCap, MinorCap }.Any(v => v < 0))
                return "扣分、上限不能是負數。";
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

        // 這一種錯誤最多扣幾分（0 = 不設上限）
        public double CapOf(ErrorType t) => t == ErrorType.Missing ? MissingCap : WrongCap;

        // 些微錯誤：位置偏移或尺寸錯誤，差距（四捨五入到 mm）不超過「些微錯誤範圍」；
        // 類型、材質、旋轉等沒有差距可量的錯誤，引擎給的 Magnitude 是 NaN，不算些微
        public bool IsMinor(CompareError e) =>
            e != null && MinorThreshold > 0 &&
            (e.Type == ErrorType.WrongPosition || e.Type == ErrorType.WrongAttr) &&
            !double.IsNaN(e.Magnitude) && Math.Round(e.Magnitude) <= MinorThreshold;

        // 單一錯誤扣幾分（未套用上限）
        public double DeductionOf(CompareError e) =>
            e == null ? 0 : (IsMinor(e) ? MinorPoints : PointsOf(e.Type)) * WeightOf(e.Group);

        public string MinorName => "些微錯誤（差距 ≤ " + ScoreResult.FormatScore(MinorThreshold) + " mm）";

        // standardCount：標準模型中要比對的構件數（完成度用；0 = 不算完成度）
        public ScoreResult Score(IList<CompareError> errors, int standardCount = 0)
        {
            var result = new ScoreResult { UseLetter = Mode == ScoreMode.等第制 };
            errors = errors ?? new List<CompareError>();

            foreach (ErrorType t in new[] { ErrorType.Missing, ErrorType.Extra, ErrorType.WrongAttr, ErrorType.WrongRotation, ErrorType.WrongPosition })
            {
                var list = errors.Where(e => e.Type == t && !IsMinor(e)).ToList();
                double deduction = list.Sum(e => DeductionOf(e));
                if (CapOf(t) > 0) deduction = Math.Min(deduction, CapOf(t));
                result.Lines.Add(new ScoreLine
                {
                    Type = t,
                    TypeName = ExcelExporter.TypeName(t),
                    Count = list.Count,
                    PointsEach = PointsOf(t),
                    Deduction = Math.Round(deduction, 2)
                });
            }

            var minor = errors.Where(IsMinor).ToList();
            double minorDeduction = minor.Sum(e => DeductionOf(e));
            if (MinorCap > 0) minorDeduction = Math.Min(minorDeduction, MinorCap);
            result.Lines.Add(new ScoreLine
            {
                Type = ErrorType.WrongPosition,
                Minor = true,
                TypeName = MinorName,
                Count = minor.Count,
                PointsEach = MinorPoints,
                Deduction = Math.Round(minorDeduction, 2)
            });

            result.TotalDeduction = Math.Round(result.Lines.Sum(l => l.Deduction), 2);
            double score = Math.Max(MinScore, FullScore - result.TotalDeduction);

            // 完成度：缺少的構件（含合併在同一個錯誤裡的）占標準模型的比例
            if (standardCount > 0)
            {
                int missing = errors.Where(e => e.Type == ErrorType.Missing).Sum(e => 1 + (e.Related?.Count ?? 0));
                result.Completeness = Math.Max(0, standardCount - missing) * 100.0 / standardCount;
                double cap = FullScore * result.Completeness / 100;
                if (CompletenessCap && score > cap)
                {
                    score = Math.Max(MinScore, cap);
                    result.LimitedByCompleteness = true;
                }
            }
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
            rows.Add(new object[] { "些微錯誤（每個）", MinorThreshold > 0
                ? ScoreResult.FormatScore(MinorPoints) + "（位置偏移或尺寸差距 ≤ " + ScoreResult.FormatScore(MinorThreshold) + " mm）"
                : "不區分" });
            rows.Add(new object[] { "缺少構件最多扣", MissingCap > 0 ? (object)MissingCap : "不設上限" });
            rows.Add(new object[] { "做錯最多扣（每一種）", WrongCap > 0 ? (object)WrongCap : "不設上限" });
            rows.Add(new object[] { "些微錯誤最多扣", MinorCap > 0 ? (object)MinorCap : "不設上限" });
            rows.Add(new object[] { "分數不超過完成度", CompletenessCap ? "是（分數最多到完成度 × 滿分）" : "否" });
            rows.Add(new object[] { "類別加權", "建築 ×" + WeightArchitecture + "、結構 ×" + WeightStructure + "、基礎結構 ×" + WeightFoundation +
                                                  "、機械 ×" + WeightMechanical + "、電氣 ×" + WeightElectrical + "、配管 ×" + WeightPlumbing + "、其他 ×" + WeightOther });
            rows.Add(new object[] { "等第門檻（100 分制）", LetterThresholds });
            rows.Add(new object[] { "計算方式", "錯誤分三級：缺少（完全沒做）＞ 做錯（多餘、屬性、旋轉、偏移）＞ 些微錯誤（差距很小），扣分和上限依序遞減。" +
                                               "分數 = 滿分 − Σ（每個錯誤的扣分 × 類別加權），每一種錯誤最多扣到各自的上限，不低於最低分；" +
                                               "分數不超過完成度時，分數最多到「完成度 × 滿分」（完成度 = 標準模型的構件中有畫的比例）；" +
                                               "等第依「分數 ÷ 滿分 × 100」對照門檻" });
            return rows;
        }
    }
}
