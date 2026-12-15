using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Collections.Generic;
using System.Windows.Forms;
using TaskDialog = Autodesk.Revit.UI.TaskDialog; // .NET 8 的 Windows Forms 也有 TaskDialog，指定用 Revit 的

namespace RevitGradingTool
{
    [Transaction(TransactionMode.Manual)]
    public class TaPanelCommand : IExternalCommand
    {
        // 目前開著的面板：Ribbon 按鈕重複按時不要再開第二個
        private static TaPanel _openPanel;

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            // 面板已經開著：帶到最前面就好
            if (_openPanel != null && !_openPanel.IsDisposed)
            {
                if (_openPanel.WindowState == FormWindowState.Minimized)
                    _openPanel.WindowState = FormWindowState.Normal;
                _openPanel.Activate();
                return Result.Succeeded;
            }

            UIApplication uiApp = commandData.Application;

            var highlightEvent = new HighlightEvent();
            var exEvent = ExternalEvent.Create(highlightEvent);
            highlightEvent.Self = exEvent;   // 先開模型、並排後再自動放大到錯誤時要用

            var panel = new TaPanel();
            _openPanel = panel;
            panel.FormClosed += (s, e) => { if (_openPanel == panel) _openPanel = null; };

            // 自動匯入：選標準模型 .rvt + 學生模型（可複選）後，開檔轉快照並比對
            var importEvent = new AutoImportEvent { Panel = panel };
            var importExEvent = ExternalEvent.Create(importEvent);
            panel.ImportRequested += (standardPath, studentFiles) =>
            {
                importEvent.StandardRvtPath = standardPath;
                importEvent.StudentRvtPaths = studentFiles;

                importExEvent.Raise();
            };

            // 標色功能
            panel.HighlightRequested += (s, student) =>
            {
                highlightEvent.Mode = HighlightMode.Highlight;
                highlightEvent.Errors = student.Errors;
                highlightEvent.Standard = panel.StandardSnapshot;
                highlightEvent.StudentRvtPath = student.RvtPath;
                highlightEvent.UIApp = uiApp;
                exEvent.Raise();
            };

            // 清除標色
            panel.ClearRequested += (s, e) =>
            {
                highlightEvent.Mode = HighlightMode.Highlight;
                highlightEvent.Errors = new List<CompareError>();
                highlightEvent.Standard = panel.StandardSnapshot;
                highlightEvent.StudentRvtPath = null;
                highlightEvent.UIApp = uiApp;
                exEvent.Raise();
            };

            // 放大到某個錯誤（顯示目前錯誤 / 下一個錯誤）
            panel.FocusRequested += (student, index) =>
            {
                highlightEvent.Mode = HighlightMode.Focus;
                highlightEvent.FocusIndex = index;
                highlightEvent.Errors = student.Errors;
                highlightEvent.Standard = panel.StandardSnapshot;
                highlightEvent.StudentRvtPath = student.RvtPath;
                highlightEvent.UIApp = uiApp;
                exEvent.Raise();
            };

            // Excel 匯出
            panel.ExportRequested += (s, e) =>
            {
                // 匯出全部樓層、全部類別的結果（不受面板篩選影響）
                var results = panel.BuildExportResults();
                if (results.Count == 0)
                {
                    TaskDialog.Show("\u532f\u51fa Excel \u5831\u544a", "\u8acb\u5148\u9078\u64c7\u6a19\u6e96\u6a21\u578b\u8207\u5b78\u751f\u6a21\u578b\uff0c\u6bd4\u5c0d\u5b8c\u6210\u5f8c\u518d\u532f\u51fa\u3002");
                    return;
                }

                var dlg = new SaveFileDialog
                {
                    Title = "\u532f\u51fa Excel \u5831\u544a",
                    Filter = "Excel \u6d3b\u9801\u7c3f|*.xlsx",
                    FileName = "BIM\u4f5c\u696d\u6279\u6539\u5831\u544a.xlsx"
                };
                if (dlg.ShowDialog() != DialogResult.OK) return;

                try
                {
                    var summary = new ExcelExporter().Export(results, dlg.FileName, panel.StandardFileName,
                        panel.RunPlagiarismCheck(), panel.LastImportTiming, panel.Scheme, panel.SelectedFloor);
                    TaskDialog.Show("\u532f\u51fa\u5b8c\u6210",
                        $"\u5168\u73ed\u7e3d\u89bd\uff1a\n{summary.OverviewPath}\n\n" +
                        $"\u6bcf\u4f4d\u5b78\u751f\u7684\u5831\u544a\uff08{summary.StudentFileCount} \u4efd\uff09\uff1a\n{summary.StudentFolder}");
                }
                catch (System.Exception ex)
                {
                    TaskDialog.Show("\u532f\u51fa\u5931\u6557", "\u7121\u6cd5\u5beb\u5165 Excel \u6a94\uff08\u6a94\u6848\u53ef\u80fd\u6b63\u5728 Excel \u4e2d\u958b\u555f\uff09\uff1a\n" + ex.Message);
                }
            };

            // 並排檢視：只開啟學生模型左右並排，不標色
            panel.SideBySideRequested += (s, student) =>
            {
                highlightEvent.Mode = HighlightMode.SideBySide;
                highlightEvent.Errors = student.Errors;
                highlightEvent.Standard = panel.StandardSnapshot;
                highlightEvent.StudentRvtPath = student.RvtPath;
                highlightEvent.UIApp = uiApp;
                exEvent.Raise();
            };

            // 關閉面板：清除標色與標記、關閉學生模型（不跳訊息）
            panel.ClosingCleanupRequested += (s, e) =>
            {
                highlightEvent.Mode = HighlightMode.ClearSilently;
                highlightEvent.UIApp = uiApp;
                exEvent.Raise();
            };

            panel.Show();
            return Result.Succeeded;
        }
    }
}