using Newtonsoft.Json;
using System.IO;
using System.Text;

namespace RevitGradingTool
{
    // 評分標準存檔：「文件\BIM批改系統\評分標準.json」。
    // 助教改過的設定下次開啟面板會沿用；檔案壞掉或格式不對時改用預設值。
    public static class GradingSchemeStore
    {
        public static string FilePath => Path.Combine(ImportTiming.LogFolder, "評分標準.json");

        public static GradingScheme Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var scheme = JsonConvert.DeserializeObject<GradingScheme>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (scheme != null && scheme.Validate() == null) return scheme;
                }
            }
            catch
            {
                // 讀不到就用預設值
            }
            return new GradingScheme();
        }

        // 回傳存檔路徑；失敗回傳 null
        public static string Save(GradingScheme scheme)
        {
            try
            {
                Directory.CreateDirectory(ImportTiming.LogFolder);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(scheme, Formatting.Indented), new UTF8Encoding(true));
                return FilePath;
            }
            catch
            {
                return null;
            }
        }
    }
}
