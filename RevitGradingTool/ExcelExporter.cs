using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevitGradingTool
{
    // 匯出結果：全班總覽檔、每位學生報告所在的資料夾
    public class ExportSummary
    {
        public string OverviewPath;
        public string StudentFolder;
        public int StudentFileCount;
    }

    // 匯出 Excel（.xlsx）批改報告：
    //   1. 全班總覽（助教用）：說明、每位學生的錯誤統計、全部錯誤清單
    //   2. 每位學生一份（發給學生）：錯誤清單（含吐槽與正式說明、位置、元件 ID）＋摘要
    public class ExcelExporter
    {
        public ExportSummary Export(List<StudentResult> students, string overviewPath, string standardName = null,
                                    PlagiarismReport plagiarism = null, ImportTiming timing = null,
                                    GradingScheme scheme = null, string floorScope = null)
        {
            if (students == null) students = new List<StudentResult>();
            if (scheme == null) scheme = new GradingScheme();
            if (!overviewPath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                overviewPath = Path.ChangeExtension(overviewPath, ".xlsx");

            string dir = Path.GetDirectoryName(Path.GetFullPath(overviewPath));
            string studentFolder = Path.Combine(dir, Path.GetFileNameWithoutExtension(overviewPath) + "_各學生報告");
            Directory.CreateDirectory(studentFolder);

            // ---- 全班總覽 ----
            var info = new XlsxSheet("說明") { HasHeader = false, ColumnWidths = new double[] { 16, 70 } };
            info.AddRow("BIM 作業批改報告", "");
            info.AddRow("匯出時間", DateTime.Now.ToString("yyyy/MM/dd HH:mm"));
            info.AddRow("標準模型", standardName ?? "");
            info.AddRow("學生人數", students.Count);
            info.AddRow("比對範圍", string.IsNullOrEmpty(floorScope) || floorScope == ComparisonEngine.ALL_FLOORS
                ? "全部樓層、全部類別"
                : "樓層：" + floorScope + "（只比對、只評分這些樓層；完成度也只算這些樓層的構件）");
            info.AddRow("容差設定", ComparisonEngine.Tolerances.Describe());
            info.AddRow("比對範圍設定", ComparisonEngine.Scope == null ? "全部比對（沒有排除任何構件）" : ComparisonEngine.Scope.Describe());
            info.AddRow("個人報告", studentFolder);
            info.AddRow("", "");
            info.AddRow("錯誤類型", "說明");
            info.AddRow("缺少構件", "標準模型有、學生模型找不到");
            info.AddRow("多餘構件", "學生模型有、標準模型沒有");
            info.AddRow("屬性錯誤", "位置對了，但類型、尺寸、材質、高度、翻轉等設定不同");
            info.AddRow("旋轉錯誤", "位置對了，但方向不同");
            info.AddRow("位置偏移", "同一個構件放錯位置或高度");
            info.AddRow("些微錯誤", scheme.MinorThreshold > 0
                ? "位置偏移或尺寸只差一點（超過容差、但差距 ≤ " + ScoreResult.FormatScore(scheme.MinorThreshold) + " mm），" +
                  "錯誤類型後面標「（些微）」，扣分比做錯輕；扣分輕重：缺少（沒做）＞ 做錯 ＞ 些微錯誤"
                : "不區分（評分標準的「些微錯誤範圍」設為 0）");
            info.AddRow("樓層", "樓層高程畫錯：每層算 1 個屬性錯誤，那一層和上下相連的構件換算回正確高度後再比對；" +
                              "樓層名稱打錯：只提醒、不扣分，構件對應到標準的樓層比對");
            info.AddRow("", "");
            info.AddRow("全班錯誤統計", "每個構件類別各種錯誤的數量、有幾個人錯；下方另列各樓層。給老師上課回饋：哪一類構件最多人畫錯");
            info.AddRow("最多人錯的構件", "同一個標準構件、同一種錯誤有幾個人錯（多餘構件依類型與位置分組），由多到少列出前 " + TopMistakeCount + " 名");
            info.AddRow("", "");
            info.AddRow("抄襲檢查：相同構件", "比對 Revit 構件的 UniqueId（建立時就固定的身分證）。各自從頭建模的人幾乎不會相同，" +
                                     "拿別人的檔案修改時，沒被刪掉的構件都會一樣。" +
                                     "相似度 = 共用構件數 ÷ 構件比較少的那一份；30% 以上可疑、60% 以上高度可疑。");
            info.AddRow("抄襲檢查：共同錯誤", "比對兩人犯的錯是否一模一樣（同一個構件、同樣的錯法）。複製貼上到新專案會換掉 UniqueId，但錯誤不會變。" +
                                     "同一種錯法只算 1 種，超過兩成學生都犯的錯不算；至少 3 種相同、佔錯誤較少那一位的 50% 以上可疑、80% 以上高度可疑。");
            info.AddRow("抄襲提醒", "只是線索，請打開兩份模型確認後再判斷。");

            var summary = new XlsxSheet("全班總覽")
            {
                ColumnWidths = new double[] { 28, 8, 8, 8, 8, 10, 10, 10, 10, 10, 10, 12, 36, 50, 40, 40, 40 },
            };
            summary.WrapColumns.Add(12);
            summary.WrapColumns.Add(13);
            summary.WrapColumns.Add(15);
            summary.WrapColumns.Add(16);
            summary.AddRow("學生", "分數", "等第", "扣分", "完成度", "錯誤總數", "缺少構件", "多餘構件", "屬性錯誤", "旋轉錯誤", "位置偏移",
                           "其中些微錯誤", "總評", "主要問題（前 3 項）", "個人報告檔名", "抄襲疑慮", "提醒（不扣分）");

            var allErrors = new XlsxSheet("全部錯誤")
            {
                ColumnWidths = new double[] { 28, 6, 10, 10, 12, 10, 8, 36, 60, 10, 10, 10, 12, 12 },
            };
            allErrors.WrapColumns.Add(7);
            allErrors.WrapColumns.Add(8);
            allErrors.AddRow("學生", "編號", "錯誤類型", "分組", "構件類別", "樓層", "扣分", "吐槽", "說明",
                             "標準 X", "標準 Y", "標準 Z", "標準元件ID", "學生元件ID");

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int fileCount = 0;

            foreach (var s in students)
            {
                var errors = s.Errors ?? new List<CompareError>();
                string fileName = UniqueFileName(SafeFileName(s.Name) + "_批改報告.xlsx", usedNames);

                var score = scheme.Score(errors, s.StandardCount);
                var issues = IssueSummary.Build(errors, scheme);
                summary.AddRow(s.Name, score.Score, score.Letter, score.TotalDeduction,
                    s.StandardCount > 0 ? Math.Round(score.Completeness) + "%" : "", errors.Count,
                    Count(errors, ErrorType.Missing), Count(errors, ErrorType.Extra), Count(errors, ErrorType.WrongAttr),
                    Count(errors, ErrorType.WrongRotation), Count(errors, ErrorType.WrongPosition),
                    errors.Count(scheme.IsMinor), ErrorRoast.Overall(errors.Count),
                    string.Join("\n", issues.Take(3).Select(t => t.Title + " × " + t.Count)), fileName, PlagiarismNote(plagiarism, s.Name),
                    string.Join("\n", (s.Notices ?? new List<string>()).Select(NoticeText)));

                for (int i = 0; i < errors.Count; i++)
                {
                    var e = errors[i];
                    allErrors.AddRow(s.Name, i + 1, TypeName(e, scheme), e.Group, e.Category, Floor(e),
                        Math.Round(scheme.DeductionOf(e), 2), ErrorRoast.For(e), e.Detail,
                        Round(e.X), Round(e.Y), Round(e.Z), Id(e.StdElementId), Id(e.StuElementId));
                }

                XlsxWriter.Save(Path.Combine(studentFolder, fileName), StudentSheets(s, errors, standardName, scheme, score, issues));
                fileCount++;
            }

            var sheets = new List<XlsxSheet> { summary, allErrors, ClassStatsSheet(students), TopMistakesSheet(students) };
            if (plagiarism != null) sheets.Add(PlagiarismSheet(plagiarism));
            if (timing != null) sheets.Add(TimingSheet(timing));
            sheets.Add(SchemeSheet(scheme));
            sheets.Add(info);
            XlsxWriter.Save(overviewPath, sheets);

            return new ExportSummary
            {
                OverviewPath = overviewPath,
                StudentFolder = studentFolder,
                StudentFileCount = fileCount
            };
        }

        // 發給學生的報告：問題摘要（同樣的錯合成一項，先修哪幾件事）＋錯誤清單＋摘要
        private static List<XlsxSheet> StudentSheets(StudentResult s, List<CompareError> errors, string standardName,
                                                     GradingScheme scheme, ScoreResult score, List<Issue> issues)
        {
            var problems = IssueSheet(errors, scheme, score, s.StandardCount > 0, issues);

            var list = new XlsxSheet("錯誤清單")
            {
                ColumnWidths = new double[] { 6, 10, 12, 10, 38, 60, 26, 10, 10, 10, 10, 10, 10, 12, 12 },
            };
            list.WrapColumns.Add(4);
            list.WrapColumns.Add(5);
            list.WrapColumns.Add(6);
            list.AddRow("編號", "錯誤類型", "構件類別", "樓層", "吐槽", "說明", "族群／類型",
                        "標準位置 X", "標準位置 Y", "標準位置 Z",
                        "在你模型中 X", "在你模型中 Y", "在你模型中 Z",
                        "標準元件ID", "你的元件ID");

            for (int i = 0; i < errors.Count; i++)
            {
                var e = errors[i];
                string family = ((e.FamilyName ?? "") + " " + (e.FamilyType ?? "")).Trim();
                list.AddRow(i + 1, TypeName(e, scheme), e.Category, Floor(e), ErrorRoast.For(e), e.Detail, family,
                    Round(e.X), Round(e.Y), Round(e.Z),
                    Round(e.RawStudentX), Round(e.RawStudentY), Round(e.RawStudentZ),
                    Id(e.StdElementId), Id(e.StuElementId));
            }
            if (errors.Count == 0)
                list.AddRow("", "", "", "", ErrorRoast.Overall(0), "沒有發現錯誤", "");

            var sum = new XlsxSheet("摘要") { ColumnWidths = new double[] { 16, 60 } };
            sum.WrapColumns.Add(1);
            sum.AddRow("項目", "內容");
            sum.AddRow("學生", s.Name);
            sum.AddRow("標準模型", standardName ?? "");
            sum.AddRow("成績", score.Display);
            if (s.StandardCount > 0)
                sum.AddRow("完成度", Math.Round(score.Completeness) + "%（標準模型的構件中有畫的比例）" +
                                     (score.LimitedByCompleteness ? "；分數最多到完成度 × 滿分" : ""));
            foreach (var line in score.Lines)
            {
                if (line.Count == 0) continue;
                sum.AddRow("扣分：" + (line.Minor ? "些微錯誤" : line.TypeName),
                    line.Count + " 個 × " + ScoreResult.FormatScore(line.PointsEach) + " 分" +
                    "（含類別加權、上限）＝ −" + ScoreResult.FormatScore(line.Deduction) + " 分" +
                    (line.Minor ? "（位置偏移或尺寸差距 ≤ " + ScoreResult.FormatScore(scheme.MinorThreshold) + " mm）" : ""));
            }
            if (issues.Count > 0)
                sum.AddRow("要修的事", issues.Count + " 件（" + errors.Count + " 個錯誤，同樣的錯合成一件，見「問題摘要」）\n" +
                                      string.Join("\n", issues.Take(5).Select(t => t.Rank + ". " + t.Title + " × " + t.Count)));
            sum.AddRow("錯誤總數", errors.Count);
            sum.AddRow("缺少構件", Count(errors, ErrorType.Missing));
            sum.AddRow("多餘構件", Count(errors, ErrorType.Extra));
            sum.AddRow("屬性錯誤", Count(errors, ErrorType.WrongAttr));
            sum.AddRow("旋轉錯誤", Count(errors, ErrorType.WrongRotation));
            sum.AddRow("位置偏移", Count(errors, ErrorType.WrongPosition));
            sum.AddRow("其中些微錯誤", errors.Count(scheme.IsMinor));
            sum.AddRow("總評", ErrorRoast.Overall(errors.Count));
            foreach (var note in s.Notices ?? new List<string>())
                sum.AddRow("提醒（不扣分）", NoticeText(note));
            sum.AddRow("座標說明", "單位 mm；「在你模型中」是你的模型原本的座標，可用來在 Revit 裡找到該構件");

            return new List<XlsxSheet> { problems, list, sum };
        }

        // 提醒的內容（欄位名稱已經寫「提醒（不扣分）」，去掉重複的開頭）
        private static string NoticeText(string note) => (note ?? "").Replace("提醒（不扣分）：", "");

        // 全班總覽的「抄襲疑慮」欄：這位學生和誰相似
        private static string PlagiarismNote(PlagiarismReport report, string student)
        {
            if (report == null) return null;
            var parts = report.For(student).Select(p =>
                (p.WithStandard ? "與標準答案" : "與 " + (p.StudentA == student ? p.StudentB : p.StudentA)) +
                " " + p.Basis + " " + PlagiarismChecker.Percent(p.Similarity) + "（" + p.Verdict + "）");
            string text = string.Join("；", parts);
            return text.Length == 0 ? null : text;
        }

        private static XlsxSheet PlagiarismSheet(PlagiarismReport report)
        {
            var sheet = new XlsxSheet("疑似抄襲")
            {
                ColumnWidths = new double[] { 10, 10, 12, 28, 28, 10, 10, 10, 10, 80 },
            };
            sheet.WrapColumns.Add(9);
            sheet.AddRow("判定", "依據", "類型", "學生 A", "學生 B／來源", "相同數", "A 總數", "B 總數", "相似度", "共同錯誤舉例");

            if (!report.HasIds)
                sheet.AddRow("", PlagiarismChecker.BasisIds, "", "快照沒有 UniqueId 資料，請重新建置外掛後再匯入學生模型", "", null, null, null, "", "");
            if (!report.HasErrors)
                sheet.AddRow("", PlagiarismChecker.BasisErrors, "", "沒有比對結果，無法比對共同錯誤", "", null, null, null, "", "");
            if (report.Pairs.Count == 0)
            {
                sheet.AddRow("", "", "", "沒有發現疑似抄襲", "", null, null, null, "", "");
                return sheet;
            }
            foreach (var p in report.Pairs)
                sheet.AddRow(p.Verdict, p.Basis, p.WithStandard ? "與標準答案" : "同學之間", p.StudentA, p.StudentB,
                             p.Shared, p.CountA, p.CountB, PlagiarismChecker.Percent(p.Similarity),
                             p.Evidence.Count == 0 ? "" : string.Join("\n", p.Evidence.Select(ev => "・" + ev)));

            sheet.AddRow("", "", "", "", "", null, null, null, "", "");
            sheet.AddRow("說明", "", "", "相同構件：相同數 = 共用的構件數；A／B 總數 = 扣掉標準答案也有的構件後的構件數", "", null, null, null, "", "");
            sheet.AddRow("", "", "", "共同錯誤：相同數 = 一模一樣的錯誤種類數；A／B 總數 = 各自的錯誤種類數（同一種錯法算 1 種）", "", null, null, null, "", "");
            return sheet;
        }

        // 本次匯入的載入時間（量化評估用；歷次紀錄在「文件\BIM批改系統\載入時間紀錄.csv」）
        private static XlsxSheet TimingSheet(ImportTiming timing)
        {
            var sheet = new XlsxSheet("載入時間")
            {
                ColumnWidths = new double[] { 10, 34, 22, 12, 10, 10, 10, 10, 48 },
            };
            sheet.WrapColumns.Add(8);
            sheet.AddRow(ImportTiming.Header.Cast<object>().ToArray());
            foreach (var row in timing.Rows())
                sheet.AddRow(row);
            return sheet;
        }

        // 問題摘要：同樣的錯合成一項，依「缺少 → 做錯 → 些微」和處數排序，前 5 項標「先修」
        private static XlsxSheet IssueSheet(List<CompareError> errors, GradingScheme scheme, ScoreResult score,
                                            bool hasCompleteness, List<Issue> issues)
        {
            var sheet = new XlsxSheet("問題摘要") { ColumnWidths = new double[] { 6, 10, 12, 30, 6, 22, 70, 30 } };
            sheet.WrapColumns.Add(3);
            sheet.WrapColumns.Add(5);
            sheet.WrapColumns.Add(6);
            sheet.WrapColumns.Add(7);
            sheet.AddRow("順序", "優先", "類型", "問題", "幾處", "樓層", "怎麼改", "對應「錯誤清單」編號");
            foreach (var t in issues)
                sheet.AddRow(t.Rank, t.Priority, t.TierName, t.Title, t.Count, t.Floors, t.Hint, t.NumberText());
            sheet.AddRow("", "", "", "", "", "", "", "");
            if (errors.Count == 0)
            {
                sheet.AddRow("", "", "", "沒有發現錯誤", "", "", "", "");
                return sheet;
            }
            string done = hasCompleteness ? "標準模型的構件你畫了 " + Math.Round(score.Completeness) + "%。" : "";
            sheet.AddRow("", "說明", "", done + "共 " + errors.Count + " 個錯誤，同樣的錯合成 " + issues.Count + " 件事，" +
                                         "依影響大小排序（缺少扣得最重、做錯其次、些微錯誤最輕，處數越多越前面）；先修標「先修」的幾件。" +
                                         "每一處的位置、元件 ID 在「錯誤清單」，用最後一欄的編號對照。", "", "", "", "");
            return sheet;
        }

        // 這次使用的評分標準（給助教核對，也能附在報告裡讓學生知道怎麼扣分）
        private static XlsxSheet SchemeSheet(GradingScheme scheme)
        {
            var sheet = new XlsxSheet("評分標準") { ColumnWidths = new double[] { 24, 80 } };
            sheet.WrapColumns.Add(1);
            sheet.AddRow("項目", "設定");
            foreach (var row in scheme.DescribeRows())
                sheet.AddRow(row);
            return sheet;
        }

        // 錯誤類型；些微錯誤後面標「（些微）」，學生看得出為什麼扣得比較少
        public static string TypeName(CompareError e, GradingScheme scheme) =>
            TypeName(e.Type) + (scheme != null && scheme.IsMinor(e) ? "（些微）" : "");

        public static string TypeName(ErrorType t)
        {
            switch (t)
            {
                case ErrorType.Missing: return "缺少構件";
                case ErrorType.Extra: return "多餘構件";
                case ErrorType.WrongRotation: return "旋轉錯誤";
                case ErrorType.WrongPosition: return "位置偏移";
                default: return "屬性錯誤";
            }
        }

        private static int Count(List<CompareError> errors, ErrorType t) => errors.Count(e => e.Type == t);

        // ---------------- 全班錯誤統計 ----------------

        private const int TopMistakeCount = 30;

        private class StatRow
        {
            public string Group;
            public int[] Counts = new int[5];   // 依 ErrorType 順序：缺少、多餘、屬性、旋轉、位置
            public HashSet<string> Students = new HashSet<string>();
            public int Total => Counts.Sum();
        }

        private static string Pct(int count, int total) => total <= 0 ? "" : Math.Round(100.0 * count / total) + "%";

        private static void AddStatRow(XlsxSheet sheet, string group, string name, StatRow r, int studentCount)
        {
            sheet.AddRow(group, name, r.Counts[0], r.Counts[1], r.Counts[2], r.Counts[3], r.Counts[4], r.Total,
                         r.Students.Count, Pct(r.Students.Count, studentCount));
        }

        // 每個構件類別各種錯誤幾個、幾個人錯；下面再列各樓層（給老師上課回饋：哪一類構件、哪一層最多人畫錯）
        private static XlsxSheet ClassStatsSheet(List<StudentResult> students)
        {
            int n = students.Count;
            var sheet = new XlsxSheet("全班錯誤統計")
            {
                ColumnWidths = new double[] { 12, 18, 10, 10, 10, 10, 10, 10, 10, 10 },
            };
            sheet.AddRow("分組", "構件類別", "缺少構件", "多餘構件", "屬性錯誤", "旋轉錯誤", "位置偏移", "錯誤合計", "犯錯人數", "犯錯比例");

            var byCat = new Dictionary<string, StatRow>();
            var byFloor = new Dictionary<string, StatRow>();
            var all = new StatRow();
            foreach (var s in students)
            {
                foreach (var e in s.Errors ?? new List<CompareError>())
                {
                    string cat = string.IsNullOrEmpty(e.Category) ? "（未分類）" : e.Category;
                    foreach (var pair in new[] { new { Map = byCat, Key = cat }, new { Map = byFloor, Key = Floor(e) } })
                    {
                        StatRow r;
                        if (!pair.Map.TryGetValue(pair.Key, out r)) { r = new StatRow { Group = e.Group }; pair.Map[pair.Key] = r; }
                        r.Counts[(int)e.Type]++;
                        r.Students.Add(s.Name);
                    }
                    all.Counts[(int)e.Type]++;
                    all.Students.Add(s.Name);
                }
            }

            if (all.Total == 0)
            {
                sheet.AddRow("", "全班都沒有錯誤", null, null, null, null, null, null, null, "");
                return sheet;
            }

            foreach (var kv in byCat.OrderByDescending(kv => kv.Value.Students.Count).ThenByDescending(kv => kv.Value.Total))
                AddStatRow(sheet, kv.Value.Group ?? "", kv.Key, kv.Value, n);
            AddStatRow(sheet, "全部", "", all, n);

            sheet.AddRow("", "", null, null, null, null, null, null, null, "");
            sheet.AddRow("各樓層", "樓層", "缺少構件", "多餘構件", "屬性錯誤", "旋轉錯誤", "位置偏移", "錯誤合計", "犯錯人數", "犯錯比例");
            foreach (var kv in byFloor.OrderByDescending(kv => kv.Value.Students.Count).ThenByDescending(kv => kv.Value.Total))
                AddStatRow(sheet, "", kv.Key, kv.Value, n);
            return sheet;
        }

        private class Mistake
        {
            public CompareError Sample;
            public List<string> Students = new List<string>();
        }

        // 最多人錯的構件：同一個標準構件、同一種錯誤，有幾個人錯。
        // 多餘構件沒有標準構件，改用「類別＋類型＋位置（500mm 一格）」分組
        private static XlsxSheet TopMistakesSheet(List<StudentResult> students)
        {
            int n = students.Count;
            var sheet = new XlsxSheet("最多人錯的構件")
            {
                ColumnWidths = new double[] { 6, 8, 8, 10, 12, 8, 28, 9, 9, 9, 60, 40 },
            };
            sheet.WrapColumns.Add(10);
            sheet.WrapColumns.Add(11);
            sheet.AddRow("排名", "犯錯人數", "犯錯比例", "錯誤類型", "構件類別", "樓層", "構件（族群／類型）",
                         "標準 X", "標準 Y", "標準 Z", "範例說明", "學生");

            var groups = new Dictionary<string, Mistake>();
            foreach (var s in students)
            {
                foreach (var e in s.Errors ?? new List<CompareError>())
                {
                    string key = e.StdElementId != 0
                        ? (int)e.Type + "|" + e.StdElementId
                        : (int)e.Type + "|" + (e.CategoryKey ?? e.Category) + "|" + e.FamilyType + "|" +
                          Math.Round(e.X / 500) + "," + Math.Round(e.Y / 500) + "," + Math.Round(e.Z / 500);
                    Mistake m;
                    if (!groups.TryGetValue(key, out m)) { m = new Mistake { Sample = e }; groups[key] = m; }
                    if (!m.Students.Contains(s.Name)) m.Students.Add(s.Name);
                }
            }

            if (groups.Count == 0)
            {
                sheet.AddRow(null, null, "", "", "", "", "全班都沒有錯誤", null, null, null, "", "");
                return sheet;
            }

            int rank = 0;
            foreach (var m in groups.Values.OrderByDescending(m => m.Students.Count).ThenBy(m => (int)m.Sample.Type).Take(TopMistakeCount))
            {
                var e = m.Sample;
                string family = string.IsNullOrEmpty(e.FamilyName) || e.FamilyName == e.FamilyType
                    ? (e.FamilyType ?? "") : e.FamilyName + " / " + e.FamilyType;
                string names = string.Join("、", m.Students.Take(10)) + (m.Students.Count > 10 ? " …等 " + m.Students.Count + " 人" : "");
                sheet.AddRow(++rank, m.Students.Count, Pct(m.Students.Count, n), TypeName(e.Type), e.Category, Floor(e), family,
                             Round(e.X), Round(e.Y), Round(e.Z), e.Detail, names);
            }
            return sheet;
        }

        private static string Floor(CompareError e) => string.IsNullOrEmpty(e.Level) ? "未知" : e.Level;

        private static object Id(long id) => id != 0 ? (object)id : null;

        private static double Round(double v) => Math.Round(v);

        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "學生";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }

        private static string UniqueFileName(string fileName, HashSet<string> used)
        {
            string baseName = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            string candidate = fileName;
            int n = 2;
            while (used.Contains(candidate))
                candidate = baseName + "(" + n++ + ")" + ext;
            used.Add(candidate);
            return candidate;
        }
    }
}
