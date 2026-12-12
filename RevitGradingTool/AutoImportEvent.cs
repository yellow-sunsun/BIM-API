using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevitGradingTool
{
    // 自動匯入：開啟標準模型與助教選的學生 .rvt，直接轉成快照交給面板比對
    // （面板是非強制回應視窗，開檔必須透過 ExternalEvent 在 Revit API 環境中執行）
    public class AutoImportEvent : IExternalEventHandler
    {
        public string StandardRvtPath { get; set; }
        public string[] StudentRvtPaths { get; set; }
        public TaPanel Panel { get; set; }

        public void Execute(UIApplication app)
        {
            if (Panel == null) return;
            try
            {
                RunImport(app);
            }
            catch (Exception ex)
            {
                Panel.ShowProgress("");
                TaskDialog.Show("匯入失敗", ex.Message);
            }
            finally
            {
                // 不論成功或中途失敗，都要讓按鈕恢復可按
                Panel.EnableImportButtons();
            }
        }

        private void RunImport(UIApplication app)
        {
            if (Panel == null || string.IsNullOrEmpty(StandardRvtPath) || StudentRvtPaths == null)
                return;

            // 量化評估用：記錄每個模型的開檔、解析時間
            var timing = new ImportTiming
            {
                StartTime = DateTime.Now,
                StandardPath = StandardRvtPath,
                RevitVersion = app.Application.VersionNumber
            };
            var totalSw = System.Diagnostics.Stopwatch.StartNew();
            var sw = new System.Diagnostics.Stopwatch();

            // 1. 標準模型：開啟並設為作用中文件（標色功能以作用中文件當作標準模型）
            Document stdDoc;
            try
            {
                var active = app.ActiveUIDocument?.Document;
                if (active != null && SamePath(active.PathName, StandardRvtPath))
                {
                    stdDoc = active;
                    timing.StandardSource = "已開啟";
                }
                else
                {
                    Panel.ShowProgress("開啟標準模型中…");
                    sw.Restart();
                    stdDoc = app.OpenAndActivateDocument(StandardRvtPath).Document;
                    timing.StandardOpenSeconds = sw.Elapsed.TotalSeconds;
                    timing.StandardSource = "開檔";
                }
            }
            catch (Exception ex)
            {
                Panel.ShowProgress("");
                TaskDialog.Show("錯誤", $"無法開啟標準模型：{StandardRvtPath}\n{ex.Message}");
                return;
            }

            sw.Restart();
            var standard = ExportSnapshot.ParseDocument(stdDoc);
            timing.StandardParseSeconds = sw.Elapsed.TotalSeconds;
            timing.StandardElementCount = standard.Elements.Count;
            timing.StandardBytes = FileSize(StandardRvtPath);
            Panel.SetStandard(standard, Path.GetFileName(StandardRvtPath));

            // 2. 學生模型：助教選的檔案，排除誤選到的標準模型本身
            var rvtFiles = StudentRvtPaths
                .Where(f => !SamePath(f, StandardRvtPath))
                .OrderBy(f => f)
                .ToList();

            if (rvtFiles.Count == 0)
            {
                Panel.ShowProgress("");
                TaskDialog.Show("錯誤", "沒有選擇學生模型（選到的檔案只有標準模型本身）");
                return;
            }

            var results = new List<StudentResult>();
            var failed = new List<string>();

            for (int i = 0; i < rvtFiles.Count; i++)
            {
                string path = rvtFiles[i];
                string name = Path.GetFileNameWithoutExtension(path);
                var studentSw = System.Diagnostics.Stopwatch.StartNew();
                var st = new StudentTiming { Name = name, FileBytes = FileSize(path) };
                // 已經開著的檔案（例如上次標色開的學生模型）不要幫使用者關掉
                bool wasOpen = app.Application.Documents.Cast<Document>()
                    .Any(d => SamePath(d.PathName, path));

                // 檔案沒變過就直接用上次轉好的快照，不用再開 Revit 檔
                // （開著的檔案可能有未存檔的修改，照舊從文件讀）
                if (!wasOpen)
                {
                    var cached = SnapshotCache.TryLoad(path);
                    if (cached != null)
                    {
                        Panel.ShowProgress($"讀取快取 {i + 1}/{rvtFiles.Count}：{name}", i, rvtFiles.Count);
                        results.Add(new StudentResult { Name = name, RvtPath = path, Snapshot = cached });
                        st.Source = "快取";
                        st.ElementCount = cached.Elements.Count;
                        st.TotalSeconds = studentSw.Elapsed.TotalSeconds;
                        timing.Students.Add(st);
                        continue;
                    }
                }

                Panel.ShowProgress($"轉換中 {i + 1}/{rvtFiles.Count}：{name}", i, rvtFiles.Count);

                Document doc = null;
                try
                {
                    var openOptions = new OpenOptions
                    {
                        DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets
                    };
                    st.Source = wasOpen ? "已開啟" : "開檔轉換";
                    sw.Restart();
                    doc = app.Application.OpenDocumentFile(
                        ModelPathUtils.ConvertUserVisiblePathToModelPath(path), openOptions);
                    st.OpenSeconds = sw.Elapsed.TotalSeconds;

                    sw.Restart();
                    var snapshot = ExportSnapshot.ParseDocument(doc);
                    st.ParseSeconds = sw.Elapsed.TotalSeconds;
                    st.ElementCount = snapshot.Elements.Count;
                    if (!wasOpen) SnapshotCache.Save(path, snapshot);

                    results.Add(new StudentResult
                    {
                        Name = name,
                        RvtPath = path,
                        Snapshot = snapshot
                    });
                }
                catch (Exception ex)
                {
                    failed.Add($"{name}：{ex.Message}");
                    st.Source = "失敗";
                    st.Error = ex.Message;
                }
                finally
                {
                    if (doc != null && !wasOpen && !doc.Equals(stdDoc))
                    {
                        try { doc.Close(false); } catch { }
                    }
                    doc = null;
                    // 一次開關很多個 Revit 檔時，定期釋放記憶體，避免 Revit 越跑越慢、當掉
                    if ((i + 1) % 10 == 0)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                }

                st.TotalSeconds = studentSw.Elapsed.TotalSeconds;
                timing.Students.Add(st);
            }

            sw.Restart();
            Panel.SetStudents(results);
            timing.CompareSeconds = sw.Elapsed.TotalSeconds;

            // 測試模型（資料夾裡有 pyRevit 產生的答案表）：自動對照答案表、匯出快照與驗證報告
            try
            {
                Panel.ShowProgress("自動驗證中…");
                sw.Restart();
                string summary = TestValidation.Run(StandardRvtPath, standard, results);
                timing.ValidationSeconds = sw.Elapsed.TotalSeconds;
                Panel.ShowProgress(summary ?? $"完成：共比對 {results.Count} 位學生，點選查看錯誤");
            }
            catch (Exception ex)
            {
                Panel.ShowProgress($"完成：共比對 {results.Count} 位學生（自動驗證失敗：{ex.Message}）");
            }

            // 記錄載入時間：累積寫入「文件\BIM批改系統\載入時間紀錄.csv」，並顯示在面板的錯誤詳細區
            timing.TotalSeconds = totalSw.Elapsed.TotalSeconds;
            string logPath = timing.AppendToCsv();
            Panel.SetImportTiming(timing, logPath);

            if (failed.Count > 0)
                TaskDialog.Show("部分檔案無法開啟",
                    $"共 {failed.Count} 個檔案略過：\n" + string.Join("\n", failed));
        }

        private static long FileSize(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return 0; }
        }

        private static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public string GetName() => "AutoImportEvent";
    }
}