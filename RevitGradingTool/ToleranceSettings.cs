using System;
using System.ComponentModel;
using System.Globalization;

namespace RevitGradingTool
{
    // 比對的容許誤差：差多少以內算「一樣」。
    // 預設值就是原本寫死在比對引擎裡的數字（改成可設定後，沒改過的結果完全不變）。
    // 助教在面板「容差設定」修改，存在「文件\BIM批改系統\容差設定.json」（ToleranceSettingsStore）。
    // 不引用 Revit API 和 Newtonsoft，離線驗證工具（tools/GradingValidator）也能直接編譯。
    public class ToleranceSettings
    {
        private const string Pos = "1. 位置容許誤差（mm）";
        private const string Par = "2. 參數容許誤差";
        private const string Rot = "3. 方向";

        [Category(Pos), DisplayName("柱、門、窗與其他構件")]
        [Description("構件位置差超過這個距離，就當成放錯位置或找不到。預設 50 mm。")]
        public double Default { get; set; } = 50;

        [Category(Pos), DisplayName("梁（結構構架）")]
        [Description("梁用中點比對，接柱時長度會稍微改變。預設 100 mm。")]
        public double Framing { get; set; } = 100;

        [Category(Pos), DisplayName("牆、樓板、屋頂、天花板、地形、坡道、欄杆扶手")]
        [Description("這些構件很長或用外框中心定位，中心容易移動。預設 500 mm。")]
        public double Large { get; set; } = 500;

        [Category(Pos), DisplayName("樓梯、豎井開口")]
        [Description("用外框中心定位，改級高或梯段寬度時中心會小幅移動。預設 300 mm。")]
        public double Stairs { get; set; } = 300;

        [Category(Pos), DisplayName("衛浴、家具、設備、一般模型、燈具、管線")]
        [Description("預設 100 mm。")]
        public double Equipment { get; set; } = 100;

        [Category(Pos), DisplayName("內建族群（造型牆等）")]
        [Description("內建族群用外框中心定位。預設 100 mm。")]
        public double InPlace { get; set; } = 100;

        [Category(Par), DisplayName("內建族群外形（mm）")]
        [Description("內建族群外框的長、寬、高差超過這個值，算外形畫錯。預設 10 mm。")]
        public double Shape { get; set; } = 10;

        [Category(Par), DisplayName("內建族群體積（%）")]
        [Description("內建族群體積差超過這個百分比（至少 0.001 m³），算外形畫錯。預設 0.5 %。")]
        public double VolumePercent { get; set; } = 0.5;

        [Category(Par), DisplayName("級高、級深（mm）")]
        [Description("樓梯的級高、級深、最大級高、最小級深。預設 2 mm。")]
        public double StairStep { get; set; } = 2;

        [Category(Par), DisplayName("寬度、厚度、偏移（mm）")]
        [Description("牆厚、梯段寬度、樓梯底部／頂部偏移等。預設 5 mm。")]
        public double WidthThickness { get; set; } = 5;

        [Category(Par), DisplayName("高度（mm）")]
        [Description("牆高、扶手高度等。預設 10 mm。")]
        public double Height { get; set; } = 10;

        [Category(Par), DisplayName("其他參數（mm）")]
        [Description("上面沒有列到的數值參數。預設 2 mm。")]
        public double Other { get; set; } = 2;

        [Category(Rot), DisplayName("旋轉角度（度）")]
        [Description("方向差超過這個角度，算旋轉錯誤。預設 1 度。")]
        public double RotationDegrees { get; set; } = 1;

        public ToleranceSettings Clone() => (ToleranceSettings)MemberwiseClone();

        // 檢查設定是否合理；沒問題回傳 null，有問題回傳給助教看的說明
        public string Validate()
        {
            var values = new[]
            {
                Tuple.Create("柱、門、窗與其他構件", Default), Tuple.Create("梁", Framing),
                Tuple.Create("牆、樓板等", Large), Tuple.Create("樓梯、豎井開口", Stairs),
                Tuple.Create("衛浴、家具、設備等", Equipment), Tuple.Create("內建族群", InPlace),
                Tuple.Create("內建族群外形", Shape), Tuple.Create("級高、級深", StairStep),
                Tuple.Create("寬度、厚度、偏移", WidthThickness), Tuple.Create("高度", Height),
                Tuple.Create("其他參數", Other)
            };
            foreach (var v in values)
            {
                if (double.IsNaN(v.Item2) || v.Item2 < 0 || v.Item2 > 100000)
                    return "「" + v.Item1 + "」要在 0～100000 mm 之間（0 = 完全一樣才算對）。";
            }
            if (double.IsNaN(VolumePercent) || VolumePercent < 0 || VolumePercent > 100)
                return "「內建族群體積」要在 0～100 % 之間。";
            if (double.IsNaN(RotationDegrees) || RotationDegrees < 0 || RotationDegrees >= 180)
                return "「旋轉角度」要在 0～180 度之間（不含 180）。";
            return null;
        }

        public bool IsDefault() => SameValues(new ToleranceSettings());

        // 數值完全相同（常用設定下拉選單用來顯示目前是哪一組）
        public bool SameValues(ToleranceSettings d) =>
            d != null && Default == d.Default && Framing == d.Framing && Large == d.Large && Stairs == d.Stairs &&
            Equipment == d.Equipment && InPlace == d.InPlace && Shape == d.Shape &&
            VolumePercent == d.VolumePercent && StairStep == d.StairStep &&
            WidthThickness == d.WidthThickness && Height == d.Height && Other == d.Other &&
            RotationDegrees == d.RotationDegrees;

        // 內建的「嚴格」：全部 0，完全一樣才算對
        public static ToleranceSettings Strict() => new ToleranceSettings
        {
            Default = 0, Framing = 0, Large = 0, Stairs = 0, Equipment = 0, InPlace = 0,
            Shape = 0, VolumePercent = 0, StairStep = 0, WidthThickness = 0, Height = 0, Other = 0, RotationDegrees = 0
        };

        // 比對時實際用的數值：0 換成 0.01（座標、單位換算的浮點誤差不算錯）
        public const double MinEffective = 0.01;
        public ToleranceSettings Effective()
        {
            Func<double, double> m = v => Math.Max(v, MinEffective);
            return new ToleranceSettings
            {
                Default = m(Default), Framing = m(Framing), Large = m(Large), Stairs = m(Stairs),
                Equipment = m(Equipment), InPlace = m(InPlace), Shape = m(Shape), VolumePercent = m(VolumePercent),
                StairStep = m(StairStep), WidthThickness = m(WidthThickness), Height = m(Height), Other = m(Other),
                RotationDegrees = m(RotationDegrees)
            };
        }

        // 一行說明（Excel 報告的「說明」頁用）
        public string Describe()
        {
            Func<double, string> f = v => v.ToString("0.##", CultureInfo.InvariantCulture);
            return (IsDefault() ? "系統建議：" : SameValues(Strict()) ? "嚴格（0 mm，完全一樣才算對）：" : "助教自訂：") +
                   "位置 柱門窗 " + f(Default) + "、梁 " + f(Framing) + "、牆板 " + f(Large) + "、樓梯 " + f(Stairs) +
                   "、設備 " + f(Equipment) + "、內建族群 " + f(InPlace) + " mm；" +
                   "外形 " + f(Shape) + " mm、體積 " + f(VolumePercent) + " %；級高級深 " + f(StairStep) +
                   "、寬度厚度偏移 " + f(WidthThickness) + "、高度 " + f(Height) + "、其他 " + f(Other) + " mm；" +
                   "旋轉 " + f(RotationDegrees) + " 度";
        }
    }
}
