using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RevitGradingTool
{
    // 比對範圍設定視窗：勾選不比對的構件類別、填名稱關鍵字、學生多畫的樓層不算。
    // 只回傳新的設定；存檔與重新比對由面板處理
    public static class ComparisonScopeDialog
    {
        private class CategoryItem
        {
            public string Name;
            public int StandardCount;
            public int StudentCount;
            public override string ToString() => Name + "（標準 " + StandardCount + "／學生共 " + StudentCount + "）";
        }

        private static string CategoryName(ElementSnapshot e) =>
            !string.IsNullOrEmpty(e.Category) ? e.Category : (e.CategoryKey ?? "未知");

        public static bool Edit(IWin32Window owner, string standardName, ComparisonScope current,
            ModelSnapshot standard, IEnumerable<ModelSnapshot> students, out ComparisonScope result)
        {
            result = null;
            current = (current ?? new ComparisonScope()).Clone();
            var stdElements = standard?.Elements ?? new List<ElementSnapshot>();
            var studentList = (students ?? Enumerable.Empty<ModelSnapshot>()).Where(s => s?.Elements != null).ToList();

            // 類別清單：標準模型和學生模型出現過的類別，加上之前設定過、這次沒出現的
            var items = new Dictionary<string, CategoryItem>();
            Func<string, CategoryItem> get = name =>
            {
                CategoryItem it;
                if (!items.TryGetValue(name, out it)) { it = new CategoryItem { Name = name }; items[name] = it; }
                return it;
            };
            foreach (var e in stdElements) get(CategoryName(e)).StandardCount++;
            foreach (var s in studentList)
                foreach (var e in s.Elements) get(CategoryName(e)).StudentCount++;
            var ignored = new HashSet<string>(current.IgnoreCategories);
            foreach (var c in ignored) get(c);

            var form = new Form
            {
                Text = "比對範圍設定（" + standardName + "）",
                Width = 580,
                Height = 700,
                TopMost = true,
                MinimizeBox = false,
                MaximizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 8,
                Padding = new Padding(10)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 8; i++)
                layout.RowStyles.Add(i == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

            var intro = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(530, 0),
                Margin = new Padding(0, 0, 0, 8),
                Text = "不在這一階段評分範圍的構件（例如之後才要畫的地形、車道、管道間），標準模型和學生模型都不比對：" +
                       "不顯示錯誤、不扣分。\n每個標準模型（每個階段）各存一份設定，下次選同一個標準模型會自動沿用。"
            };
            var catLabel = new Label { AutoSize = true, Text = "勾選的構件類別不比對：" };
            var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
            foreach (var it in items.Values.OrderByDescending(i => i.StandardCount + i.StudentCount).ThenBy(i => i.Name))
                list.Items.Add(it, ignored.Contains(it.Name));

            var keyLabel = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(530, 0),
                Margin = new Padding(0, 10, 0, 2),
                Text = "族群或類型名稱含有這些字的構件不比對（用頓號或逗號分開，例如：車道、管道間）："
            };
            var keyBox = new TextBox { Dock = DockStyle.Fill, Text = string.Join("、", current.IgnoreKeywords) };
            var floorBox = new CheckBox
            {
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 0),
                Text = "學生畫到標準模型沒有的樓層，不算多餘（學生先畫了下一階段）",
                Checked = current.IgnoreExtraFloors
            };
            var preview = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(530, 0),
                ForeColor = Color.DimGray,
                Margin = new Padding(0, 10, 0, 0)
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0, 8, 0, 0)
            };
            var saveBtn = new Button { Text = "儲存", Width = 96, Height = 30 };
            var cancelBtn = new Button { Text = "取消", Width = 96, Height = 30 };
            var clearBtn = new Button { Text = "全部比對", Width = 96, Height = 30 };
            buttons.Controls.Add(saveBtn);
            buttons.Controls.Add(cancelBtn);
            buttons.Controls.Add(clearBtn);

            Func<ComparisonScope> build = () => new ComparisonScope
            {
                IgnoreCategories = list.CheckedItems.Cast<CategoryItem>().Select(i => i.Name).ToList(),
                IgnoreKeywords = ComparisonScope.ParseKeywords(keyBox.Text),
                IgnoreExtraFloors = floorBox.Checked
            };
            // 預覽：照目前的勾選會排除多少構件
            Action updatePreview = () =>
            {
                var sc = build();
                if (sc.IsEmpty) { preview.Text = "目前全部比對。"; return; }
                int stdCount = stdElements.Count(sc.Excludes);
                string text = "會排除標準模型 " + stdCount + " 個構件";
                if (studentList.Count > 0)
                {
                    int total = 0;
                    foreach (var s in studentList)
                    {
                        int a, b;
                        sc.CountExcluded(standard, s, out a, out b);
                        total += b;
                    }
                    text += "、每位學生平均 " + (total / studentList.Count) + " 個構件";
                }
                preview.Text = text + "。";
            };
            list.ItemCheck += (s, e) => form.BeginInvoke((MethodInvoker)(() => updatePreview()));
            keyBox.TextChanged += (s, e) => updatePreview();
            floorBox.CheckedChanged += (s, e) => updatePreview();

            ComparisonScope chosen = null;
            saveBtn.Click += (s, e) => { chosen = build(); form.DialogResult = DialogResult.OK; form.Close(); };
            cancelBtn.Click += (s, e) => form.Close();
            clearBtn.Click += (s, e) =>
            {
                for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, false);
                keyBox.Text = "";
                floorBox.Checked = false;
                updatePreview();
            };

            layout.Controls.Add(intro, 0, 0);
            layout.Controls.Add(catLabel, 0, 1);
            layout.Controls.Add(list, 0, 2);
            layout.Controls.Add(keyLabel, 0, 3);
            layout.Controls.Add(keyBox, 0, 4);
            layout.Controls.Add(floorBox, 0, 5);
            layout.Controls.Add(preview, 0, 6);
            layout.Controls.Add(buttons, 0, 7);
            form.Controls.Add(layout);
            updatePreview();

            if (form.ShowDialog(owner) != DialogResult.OK || chosen == null) return false;
            result = chosen;
            return true;
        }
    }
}
