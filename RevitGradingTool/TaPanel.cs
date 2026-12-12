using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RevitGradingTool
{
    public class StudentResult
    {
        public string Name { get; set; }
        public string RvtPath { get; set; }
        public ModelSnapshot Snapshot { get; set; }  // 從 .rvt 直接解析的快照（不必再存成 JSON）
        public List<CompareError> Errors { get; set; } = new List<CompareError>();
        // 提醒（不扣分），例如樓層名稱打錯；匯出 Excel 時填入
        public List<string> Notices { get; set; } = new List<string>();
        // 標準模型中要比對的構件數（完成度用）；匯出 Excel 時填入
        public int StandardCount { get; set; }

        // 各樓層的比對結果快取：切換樓層時不用重新比對（全部樓層的模型很大時要算很久）
        public Dictionary<string, List<CompareError>> ErrorsByFloor { get; } = new Dictionary<string, List<CompareError>>();
    }

    public class TaPanel : Form
    {
        private ListBox studentListBox;
        private Label errorCountLabel;
        private Button loadStudentsBtn;
        private Button loadStandardBtn;
        private RichTextBox errorDetailBox;
        private Button highlightBtn;
        private Button sideBySideBtn;
        private Button plagiarismBtn;
        private Button schemeBtn;
        private Button toleranceBtn;
        private Button scopeBtn;
        private ProgressBar progressBar;   // \u532f\u5165\u3001\u91cd\u65b0\u6bd4\u5c0d\u6642\u986f\u793a\u9032\u5ea6
        private Button prevBtn;
        private Button nextBtn;
        private bool navStarted;   // \u9078\u4e86\u5b78\u751f\u4e4b\u5f8c\u6309\u904e\u300c\u4e0a\u4e00\u500b\uff0f\u4e0b\u4e00\u500b\u300d\u6c92\u6709\uff1a\u7b2c\u4e00\u6b21\u6309\u300c\u4e0b\u4e00\u500b\u300d\u770b\u7b2c 1 \u500b\u3001\u300c\u4e0a\u4e00\u500b\u300d\u770b\u6700\u5f8c\u4e00\u500b
        private int currentErrorIndex = -1;                            // 目前查看的是第幾個錯誤
        private readonly List<int> errorTextStarts = new List<int>();  // 每個錯誤在詳細框中的起始字元位置
        private ComboBox floorCombo;
        private ComboBox groupCombo;

        public ModelSnapshot StandardSnapshot { get; private set; }
        public List<StudentResult> Students { get; private set; } = new List<StudentResult>();

        // 比對失敗的學生（模型有問題時）：只有那位顯示失敗原因，其他學生照常
        private readonly Dictionary<StudentResult, string> compareFailures = new Dictionary<StudentResult, string>();

        private List<CompareError> SafeCompare(ComparisonEngine engine, StudentResult s, string floor)
        {
            try
            {
                var result = engine.Compare(StandardSnapshot, s.Snapshot, floor, FloorRanges);
                compareFailures.Remove(s);
                return result;
            }
            catch (Exception ex)
            {
                compareFailures[s] = ex.Message;
                return new List<CompareError>();
            }
        }
        public StudentResult SelectedStudent { get; private set; }

        // 評分標準：助教在「評分標準設定」修改，存在「文件\BIM批改系統\評分標準.json」
        public GradingScheme Scheme { get; private set; } = GradingSchemeStore.Load();
        public string SelectedFloor => floorCombo?.SelectedItem?.ToString() ?? "\u5168\u90e8\u6a13\u5c64";
        public string SelectedGroup => groupCombo?.SelectedItem?.ToString() ?? ComparisonEngine.ALL_GROUPS;
        public Dictionary<string, (double MinZ, double MaxZ)> FloorRanges { get; private set; } = new Dictionary<string, (double, double)>();

        public event EventHandler<StudentResult> HighlightRequested;
        public event EventHandler ExportRequested;
        public event EventHandler ClearRequested;

        // 關閉面板時觸發：由 TaPanelCommand 交給 HighlightEvent 清除標色、關閉學生模型
        public event EventHandler ClosingCleanupRequested;

        // 並排檢視：只開啟學生模型和標準模型左右並排、不標色
        public event EventHandler<StudentResult> SideBySideRequested;

        // 放大到某個錯誤：學生、錯誤索引（由 TaPanelCommand 交給 HighlightEvent 在 Revit 中執行）
        public event Action<StudentResult, int> FocusRequested;

        // 使用者選好標準模型 .rvt 與學生模型後觸發，由 TaPanelCommand 交給 AutoImportEvent 開檔轉換
        public event Action<string, string[]> ImportRequested;
        private string standardRvtPath;

        // 標準模型的檔名（匯出報告時寫在報告裡）
        public string StandardFileName => string.IsNullOrEmpty(standardRvtPath) ? "" : System.IO.Path.GetFileName(standardRvtPath);

        public TaPanel()
        {
            // 助教改過的容差設定（沒有就用預設值）
            ComparisonEngine.Tolerances = ToleranceSettingsStore.Load();
            InitializeUI();
        }

        private void InitializeUI()
        {
            this.Text = "BIM \u4f5c\u696d\u6279\u6539\u7cfb\u7d71";
            this.Width = 420;
            this.Height = 852;

            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.TopMost = true;

            // 關閉面板時自動清除標色與標記，避免助教存檔時把標色存進標準模型
            this.FormClosing += (s, e) => ClosingCleanupRequested?.Invoke(this, EventArgs.Empty);

            loadStandardBtn = new Button
            {
                Text = "\u9078\u64c7\u6a19\u6e96\u6a21\u578b\uff08.rvt\uff09",
                Dock = DockStyle.Top,
                Height = 36
            };
            loadStandardBtn.Click += LoadStandardBtn_Click;

            loadStudentsBtn = new Button
            {
                Text = "\u9078\u64c7\u5b78\u751f\u6a21\u578b(.rvt)",
                Dock = DockStyle.Top,
                Height = 36,
                Enabled = false
            };
            loadStudentsBtn.Click += LoadStudentsBtn_Click;

            var floorLabel = new Label
            {
                Text = "\u6a13\u5c64\u7bc4\u570d\uff1a",
                Dock = DockStyle.Top,
                Height = 20
            };

            floorCombo = new ComboBox
            {
                Dock = DockStyle.Top,
                Height = 30,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            floorCombo.Items.Add("\u5168\u90e8\u6a13\u5c64");
            floorCombo.SelectedIndex = 0;
            floorCombo.SelectedIndexChanged += (s, e) => RefreshStudentList();

            // 構件類別篩選：只看結構、建築、樓梯扶手、設備家具…（比對一次，切換只是篩選顯示）
            var groupLabel = new Label
            {
                Text = "\u69cb\u4ef6\u985e\u5225\uff1a",
                Dock = DockStyle.Top,
                Height = 20
            };

            groupCombo = new ComboBox
            {
                Dock = DockStyle.Top,
                Height = 30,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            groupCombo.Items.Add(ComparisonEngine.ALL_GROUPS);
            foreach (var g in ComparisonEngine.Groups)
                groupCombo.Items.Add(g);
            groupCombo.SelectedIndex = 0;
            groupCombo.SelectedIndexChanged += (s, e) => RefreshStudentList();

            // 樓層範圍、構件類別並排，上下留空間
            foreach (Control c in new Control[] { floorLabel, floorCombo, groupLabel, groupCombo })
            {
                c.Dock = DockStyle.Fill;
                c.Margin = new Padding(0, 0, 8, 0);
            }
            floorLabel.TextAlign = System.Drawing.ContentAlignment.BottomLeft;
            groupLabel.TextAlign = System.Drawing.ContentAlignment.BottomLeft;

            var filterPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 78,
                ColumnCount = 2,
                RowCount = 2,
                Padding = new Padding(6, 12, 0, 12)
            };
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            filterPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            filterPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            filterPanel.Controls.Add(floorLabel, 0, 0);
            filterPanel.Controls.Add(groupLabel, 1, 0);
            filterPanel.Controls.Add(floorCombo, 0, 1);
            filterPanel.Controls.Add(groupCombo, 1, 1);

            var listLabel = new Label
            {
                Text = "\u5b78\u751f\u6e05\u55ae\uff08\u9ede\u9078\u67e5\u770b\u932f\u8aa4\uff09",
                Dock = DockStyle.Top,
                Height = 32,
                TextAlign = System.Drawing.ContentAlignment.BottomLeft
            };

            studentListBox = new ListBox
            {
                Dock = DockStyle.Top,
                Height = 180,
                Font = new System.Drawing.Font("Microsoft JhengHei", 10),
                DrawMode = DrawMode.OwnerDrawFixed,   // 自己畫三欄，中文字才會對齊
                ItemHeight = 22
            };
            studentListBox.SelectedIndexChanged += StudentListBox_SelectedIndexChanged;
            studentListBox.DrawItem += StudentListBox_DrawItem;
            // 自己畫的清單在視窗縮放時只會重畫新露出的部分，縮窄時畫的「…」會殘留，所以整個重畫
            studentListBox.Resize += (s, e) => studentListBox.Invalidate();

            errorCountLabel = new Label
            {
                Text = "\u9078\u64c7\u5b78\u751f\u4ee5\u67e5\u770b\u932f\u8aa4",
                Dock = DockStyle.Top,
                Height = 24,
                Font = new System.Drawing.Font("Microsoft JhengHei", 9)
            };

            highlightBtn = new Button
            {
                Text = "\u5728\u6a21\u578b\u4e0a\u6a19\u8272\u6b64\u5b78\u751f\u7684\u932f\u8aa4",
                Dock = DockStyle.Top,
                Height = 36,
                Enabled = false,
                BackColor = System.Drawing.Color.LightCoral
            };
            highlightBtn.Click += HighlightBtn_Click;

            // 只把標準模型和學生模型左右並排、不標色，方便直接用眼睛比較
            sideBySideBtn = new Button
            {
                Text = "\u4e26\u6392\u6aa2\u8996\uff08\u4e0d\u6a19\u8272\uff09",
                Dock = DockStyle.Top,
                Height = 32,
                Enabled = false,
                BackColor = System.Drawing.Color.Khaki
            };
            sideBySideBtn.Click += (s, e) =>
            {
                if (SelectedStudent != null)
                    SideBySideRequested?.Invoke(this, SelectedStudent);
            };

            // 錯誤導覽：跳到上一個 / 下一個錯誤並放大（在錯誤詳細裡點兩下某個錯誤，也會直接放大到那裡）
            prevBtn = new Button
            {
                Text = "\u25c0 \u4e0a\u4e00\u500b\u932f\u8aa4",
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Enabled = false,
                BackColor = System.Drawing.Color.LightSkyBlue
            };
            prevBtn.Click += (s, e) =>
            {
                if (SelectedStudent == null || SelectedStudent.Errors.Count == 0) return;
                int n = SelectedStudent.Errors.Count;
                // 剛選學生、還沒看過任何錯誤時，「上一個」從最後一個開始
                currentErrorIndex = navStarted ? (currentErrorIndex - 1 + n) % n : n - 1;
                navStarted = true;
                FocusCurrentError();
            };

            nextBtn = new Button
            {
                Text = "\u4e0b\u4e00\u500b\u932f\u8aa4 \u25b6",
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Enabled = false,
                BackColor = System.Drawing.Color.LightSkyBlue
            };
            nextBtn.Click += (s, e) =>
            {
                if (SelectedStudent == null || SelectedStudent.Errors.Count == 0) return;
                // 剛選學生、還沒看過任何錯誤時，「下一個」先看第 1 個
                currentErrorIndex = navStarted ? (currentErrorIndex + 1) % SelectedStudent.Errors.Count : 0;
                navStarted = true;
                FocusCurrentError();
            };

            var navPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            navPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            navPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            navPanel.Controls.Add(prevBtn, 0, 0);
            navPanel.Controls.Add(nextBtn, 1, 0);

            var detailLabel = new Label
            {
                Text = "\u932f\u8aa4\u8a73\u7d30\uff1a",
                Dock = DockStyle.Top,
                Height = 20
            };

            errorDetailBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                Font = new System.Drawing.Font("Microsoft JhengHei", 9),
                BackColor = System.Drawing.Color.WhiteSmoke
            };
            // 點一下錯誤 = 設為目前錯誤；點兩下 = 直接放大到該處
            errorDetailBox.MouseUp += (s, e) => SelectErrorAtCaret();
            errorDetailBox.DoubleClick += (s, e) => { if (SelectErrorAtCaret()) FocusCurrentError(); };

            var exportBtn = new Button
            {
                Text = "\u532f\u51fa Excel \u5831\u544a",
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = System.Drawing.Color.LightGreen
            };
            exportBtn.Click += (s, e) => ExportRequested?.Invoke(this, e);

            var clearBtn = new Button
            {
                Text = "\u6e05\u9664",
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = System.Drawing.Color.LightGray
            };
            clearBtn.Click += (s, e) => ClearRequested?.Invoke(this, e);

            // 抄襲檢查：比對每兩位學生、學生和標準答案共用的構件 UniqueId
            plagiarismBtn = new Button
            {
                Text = "\u6284\u8972\u6aa2\u67e5",
                Dock = DockStyle.Top,
                Height = 32,
                BackColor = System.Drawing.Color.Plum
            };
            plagiarismBtn.Click += (s, e) => ShowPlagiarismReport();

            // 評分標準設定：百分制／等第制、每種錯誤扣幾分、類別加權、等第門檻
            schemeBtn = new Button
            {
                Text = "\u8a55\u5206\u6a19\u6e96\u8a2d\u5b9a",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 2, 0),
                BackColor = System.Drawing.Color.LightSteelBlue
            };
            schemeBtn.Click += (s, e) => ShowSchemeEditor();

            // 容差設定：位置、參數、旋轉的容許誤差，改完會重新比對所有學生
            toleranceBtn = new Button
            {
                Text = "\u5bb9\u5dee\u8a2d\u5b9a",
                Dock = DockStyle.Fill,
                Margin = new Padding(2, 0, 2, 0),
                BackColor = System.Drawing.Color.LightSteelBlue
            };
            toleranceBtn.Click += (s, e) => ShowToleranceEditor();

            // 比對範圍設定：這一階段不評分的構件（地形、車道、管道間…）不比對，每個標準模型各存一份
            scopeBtn = new Button
            {
                Text = "\u6bd4\u5c0d\u7bc4\u570d\u8a2d\u5b9a",
                Dock = DockStyle.Fill,
                Margin = new Padding(2, 0, 0, 0),
                BackColor = System.Drawing.Color.LightSteelBlue
            };
            scopeBtn.Click += (s, e) => ShowScopeEditor();

            // 三個設定按鈕並排一列，不佔面板高度
            var settingsRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            settingsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            settingsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            settingsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            settingsRow.Controls.Add(schemeBtn, 0, 0);
            settingsRow.Controls.Add(toleranceBtn, 1, 0);
            settingsRow.Controls.Add(scopeBtn, 2, 0);

            // 進度條：平常隱藏，匯入或重新比對時顯示在狀態文字下方
            progressBar = new ProgressBar
            {
                Dock = DockStyle.Top,
                Height = 14,
                Minimum = 0,
                Visible = false
            };

            this.Controls.Add(errorDetailBox);
            this.Controls.Add(detailLabel);
            this.Controls.Add(settingsRow);
            this.Controls.Add(plagiarismBtn);
            this.Controls.Add(exportBtn);
            this.Controls.Add(clearBtn);
            this.Controls.Add(navPanel);
            this.Controls.Add(sideBySideBtn);
            this.Controls.Add(highlightBtn);
            this.Controls.Add(progressBar);
            this.Controls.Add(errorCountLabel);
            this.Controls.Add(studentListBox);
            this.Controls.Add(listLabel);
            this.Controls.Add(filterPanel);
            this.Controls.Add(loadStudentsBtn);
            this.Controls.Add(loadStandardBtn);
        }

        private void LoadStandardBtn_Click(object sender, EventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "\u9078\u64c7\u6a19\u6e96\u6a21\u578b .rvt",
                Filter = "Revit files|*.rvt"
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            // 只記下路徑；實際開檔解析要等選完學生資料夾，在 Revit API 環境中一起執行
            standardRvtPath = dlg.FileName;
            loadStandardBtn.Text = $"\u6a19\u6e96\u6a21\u578b\uff1a{System.IO.Path.GetFileName(standardRvtPath)}";
            loadStudentsBtn.Enabled = true;
        }

        private void LoadStudentsBtn_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(standardRvtPath)) return;

            var dlg = new OpenFileDialog
            {
                Title = "\u9078\u64c7\u5b78\u751f\u6a21\u578b(\u53ef\u8907\u9078)",
                Filter = "Revit files|*.rvt",
                Multiselect = true
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            // 全選資料夾時會一起選到 Revit 自動備份檔（例如「xxx.0001.rvt」），不當成學生
            var files = dlg.FileNames.Where(f => !IsRevitBackup(f)).ToArray();
            if (files.Length == 0) return;

            loadStandardBtn.Enabled = false;
            loadStudentsBtn.Enabled = false;
            ShowProgress("\u6e96\u5099\u958b\u555f\u6a21\u578b\u2026");
            ImportRequested?.Invoke(standardRvtPath, files);

        }

        // Revit 存檔時自動產生的備份檔：檔名結尾是「.0001.rvt」這種 4 位數編號
        public static bool IsRevitBackup(string path) =>
            System.Text.RegularExpressions.Regex.IsMatch(System.IO.Path.GetFileName(path), @"\.\d{4}\.rvt$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // 以下由 AutoImportEvent 在 Revit 主執行緒呼叫

        public void ShowProgress(string text)
        {
            errorCountLabel.Text = text;
            errorCountLabel.Refresh();
        }

        // 顯示文字和進度條（第 current 個，共 total 個）
        public void ShowProgress(string text, int current, int total)
        {
            if (total > 0)
            {
                progressBar.Maximum = total;
                progressBar.Value = Math.Max(0, Math.Min(current, total));
                progressBar.Visible = true;
                progressBar.Refresh();
            }
            ShowProgress(text);
        }

        public void HideProgress()
        {
            progressBar.Visible = false;
        }

        public void EnableImportButtons()
        {
            HideProgress();
            loadStandardBtn.Enabled = true;
            loadStudentsBtn.Enabled = !string.IsNullOrEmpty(standardRvtPath);
        }

        public void SetStandard(ModelSnapshot standard, string fileName)
        {
            StandardSnapshot = standard;
            // 這個標準模型（這一階段）的比對範圍；沒設定過就全部比對
            ComparisonEngine.Scope = ComparisonScopeStore.Load(fileName);
            foreach (var s in Students) s.ErrorsByFloor.Clear();  // 標準模型換了，舊的比對結果作廢

            loadStandardBtn.Text = $"\u6a19\u6e96\u6a21\u578b\uff1a{fileName}";

            // 分析樓層
            floorCombo.Items.Clear();
            floorCombo.Items.Add("\u5168\u90e8\u6a13\u5c64");
            FloorRanges = AnalyzeFloors(StandardSnapshot);
            var floors = ComparisonEngine.OrderFloors(FloorRanges.Keys, FloorRanges, StandardSnapshot.Levels);
            foreach (var floor in floors)
                floorCombo.Items.Add(floor);
            // 樓層範圍（由最下層累計到某一層）：分階段作業用同一個標準模型，只比對、只評分到這一層
            for (int k = 1; k < floors.Count; k++)
                floorCombo.Items.Add(floors[0] + ComparisonEngine.FLOOR_RANGE_SEP + floors[k]);
            floorCombo.SelectedIndex = 0;  // 會觸發 RefreshStudentList，此時學生清單還是舊的
        }

        // 最近一次匯入的載入時間（匯出 Excel 時寫成「載入時間」頁）
        public ImportTiming LastImportTiming { get; private set; }

        // 匯入完成後在錯誤詳細區顯示載入時間；點選學生後會換成該學生的錯誤
        public void SetImportTiming(ImportTiming timing, string logPath)
        {
            LastImportTiming = timing;
            if (timing == null) return;
            errorTextStarts.Clear();
            errorDetailBox.Text = timing.ToText() +
                (logPath != null ? "\u7d00\u9304\u6a94\uff1a" + logPath : "\uff08\u8f09\u5165\u6642\u9593\u7d00\u9304\u6a94\u5beb\u5165\u5931\u6557\uff09");
            errorDetailBox.Select(0, 0);
        }

        public void SetStudents(List<StudentResult> students)
        {
            Students = students;
            SelectedStudent = null;
            highlightBtn.Enabled = false;
            sideBySideBtn.Enabled = false;
            prevBtn.Enabled = false;
            nextBtn.Enabled = false;
            errorDetailBox.Clear();

            RefreshStudentList();
            ShowProgress($"\u5b8c\u6210\uff1a\u5171\u6bd4\u5c0d {Students.Count} \u4f4d\u5b78\u751f\uff0c\u9ede\u9078\u67e5\u770b\u932f\u8aa4");
        }

        // 全部樓層的比對結果（評分用）：已經算過就直接拿，沒算過才比對一次
        private List<CompareError> AllErrorsOf(StudentResult s)
        {
            if (s == null || s.Snapshot == null || StandardSnapshot == null) return new List<CompareError>();
            List<CompareError> all;
            if (!s.ErrorsByFloor.TryGetValue(ComparisonEngine.ALL_FLOORS, out all))
            {
                var engine = new ComparisonEngine();
                all = SafeCompare(engine, s, ComparisonEngine.ALL_FLOORS);
                s.ErrorsByFloor[ComparisonEngine.ALL_FLOORS] = all;
                s.Notices = engine.Notices.ToList();   // 提醒（不扣分）跟著全部樓層的比對結果一起算
            }
            return all;
        }

        // 評分標準設定：用屬性表編輯一份複本，按「儲存」才套用並存檔，學生清單的成績會立刻更新
        private void ShowSchemeEditor()
        {
            var edit = Scheme.Clone();
            var form = new Form
            {
                Text = "\u8a55\u5206\u6a19\u6e96\u8a2d\u5b9a",
                Width = 560,
                Height = 640,
                TopMost = true,
                StartPosition = FormStartPosition.CenterParent
            };
            var grid = new PropertyGrid
            {
                Dock = DockStyle.Fill,
                SelectedObject = edit,
                PropertySort = PropertySort.Categorized,
                ToolbarVisible = false,
                HelpVisible = true
            };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(6)
            };
            var saveBtn = new Button { Text = "\u5132\u5b58", Width = 96, Height = 30 };
            var cancelBtn = new Button { Text = "\u53d6\u6d88", Width = 96, Height = 30 };
            var resetBtn = new Button { Text = "\u9084\u539f\u9810\u8a2d", Width = 96, Height = 30 };

            saveBtn.Click += (s, e) =>
            {
                string err = edit.Validate();
                if (err != null)
                {
                    MessageBox.Show(form, err, "\u8a55\u5206\u6a19\u6e96\u8a2d\u5b9a");
                    return;
                }
                Scheme = edit;
                string path = GradingSchemeStore.Save(Scheme);
                form.Close();
                RefreshStudentList();
                if (path == null)
                    MessageBox.Show(this, "\u8a55\u5206\u6a19\u6e96\u5df2\u5957\u7528\uff0c\u4f46\u5b58\u6a94\u5931\u6557\uff0c\u4e0b\u6b21\u958b\u555f\u9762\u677f\u6703\u56de\u5230\u539f\u672c\u7684\u8a2d\u5b9a\u3002", "\u8a55\u5206\u6a19\u6e96\u8a2d\u5b9a");
            };
            cancelBtn.Click += (s, e) => form.Close();
            resetBtn.Click += (s, e) =>
            {
                edit = new GradingScheme();
                grid.SelectedObject = edit;
            };

            buttons.Controls.Add(saveBtn);
            buttons.Controls.Add(cancelBtn);
            buttons.Controls.Add(resetBtn);
            form.Controls.Add(grid);
            form.Controls.Add(buttons);
            form.ShowDialog(this);
        }

        // 容差設定：用屬性表編輯一份複本，按「儲存」才套用並存檔，並用新的容差重新比對所有學生
        private void ShowToleranceEditor()
        {
            ToleranceSettings edited;
            if (!ToleranceDialog.Edit(this, ComparisonEngine.Tolerances, out edited)) return;
            ComparisonEngine.Tolerances = edited;
            string path = ToleranceSettingsStore.Save(edited);
            foreach (var st in Students) st.ErrorsByFloor.Clear();   // 容差改了，比對結果全部重算
            RefreshStudentList();
            if (path == null)
                MessageBox.Show(this, "\u5bb9\u5dee\u8a2d\u5b9a\u5df2\u5957\u7528\uff0c\u4f46\u5b58\u6a94\u5931\u6557\uff0c\u4e0b\u6b21\u958b\u555f\u9762\u677f\u6703\u56de\u5230\u539f\u672c\u7684\u8a2d\u5b9a\u3002", "\u5bb9\u5dee\u8a2d\u5b9a");
        }

        // 比對範圍設定：儲存後套用到這個標準模型，並重新比對所有學生
        private void ShowScopeEditor()
        {
            if (StandardSnapshot == null)
            {
                MessageBox.Show(this, "\u8acb\u5148\u9078\u64c7\u6a19\u6e96\u6a21\u578b\u4e26\u532f\u5165\u5b78\u751f\u6a21\u578b\u3002", "\u6bd4\u5c0d\u7bc4\u570d\u8a2d\u5b9a");
                return;
            }
            ComparisonScope edited;
            if (!ComparisonScopeDialog.Edit(this, StandardFileName, ComparisonEngine.Scope, StandardSnapshot,
                    Students.Select(st => st.Snapshot), out edited))
                return;
            ComparisonEngine.Scope = edited;
            string path = ComparisonScopeStore.Save(StandardFileName, edited);
            foreach (var st in Students) st.ErrorsByFloor.Clear();   // 範圍改了，比對結果全部重算
            RefreshStudentList();
            if (path == null)
                MessageBox.Show(this, "\u6bd4\u5c0d\u7bc4\u570d\u5df2\u5957\u7528\uff0c\u4f46\u5b58\u6a94\u5931\u6557\uff0c\u4e0b\u6b21\u9078\u9019\u500b\u6a19\u6e96\u6a21\u578b\u6642\u6703\u56de\u5230\u5168\u90e8\u6bd4\u5c0d\u3002", "\u6bd4\u5c0d\u7bc4\u570d\u8a2d\u5b9a");
        }

        // 抄襲檢查（面板按鈕與匯出 Excel 共用）：用全部學生的快照，不受樓層／類別篩選影響
        public PlagiarismReport RunPlagiarismCheck()
        {
            var names = new List<string>();
            var snaps = new List<ModelSnapshot>();
            var errs = new List<List<CompareError>>();   // 共同錯誤比對用：每位學生全部樓層的比對結果
            foreach (var s in Students)
            {
                if (s.Snapshot == null) continue;
                names.Add(s.Name);
                snaps.Add(s.Snapshot);
                errs.Add(AllErrorsOf(s));
            }
            return PlagiarismChecker.Check(StandardSnapshot, names, snaps, errs);
        }

        private void ShowPlagiarismReport()
        {
            if (StandardSnapshot == null || Students.Count == 0)
            {
                MessageBox.Show(this, "\u8acb\u5148\u9078\u64c7\u6a19\u6e96\u6a21\u578b\u8207\u5b78\u751f\u6a21\u578b\uff0c\u6bd4\u5c0d\u5b8c\u6210\u5f8c\u518d\u505a\u6284\u8972\u6aa2\u67e5\u3002", "\u6284\u8972\u6aa2\u67e5");
                return;
            }

            var report = RunPlagiarismCheck();
            var form = new Form
            {
                Text = "\u6284\u8972\u6aa2\u67e5",
                Width = 900,
                Height = 640,
                TopMost = true,
                StartPosition = FormStartPosition.CenterParent
            };
            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = new System.Drawing.Font("Microsoft JhengHei", 10),
                Text = PlagiarismChecker.ToText(report)
            };
            form.Controls.Add(box);
            form.Shown += (s, e) => box.Select(0, 0);
            form.ShowDialog(this);
        }

        // 匯出報告用：每位學生「選的樓層（或樓層範圍）、全部類別」的比對結果，不受類別篩選影響
        // 完成度用：標準模型中要比對的構件數（扣掉比對範圍排除的）
        //   只算選的樓層（或樓層範圍）
        private int ScoredStandardCount()
        {
            if (StandardSnapshot == null) return 0;
            var floors = ComparisonEngine.FloorsOf(SelectedFloor, FloorRanges, StandardSnapshot.Levels);
            return StandardSnapshot.Elements.Count(e => (floors == null || floors.Contains(e.Level ?? "")) &&
                                                        (ComparisonEngine.Scope == null || !ComparisonEngine.Scope.Excludes(e)));
        }

        // 評分用的錯誤：選的樓層（或樓層範圍）、全部類別；還沒比對過就比對一次
        private List<CompareError> ScoreErrorsOf(StudentResult s)
        {
            if (s == null || s.Snapshot == null || StandardSnapshot == null) return new List<CompareError>();
            string floor = SelectedFloor;
            if (floor == ComparisonEngine.ALL_FLOORS) return AllErrorsOf(s);
            List<CompareError> errs;
            if (!s.ErrorsByFloor.TryGetValue(floor, out errs))
            {
                errs = SafeCompare(new ComparisonEngine(), s, floor);
                s.ErrorsByFloor[floor] = errs;
            }
            return errs;
        }

        public List<StudentResult> BuildExportResults()
        {
            var results = new List<StudentResult>();
            if (StandardSnapshot == null) return results;

            foreach (var s in Students)
            {
                if (s.Snapshot == null) continue;
                var all = ScoreErrorsOf(s);   // 選了樓層（範圍）時報告只含這幾層
                results.Add(new StudentResult
                {
                    Name = s.Name, RvtPath = s.RvtPath, Snapshot = s.Snapshot, Errors = all,
                    Notices = s.Notices.ToList(),
                    StandardCount = ScoredStandardCount()
                });
            }
            return results;
        }

        private Dictionary<string, (double MinZ, double MaxZ)> AnalyzeFloors(ModelSnapshot snapshot)
        {
            var result = new Dictionary<string, (double MinZ, double MaxZ)>();

            foreach (var el in snapshot.Elements)
            {
                if (string.IsNullOrEmpty(el.Level)) continue;
                if (!result.ContainsKey(el.Level))
                    result[el.Level] = (el.Z, el.Z);
                else
                {
                    var r = result[el.Level];
                    result[el.Level] = (Math.Min(r.MinZ, el.Z), Math.Max(r.MaxZ, el.Z));
                }
            }

            // 加上緩衝區
            var keys = new List<string>(result.Keys);
            foreach (var key in keys)
            {
                var r = result[key];
                result[key] = (r.MinZ - 300, r.MaxZ + 300);
            }

            return result;
        }

        // 學生清單分三欄：學號 姓名、錯誤資訊、錯誤數。
        // 檔名前兩段是學號和姓名，其餘是錯誤資訊（正式批改的檔名只有學號姓名，第二欄留空）
        private class StudentRow
        {
            public readonly string[] Cols;

            public StudentRow(string name, string count)
            {
                var parts = (name ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string id = parts.Length >= 2 ? parts[0] + " " + parts[1] : (name ?? "");
                string info = parts.Length > 2 ? string.Join(" ", parts, 2, parts.Length - 2) : "";
                Cols = new[] { id, info, count };
            }

            public override string ToString() => string.Join("  ", Cols);
        }

        private readonly int[] studentColX = { 2, 0, 0 };

        // 每欄寬度依該欄最長的文字決定
        private void ComputeStudentColumns()
        {
            const int GAP = 28;
            var widths = new int[3];
            foreach (var item in studentListBox.Items)
            {
                var row = item as StudentRow;
                if (row == null) continue;
                for (int c = 0; c < 3; c++)
                    widths[c] = Math.Max(widths[c],
                        TextRenderer.MeasureText(row.Cols[c], studentListBox.Font).Width);
            }
            studentColX[1] = studentColX[0] + widths[0] + GAP;
            studentColX[2] = studentColX[1] + (widths[1] > 0 ? widths[1] + GAP : 0);
            studentListBox.Invalidate();
        }

        private void StudentListBox_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index < 0 || e.Index >= studentListBox.Items.Count) return;
            var row = studentListBox.Items[e.Index] as StudentRow;
            if (row == null) return;

            bool selected = (e.State & DrawItemState.Selected) != 0;
            var color = selected ? System.Drawing.SystemColors.HighlightText : e.ForeColor;
            for (int c = 0; c < 3; c++)
            {
                // 每欄只畫在自己的寬度內（到下一欄開頭為止），最後一欄畫到清單右邊
                int right = c < 2 && studentColX[c + 1] > studentColX[c] ? studentColX[c + 1] : e.Bounds.Width;
                var rect = new System.Drawing.Rectangle(
                    e.Bounds.X + studentColX[c], e.Bounds.Y, Math.Max(0, right - studentColX[c]), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, row.Cols[c], e.Font, rect, color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            e.DrawFocusRectangle();
        }

        private void RefreshStudentList()
        {
            int selected = studentListBox.SelectedIndex;
            studentListBox.Items.Clear();
            if (StandardSnapshot == null || Students.Count == 0) return;

            var engine = new ComparisonEngine();
            string floor = SelectedFloor;
            string group = SelectedGroup;

            // 需要重新比對的學生（換樓層、改容差、剛匯入）：比較久，顯示進度條
            int todo = Students.Count(st => !st.ErrorsByFloor.ContainsKey(floor));
            int done = 0;

            for (int i = 0; i < Students.Count; i++)
            {
                List<CompareError> errors;
                if (!Students[i].ErrorsByFloor.TryGetValue(floor, out errors))
                {
                    if (todo > 1) ShowProgress($"\u6bd4\u5c0d\u4e2d {done + 1}/{todo}\uff1a{Students[i].Name}", done, todo);
                    errors = SafeCompare(engine, Students[i], floor);
                    Students[i].ErrorsByFloor[floor] = errors;
                    if (floor == ComparisonEngine.ALL_FLOORS) Students[i].Notices = engine.Notices.ToList();
                    done++;
                }
                if (group != ComparisonEngine.ALL_GROUPS)
                    errors = errors.FindAll(e => ComparisonEngine.InGroup(e, group));
                Students[i].Errors = errors;

                // 成績用選的樓層（或樓層範圍）、全部類別的錯誤計算：分階段作業選「B1～FL3」就只評這幾層
                var score = Scheme.Score(ScoreErrorsOf(Students[i]), ScoredStandardCount());
                studentListBox.Items.Add(new StudentRow(Students[i].Name, compareFailures.TryGetValue(Students[i], out var failMsg)
                    ? "\u6bd4\u5c0d\u5931\u6557\uff1a" + failMsg
                    : $"\u932f\u8aa4\uff1a{errors.Count} \u500b\uff5c\u6210\u7e3e {score.Display}"));
            }
            ComputeStudentColumns();
            if (todo > 1)
            {
                HideProgress();
                ShowProgress($"\u6bd4\u5c0d\u5b8c\u6210\uff1a\u5171 {Students.Count} \u4f4d\u5b78\u751f\uff0c\u9ede\u9078\u67e5\u770b\u932f\u8aa4");
            }

            // 切換樓層或類別後保留原本選的學生，錯誤詳細會自動換成篩選後的結果
            if (selected >= 0 && selected < studentListBox.Items.Count)
                studentListBox.SelectedIndex = selected;
        }


        private void StudentListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            int idx = studentListBox.SelectedIndex;
            if (idx < 0 || idx >= Students.Count) return;

            SelectedStudent = Students[idx];
            highlightBtn.Enabled = true;
            sideBySideBtn.Enabled = !string.IsNullOrEmpty(SelectedStudent.RvtPath);
            bool hasErrors = SelectedStudent.Errors.Count > 0;
            prevBtn.Enabled = hasErrors;
            nextBtn.Enabled = hasErrors;
            currentErrorIndex = hasErrors ? 0 : -1;
            navStarted = false;

            errorDetailBox.Clear();
            errorTextStarts.Clear();
            if (compareFailures.TryGetValue(SelectedStudent, out var failure))
                errorDetailBox.AppendText("\u6bd4\u5c0d\u5931\u6557\uff1a" + failure + "\uff08\u9019\u4efd\u6a21\u578b\u53ef\u80fd\u6709\u554f\u984c\uff0c\u8acb\u6253\u958b\u78ba\u8a8d\uff1b\u5176\u4ed6\u5b78\u751f\u4e0d\u53d7\u5f71\u97ff\uff09\n\n");
            // 有設定比對範圍時，先說明排除了哪些構件
            if (ComparisonEngine.Scope != null && !ComparisonEngine.Scope.IsEmpty)
                errorDetailBox.AppendText(ComparisonEngine.Scope.PanelNote(StandardSnapshot, SelectedStudent.Snapshot) + "\n");
            // 提醒（不扣分）：例如樓層名稱打錯、門窗開向不同（跟著全部樓層的比對結果一起算）
            AllErrorsOf(SelectedStudent);
            foreach (var note in SelectedStudent.Notices)
                errorDetailBox.AppendText(note + "\n");
            // 主要問題：同樣的錯合成一項，先列前 5 項（完整的在 Excel 個人報告「問題摘要」）
            if (hasErrors)
            {
                var issues = IssueSummary.Build(SelectedStudent.Errors, Scheme);
                errorDetailBox.AppendText("\u4e3b\u8981\u554f\u984c\uff08" + SelectedStudent.Errors.Count + " \u500b\u932f\u8aa4\u5408\u6210 " + issues.Count + " \u4ef6\u4e8b\uff0c\u5148\u4fee\u524d\u9762\u7684\uff09\uff1a\n");
                foreach (var issue in issues.Take(5))
                    errorDetailBox.AppendText("  " + issue.Rank + ". " + issue.Title + " \u00d7 " + issue.Count +
                        (string.IsNullOrEmpty(issue.Floors) ? "" : "\uff08" + issue.Floors + "\uff09") + "\u3000\u2192 \u932f\u8aa4 " + issue.NumberText(5) + "\n");
                if (issues.Count > 5)
                    errorDetailBox.AppendText("  \u2026\u5171 " + issues.Count + " \u4ef6\uff0c\u5b8c\u6574\u7684\u5728 Excel \u500b\u4eba\u5831\u544a\u300c\u554f\u984c\u6458\u8981\u300d\n");
                errorDetailBox.AppendText("\n");
            }
            if (hasErrors)
                errorDetailBox.AppendText("\u984f\u8272\uff1a\u7d05\uff1d\u7f3a\u5c11\u3001\u7da0\uff1d\u591a\u9918\u3001\u9ec3\uff1d\u4f4d\u7f6e\u504f\u79fb\uff0f\u65cb\u8f49\u3001\u7d2b\uff1d\u5c6c\u6027\u932f\u8aa4\uff1b\u85cd\u8272\uff1d\u76ee\u524d\u9078\u53d6\u7684\u69cb\u4ef6\uff08\u6b63\u5728\u770b\u7684\u932f\u8aa4\uff09\n\n");
            for (int i = 0; i < SelectedStudent.Errors.Count; i++)
            {
                var err = SelectedStudent.Errors[i];
                string icon = err.Type == ErrorType.Missing ? "[\u7f3a\u5c11]    " :
                              err.Type == ErrorType.Extra ? "[\u591a\u9918]    " :
                              err.Type == ErrorType.WrongRotation ? "[\u65cb\u8f49\u932f\u8aa4]" :
                              err.Type == ErrorType.WrongPosition ? "[\u4f4d\u7f6e\u504f\u79fb]" :
                                                                    "[\u5c6c\u6027\u932f\u8aa4]";
                string floor = string.IsNullOrEmpty(err.Level) ? "\u672a\u77e5" : err.Level;
                errorTextStarts.Add(errorDetailBox.TextLength);
                // 元件 ID：缺少只有標準模型的、多餘只有學生模型的；
                // 兩邊都有對應元件時一律列出兩個 ID（即使相同），並標明是哪一邊
                string ids = err.Type == ErrorType.Missing ? $"\u6a19\u6e96 {err.StdElementId}" :
                             err.Type == ErrorType.Extra ? $"\u5b78\u751f {err.StuElementId}" :
                                                           $"\u6a19\u6e96 {err.StdElementId} \u2192 \u5b78\u751f {err.StuElementId}";
                string minorTag = Scheme.IsMinor(err) ? "\u3000" + "\uff08\u4e9b\u5fae\u932f\u8aa4\uff0c\u6263\u5206\u8f03\u8f15\uff09" : "";
                errorDetailBox.AppendText($"{i + 1}. {icon} {err.Category}\u3000\u6a13\u5c64\uff1a{floor}\u3000\u5143\u4ef6ID\uff1a{ids}{minorTag}\n");
                // 吐槽式文案（第一行）＋正式說明
                errorDetailBox.AppendText($"  \u300c{ErrorRoast.For(err)}\u300d\n");
                errorDetailBox.AppendText($"  {err.Detail}\n\n");
            }
            errorTextStarts.Add(errorDetailBox.TextLength);
            MarkCurrentError();
        }

        // 在詳細框中把目前錯誤標成灰底並捲到可見位置，標題列顯示「目前第 N 個」
        private void MarkCurrentError()
        {
            if (SelectedStudent == null) return;
            int count = SelectedStudent.Errors.Count;
            errorCountLabel.Text = count == 0
                ? $"\u3010{SelectedStudent.Name}\u3011\u6c92\u6709\u932f\u8aa4"
                : $"\u3010{SelectedStudent.Name}\u3011\u5171 {count} \u500b\u932f\u8aa4\u3000\u76ee\u524d\u7b2c {currentErrorIndex + 1} \u500b";
            errorCountLabel.Text += "\u3000\u6210\u7e3e " + Scheme.Score(ScoreErrorsOf(SelectedStudent), ScoredStandardCount()).Display;

            errorDetailBox.SelectAll();
            errorDetailBox.SelectionBackColor = errorDetailBox.BackColor;
            if (currentErrorIndex >= 0 && currentErrorIndex + 1 < errorTextStarts.Count)
            {
                int start = errorTextStarts[currentErrorIndex];
                errorDetailBox.Select(start, errorTextStarts[currentErrorIndex + 1] - start);
                errorDetailBox.SelectionBackColor = System.Drawing.Color.LightGray;
                errorDetailBox.Select(start, 0);
                errorDetailBox.ScrollToCaret();
            }
            else
            {
                errorDetailBox.Select(0, 0);
            }
        }

        // 依游標位置找出點到的是第幾個錯誤
        private bool SelectErrorAtCaret()
        {
            int pos = errorDetailBox.SelectionStart;
            for (int i = 0; i + 1 < errorTextStarts.Count; i++)
            {
                if (pos >= errorTextStarts[i] && pos < errorTextStarts[i + 1])
                {
                    currentErrorIndex = i;
                    navStarted = true;   // \u9ede\u4e86\u67d0\u500b\u932f\u8aa4\uff1a\u4e4b\u5f8c\u7684\u4e0a\u4e00\u500b\uff0f\u4e0b\u4e00\u500b\u5f9e\u9019\u88e1\u7b97
                    MarkCurrentError();
                    return true;
                }
            }
            return false;
        }

        private void FocusCurrentError()
        {
            if (SelectedStudent == null || SelectedStudent.Errors.Count == 0) return;
            if (currentErrorIndex < 0 || currentErrorIndex >= SelectedStudent.Errors.Count) currentErrorIndex = 0;
            MarkCurrentError();
            FocusRequested?.Invoke(SelectedStudent, currentErrorIndex);
        }

        private void HighlightBtn_Click(object sender, EventArgs e)

        {
            if (SelectedStudent != null)
                HighlightRequested?.Invoke(this, SelectedStudent);
        }
    }
}