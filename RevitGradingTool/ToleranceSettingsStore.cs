using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitGradingTool
{
    // 容差設定存檔：「文件\BIM批改系統\容差設定.json」。
    // 助教改過的設定下次開啟面板會沿用；檔案壞掉或格式不對時改用預設值。
    // 一組取了名字的容差（常用設定）
    public class TolerancePreset
    {
        public string Name { get; set; }
        public ToleranceSettings Settings { get; set; }
    }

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

        // ---- 常用設定：內建「系統建議」「嚴格（0 mm）」，加上助教自己取名存的（「容差常用設定.json」）
        public const string SystemPresetName = "系統建議";
        public const string StrictPresetName = "嚴格（0 mm）";
        public static string PresetPath => Path.Combine(ImportTiming.LogFolder, "容差常用設定.json");

        public static List<TolerancePreset> BuiltInPresets() => new List<TolerancePreset>
        {
            new TolerancePreset { Name = SystemPresetName, Settings = new ToleranceSettings() },
            new TolerancePreset { Name = StrictPresetName, Settings = ToleranceSettings.Strict() }
        };

        public static List<TolerancePreset> LoadPresets()
        {
            try
            {
                if (File.Exists(PresetPath))
                {
                    var list = JsonConvert.DeserializeObject<List<TolerancePreset>>(File.ReadAllText(PresetPath, Encoding.UTF8));
                    if (list != null)
                        return list.Where(p => p != null && !string.IsNullOrWhiteSpace(p.Name) &&
                                               p.Settings != null && p.Settings.Validate() == null).ToList();
                }
            }
            catch
            {
                // 讀不到就當作沒有
            }
            return new List<TolerancePreset>();
        }

        public static bool SavePresets(List<TolerancePreset> presets)
        {
            try
            {
                Directory.CreateDirectory(ImportTiming.LogFolder);
                File.WriteAllText(PresetPath, JsonConvert.SerializeObject(presets, Formatting.Indented), new UTF8Encoding(true));
                return true;
            }
            catch
            {
                return false;
            }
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
