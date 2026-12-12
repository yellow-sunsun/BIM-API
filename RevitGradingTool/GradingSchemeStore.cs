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
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    var scheme = JsonConvert.DeserializeObject<GradingScheme>(json);
                    // 舊版設定檔（還沒有分級扣分）：扣分還是舊的預設值（缺少 5、多餘 3、其他 2）就改用新的預設值；
                    // 助教自己改過的扣分保留，上限、些微錯誤用新的預設值
                    if (scheme != null && !json.Contains("\"MissingCap\"") &&
                        scheme.MissingPoints == 5 && scheme.ExtraPoints == 3 && scheme.AttrPoints == 2 &&
                        scheme.RotationPoints == 2 && scheme.PositionPoints == 2)
                    {
                        var d = new GradingScheme();
                        scheme.MissingPoints = d.MissingPoints;
                        scheme.ExtraPoints = d.ExtraPoints;
                        scheme.AttrPoints = d.AttrPoints;
                        scheme.RotationPoints = d.RotationPoints;
                        scheme.PositionPoints = d.PositionPoints;
                    }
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
