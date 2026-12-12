using Newtonsoft.Json;
using System.IO;
using System.Text;

namespace RevitGradingTool
{
    // 比對範圍存檔：「文件\BIM批改系統\比對範圍\<標準模型檔名>.json」，每個標準模型（每個階段）各一份。
    // 下次選同一個標準模型時自動沿用；沒有設定或檔案壞掉時全部比對。
    public static class ComparisonScopeStore
    {
        public static string Folder => Path.Combine(ImportTiming.LogFolder, "比對範圍");

        public static string PathOf(string standardFileName)
        {
            string name = Path.GetFileNameWithoutExtension(standardFileName ?? "");
            if (string.IsNullOrWhiteSpace(name)) name = "未命名";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return Path.Combine(Folder, name + ".json");
        }

        public static ComparisonScope Load(string standardFileName)
        {
            try
            {
                string p = PathOf(standardFileName);
                if (File.Exists(p))
                {
                    var s = JsonConvert.DeserializeObject<ComparisonScope>(File.ReadAllText(p, Encoding.UTF8));
                    if (s != null) return s.Clone();
                }
            }
            catch
            {
                // 讀不到就全部比對
            }
            return new ComparisonScope();
        }

        // 回傳存檔路徑；失敗回傳 null
        public static string Save(string standardFileName, ComparisonScope scope)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string p = PathOf(standardFileName);
                File.WriteAllText(p, JsonConvert.SerializeObject(scope, Formatting.Indented), new UTF8Encoding(true));
                return p;
            }
            catch
            {
                return null;
            }
        }
    }
}
