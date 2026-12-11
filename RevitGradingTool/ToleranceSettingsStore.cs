using Newtonsoft.Json;
using System.IO;
using System.Text;

namespace RevitGradingTool
{
    // 容差設定存檔：「文件\BIM批改系統\容差設定.json」。
    // 助教改過的設定下次開啟面板會沿用；檔案壞掉或格式不對時改用預設值。
    public static class ToleranceSettingsStore
    {
        public static string FilePath => Path.Combine(ImportTiming.LogFolder, "容差設定.json");

        public static ToleranceSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var t = JsonConvert.DeserializeObject<ToleranceSettings>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (t != null && t.Validate() == null) return t;
                }
            }
            catch
            {
                // 讀不到就用預設值
            }
            return new ToleranceSettings();
        }

        // 回傳存檔路徑；失敗回傳 null
        public static string Save(ToleranceSettings settings)
        {
            try
            {
                Directory.CreateDirectory(ImportTiming.LogFolder);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(settings, Formatting.Indented), new UTF8Encoding(true));
                return FilePath;
            }
            catch
            {
                return null;
            }
        }
    }
}
