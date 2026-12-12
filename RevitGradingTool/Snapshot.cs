using System.Collections.Generic;

namespace RevitGradingTool
{
    // 模型快照：從 .rvt 讀出的構件資料，比對時只用這些資料（不需要 Revit）。
    // 獨立成一個檔案、不引用 Revit API，測試程式可以直接編譯它。
    public class ElementSnapshot
    {
        public long Id { get; set; }
        public string UniqueId { get; set; }      // Revit 構件建立時就固定的身分證，抄襲檢查用（舊快照沒有）
        public string Category { get; set; }      // 類別名稱（依 Revit 介面語言，例如「衛工裝置」）
        public string CategoryKey { get; set; }   // 類別代碼（例如 OST_PlumbingFixtures），不受介面語言影響，用來分組
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public string FamilyName { get; set; }    // 族群名稱（例如「馬桶」）；牆、樓板等系統族群為空
        public string FamilyType { get; set; }    // 類型名稱
        public string Material { get; set; }
        // 材質屬性「類別|R,G,B|透明度|密度」，多個材質用「; 」分隔（改名不會改變這些屬性）：
        // 材質名稱不同但屬性相同 → 視為同一種材質（學生只是把材質改名）
        public string MaterialSig { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Depth { get; set; }
        public double Rotation { get; set; }
        public bool IsLinear { get; set; }        // 線型構件（牆、梁、管線…）：畫的方向相反不算錯，旋轉角只比到 180°
        public string Level { get; set; }         // 構件所在樓層
        public long HostId { get; set; }
        // 線型構件（牆、梁、管線）的兩個端點（mm）：判斷「只是長度變了」或「端點接在哪根柱上」用
        public double StartX { get; set; }
        public double StartY { get; set; }
        public double StartZ { get; set; }
        public double EndX { get; set; }
        public double EndY { get; set; }
        public double EndZ { get; set; }
        // 外框（mm，目前只記錄欄杆扶手）：判斷同一座樓梯少掉的扶手是不是連在一起的
        public double BoxMinX { get; set; }
        public double BoxMinY { get; set; }
        public double BoxMinZ { get; set; }
        public double BoxMaxX { get; set; }
        public double BoxMaxY { get; set; }
        public double BoxMaxZ { get; set; }          // 依附的主體元件 Id（門窗→牆、樓梯扶手→樓梯）；0 = 沒有依附

        // 需要比對的參數（例如樓梯的級高、級深、階數；牆高；門的翻轉）
        public Dictionary<string, double> Nums { get; set; } = new Dictionary<string, double>();   // 數值（mm 或個數）
        public Dictionary<string, string> Texts { get; set; } = new Dictionary<string, string>();  // 文字（樓層名稱、是/否）
    }

    // 內建族群（手畫的造型牆、造型版…）沒有尺寸參數，改記外框長寬高和實體體積（存在 ElementSnapshot.Nums），
    // 比對時才分得出「形狀畫錯」和「整個放錯位置」
    public static class ShapeKeys
    {
        public const string Length = "外框長";   // X 方向（mm）
        public const string Width = "外框寬";    // Y 方向（mm）
        public const string Height = "外框高";   // Z 方向（mm）
        public const string Volume = "體積";     // 實體體積（m³）

        public static bool IsShapeKey(string key) =>
            key == Length || key == Width || key == Height || key == Volume;
    }

    // 樓層（名稱、高程 mm）：比對時判斷學生是不是把某一層的高程畫錯（舊快照沒有）
    public class LevelSnapshot
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public double Elevation { get; set; }
    }

    public class ModelSnapshot
    {
        public string ModelName { get; set; }
        public List<ElementSnapshot> Elements { get; set; } = new List<ElementSnapshot>();
        public List<LevelSnapshot> Levels { get; set; } = new List<LevelSnapshot>();
    }
}