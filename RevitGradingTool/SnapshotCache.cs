using Newtonsoft.Json;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RevitGradingTool
{
    // 快照快取：學生 .rvt 轉好的快照存成 json，下次匯入時檔案沒變就直接讀 json，不用再開 Revit 檔。
    // 判斷「檔案沒變」：路徑、檔案大小、修改時間都相同，而且是同一版解析程式產生的。
    // 以前用「每次編譯的版本編號」判斷，只要重新建置一次，所有學生檔都要重新開檔轉換（80 份要很久、Revit 也容易吃光記憶體），
    // 現在改成手動的解析版本：只有 Class1.cs 的解析內容改了才需要改 ParserVersion，其他程式（比對、評分、介面）改了不影響快取。
    public static class SnapshotCache
    {
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RevitGradingTool", "SnapshotCache");

        // ★ 改了 Class1.cs 讀取構件的方式（記錄的欄位、位置算法…）時要改這個字串，舊快取才會作廢
        public const string ParserVersion = "2026-12-12 外觀大小、樓板外框、外框中心";

        private class Entry
        {
            public string RvtPath { get; set; }
            public long Size { get; set; }
            public long LastWriteTicks { get; set; }
            public string ParserVersion { get; set; }
            public ModelSnapshot Snapshot { get; set; }
        }

        public static ModelSnapshot TryLoad(string rvtPath)
        {
            try
            {
                string cacheFile = CacheFileOf(rvtPath);
                if (!File.Exists(cacheFile)) return null;

                var entry = JsonConvert.DeserializeObject<Entry>(File.ReadAllText(cacheFile, Encoding.UTF8));
                var info = new FileInfo(rvtPath);
                if (entry?.Snapshot == null ||
                    entry.ParserVersion != ParserVersion ||
                    entry.Size != info.Length ||
                    entry.LastWriteTicks != info.LastWriteTimeUtc.Ticks)
                    return null;

                return entry.Snapshot;
            }
            catch
            {
                return null;   // 快取壞掉就當作沒有，重新開檔轉換
            }
        }

        public static void Save(string rvtPath, ModelSnapshot snapshot)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                var info = new FileInfo(rvtPath);
                var entry = new Entry
                {
                    RvtPath = Path.GetFullPath(rvtPath),
                    Size = info.Length,
                    LastWriteTicks = info.LastWriteTimeUtc.Ticks,
                    ParserVersion = ParserVersion,
                    Snapshot = snapshot
                };
                File.WriteAllText(CacheFileOf(rvtPath), JsonConvert.SerializeObject(entry), Encoding.UTF8);
            }
            catch
            {
                // 寫不進快取不影響評分，下次重新轉換即可
            }
        }

#if REVIT2026
        private const string RevitTag = "|Revit2026";
#else
        private const string RevitTag = "";
#endif

        private static string CacheFileOf(string rvtPath)
        {
            // Revit 2026 開 2024 的檔案會先升級，讀出來的快照可能和 2024 不同：兩個版本各存各的快取
            // （2024 的 key 不變，已經存好的快取繼續有效）
            string key = Path.GetFullPath(rvtPath).ToLowerInvariant() + RevitTag;
            using (var sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                var sb = new StringBuilder();
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return Path.Combine(CacheDir, sb + ".json");
            }
        }
    }
}
