using Autodesk.Revit.UI;
using System.Reflection;

namespace RevitGradingTool
{
    // Revit 啟動時載入：在功能區（Ribbon）建立「BIM 批改」分頁和按鈕，
    // 助教不用再透過 Add-In Manager 選 DLL、選指令。
    // 對應的 RevitGradingTool.addin 要放在 C:\ProgramData\Autodesk\Revit\Addins\2024\
    public class App : IExternalApplication
    {
        private const string TabName = "BIM 批改";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                application.CreateRibbonTab(TabName);
            }
            catch (System.Exception)
            {
                // 分頁已經存在（例如同時載入了兩份 .addin），直接沿用
            }

            RibbonPanel panel = application.CreateRibbonPanel(TabName, "作業批改");
            string dll = Assembly.GetExecutingAssembly().Location;

            var openPanel = new PushButtonData(
                "RevitGradingTool.OpenPanel",
                "開啟\n批改面板",
                dll,
                typeof(TaPanelCommand).FullName)
            {
                ToolTip = "開啟 BIM 作業批改面板：選擇標準模型與學生模型，自動比對並在模型上標出錯誤",
                LongDescription = "1. 選擇標準模型（.rvt）\n2. 選擇學生模型（可複選）\n3. 點選學生查看錯誤、標色、匯出 Excel 報告"
            };
            panel.AddItem(openPanel);

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            return Result.Succeeded;
        }
    }
}
