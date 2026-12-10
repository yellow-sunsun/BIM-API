using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitGradingTool
{
    // 一位學生模型的載入時間
    public class StudentTiming
    {
        public string Name;
        public string Source;            // 開檔轉換／快取／已開啟／失敗
        public long FileBytes;
        public int ElementCount;
        public double OpenSeconds;       // Revit 開啟檔案
        public double ParseSeconds;      // 讀出構件、轉成快照
        public double TotalSeconds;      // 這位學生從開始到關檔的總時間
        public string Error;
    }

    // 一次匯入（選標準模型＋學生模型）的載入時間，量化評估用。
    // 每次匯入都累積寫進「文件\BIM批改系統\載入時間紀錄.csv」，匯出 Excel 時也會多一頁「載入時間」。
    public class ImportTiming
    {
        public DateTime StartTime = DateTime.Now;
        public string RevitVersion;
        public string Machine = Environment.MachineName;

        public string StandardPath;
        public string StandardSource;    // 開檔／已開啟
        public long StandardBytes;
        public int StandardElementCount;
        public double StandardOpenSeconds;
        public double StandardParseSeconds;

        public List<StudentTiming> Students = new List<StudentTiming>();
        public double CompareSeconds;    // 比對全部學生
        public double ValidationSeconds; // 測試模型的自動驗證
        public double TotalSeconds;      // 整次匯入

        public static string LogFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIM批改系統");

        public static string LogPath => Path.Combine(LogFolder, "載入時間紀錄.csv");

        public string RunId => StartTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        public double StudentSeconds => Students.Sum(s => s.TotalSeconds);

        // 平均時間只算真的開檔轉換的學生（快取幾乎不花時間，混在一起會讓平均失真）
        public double StudentAverage => Average("開檔轉換");

        public double CachedAverage => Average("快取");

        private double Average(string source)
        {
            var list = Students.Where(s => s.Source == source).ToList();
            return list.Count == 0 ? 0 : list.Sum(s => s.TotalSeconds) / list.Count;
        }

        // 每個模型一列，最後一列是本次合計（Excel「載入時間」頁與 CSV 共用）
        public static readonly string[] Header =
        {
            "類型", "模型", "來源", "檔案大小(MB)", "構件數", "開檔(秒)", "解析(秒)", "小計(秒)", "備註"
        };

        public List<object[]> Rows()
        {
            var rows = new List<object[]>();
            rows.Add(new object[]
            {
                "標準模型", Path.GetFileNameWithoutExtension(StandardPath ?? ""), StandardSource, MB(StandardBytes),
                StandardElementCount, Sec(StandardOpenSeconds), Sec(StandardParseSeconds),
                Sec(StandardOpenSeconds + StandardParseSeconds), ""
            });
            foreach (var s in Students)
            {
                rows.Add(new object[]
                {
                    "學生模型", s.Name, s.Source, MB(s.FileBytes), s.ElementCount,
                    Sec(s.OpenSeconds), Sec(s.ParseSeconds), Sec(s.TotalSeconds), s.Error ?? ""
                });
            }
            rows.Add(new object[]
            {
                "本次合計", "標準 1＋學生 " + Students.Count, CountText(), "", "", "", "", Sec(TotalSeconds),
                "開檔轉換平均 " + Sec(StudentAverage).ToString("0.0", CultureInfo.InvariantCulture) + " 秒；快取平均 " +
                Sec(CachedAverage).ToString("0.0", CultureInfo.InvariantCulture) + " 秒；比對 " +
                Sec(CompareSeconds).ToString("0.0", CultureInfo.InvariantCulture) + " 秒；自動驗證 " +
                Sec(ValidationSeconds).ToString("0.0", CultureInfo.InvariantCulture) + " 秒"
            });
            return rows;
        }

        // 面板上顯示的文字
        public string ToText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("載入時間（" + StartTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) + "）");
            sb.AppendLine("標準模型：" + Path.GetFileName(StandardPath ?? "") + "（" + StandardSource + "，開檔 " +
                          F(StandardOpenSeconds) + " 秒＋解析 " + F(StandardParseSeconds) + " 秒）");
            sb.AppendLine("學生模型：" + Students.Count + " 位，共 " + F(StudentSeconds) + " 秒（" + CountText() + "）");
            sb.AppendLine("　開檔轉換平均 " + F(StudentAverage) + " 秒／位；快取平均 " + F(CachedAverage) + " 秒／位");
            sb.AppendLine("比對：" + F(CompareSeconds) + " 秒　自動驗證：" + F(ValidationSeconds) + " 秒");
            sb.AppendLine("總計：" + F(TotalSeconds) + " 秒");
            sb.AppendLine();
            sb.AppendLine("各學生：");
            foreach (var s in Students)
            {
                string detail = s.Source == "開檔轉換" || s.Source == "已開啟"
                    ? "（開檔 " + F(s.OpenSeconds) + "＋解析 " + F(s.ParseSeconds) + "）"
                    : (s.Source == "失敗" ? "（" + s.Error + "）" : "");
                sb.AppendLine("  " + s.Name + "　" + s.Source + " " + F(s.TotalSeconds) + " 秒" + detail);
            }
            sb.AppendLine();
            sb.AppendLine("「快取」是檔案沒改過、直接讀上次的轉換結果；要量第一次載入的時間，請看「開檔轉換」的學生。");
            return sb.ToString();
        }

        // 累積寫入 CSV（UTF-8 含 BOM，Excel 直接開不會亂碼）；回傳實際寫入的路徑，失敗回傳 null
        public string AppendToCsv()
        {
            try
            {
                Directory.CreateDirectory(LogFolder);
                string path = LogPath;
                try
                {
                    WriteCsv(path);
                }
                catch (IOException)
                {
                    // 紀錄檔正在 Excel 中開著：改寫到另一個檔案，不要讓匯入失敗
                    path = Path.Combine(LogFolder, "載入時間紀錄_" + RunId + ".csv");
                    WriteCsv(path);
                }
                return path;
            }
            catch
            {
                return null;
            }
        }

        private void WriteCsv(string path)
        {
            bool isNew = !File.Exists(path);
            var sb = new StringBuilder();
            if (isNew)
            {
                var head = new List<string> { "匯入時間", "執行編號", "電腦", "Revit 版本" };
                head.AddRange(Header);
                sb.AppendLine(string.Join(",", head.Select(Csv)));
            }
            foreach (var row in Rows())
            {
                var cells = new List<string>
                {
                    StartTime.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture), RunId, Machine, RevitVersion ?? ""
                };
                cells.AddRange(row.Select(v => v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture)));
                sb.AppendLine(string.Join(",", cells.Select(Csv)));
            }
            // 新檔寫 BOM，讓 Excel 認得 UTF-8；之後追加就不要再寫 BOM
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var w = new StreamWriter(fs, new UTF8Encoding(isNew)))
                w.Write(sb.ToString());
        }

        private string CountText()
        {
            int converted = Students.Count(s => s.Source == "開檔轉換");
            int cached = Students.Count(s => s.Source == "快取");
            int opened = Students.Count(s => s.Source == "已開啟");
            int failed = Students.Count(s => s.Source == "失敗");
            var parts = new List<string> { "開檔轉換 " + converted, "快取 " + cached };
            if (opened > 0) parts.Add("已開啟 " + opened);
            if (failed > 0) parts.Add("失敗 " + failed);
            return string.Join("、", parts);
        }

        private static double Sec(double s) => Math.Round(s, 1);

        private static double MB(long bytes) => Math.Round(bytes / 1048576.0, 1);

        private static string F(double s) => Math.Round(s, 1).ToString("0.0", CultureInfo.InvariantCulture);

        private static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
