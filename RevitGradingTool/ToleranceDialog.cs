using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RevitGradingTool
{
    // 容差設定視窗：上方選「常用設定」（內建「系統建議」「嚴格（0 mm）」，加上助教自己存的），下方用屬性表改數值。
    // 只回傳要套用的設定；套用、存檔、重新比對由面板處理
    public static class ToleranceDialog
    {
        private class PresetItem
        {
            public TolerancePreset Preset;
            public bool BuiltIn;
            public override string ToString() => BuiltIn ? Preset.Name + "（內建）" : Preset.Name;
        }

        public static bool Edit(IWin32Window owner, ToleranceSettings current, out ToleranceSettings result)
        {
            result = null;
            var edit = (current ?? new ToleranceSettings()).Clone();
            var userPresets = ToleranceSettingsStore.LoadPresets();

            var form = new Form
            {
                Text = "容差設定（儲存後會重新比對所有學生）",
                Width = 660,
                Height = 660,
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

            // 上方：常用設定
            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 4,
                RowCount = 2,
                Padding = new Padding(6, 8, 6, 4)
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var presetLabel = new Label { Text = "常用設定：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 4, 0) };
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            var saveAsBtn = new Button { Text = "另存為常用…", AutoSize = true };
            var deleteBtn = new Button { Text = "刪除", AutoSize = true, Enabled = false };
            var hint = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(620, 0),
                ForeColor = Color.DimGray,
                Margin = new Padding(0, 6, 0, 0),
                Text = "0 = 完全一樣才算對（只扣掉座標換算的浮點誤差）。數值越小越嚴格，但旁邊構件改了、外框中心跟著移動的構件也會被算錯。" +
                       "選好常用設定或改好數值後，按「儲存」才會套用。"
            };
            top.Controls.Add(presetLabel, 0, 0);
            top.Controls.Add(combo, 1, 0);
            top.Controls.Add(saveAsBtn, 2, 0);
            top.Controls.Add(deleteBtn, 3, 0);
            top.Controls.Add(hint, 0, 1);
            top.SetColumnSpan(hint, 4);

            bool syncing = false;
            Action selectMatching = () =>
            {
                syncing = true;
                combo.SelectedIndex = -1;
                for (int i = 0; i < combo.Items.Count; i++)
                    if (((PresetItem)combo.Items[i]).Preset.Settings.SameValues(edit)) { combo.SelectedIndex = i; break; }
                var sel = combo.SelectedItem as PresetItem;
                deleteBtn.Enabled = sel != null && !sel.BuiltIn;
                syncing = false;
            };
            Action refill = () =>
            {
                combo.Items.Clear();
                foreach (var p in ToleranceSettingsStore.BuiltInPresets()) combo.Items.Add(new PresetItem { Preset = p, BuiltIn = true });
                foreach (var p in userPresets) combo.Items.Add(new PresetItem { Preset = p });
                selectMatching();
            };
            Action<ToleranceSettings> show = s =>
            {
                edit = s.Clone();
                grid.SelectedObject = edit;
            };

            combo.SelectedIndexChanged += (s, e) =>
            {
                if (syncing) return;
                var sel = combo.SelectedItem as PresetItem;
                if (sel == null) return;
                show(sel.Preset.Settings);
                deleteBtn.Enabled = !sel.BuiltIn;
            };
            grid.PropertyValueChanged += (s, e) => selectMatching();

            saveAsBtn.Click += (s, e) =>
            {
                string err = edit.Validate();
                if (err != null) { MessageBox.Show(form, err, "容差設定"); return; }
                var sel = combo.SelectedItem as PresetItem;
                string name = AskName(form, sel != null && !sel.BuiltIn ? sel.Preset.Name : "");
                if (string.IsNullOrWhiteSpace(name)) return;
                if (ToleranceSettingsStore.BuiltInPresets().Any(p => p.Name == name))
                {
                    MessageBox.Show(form, "「" + name + "」是內建的常用設定，請換一個名稱。", "容差設定");
                    return;
                }
                var existing = userPresets.FirstOrDefault(p => p.Name == name);
                if (existing != null)
                {
                    if (MessageBox.Show(form, "已經有「" + name + "」，要用目前的數值取代嗎？", "容差設定",
                            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    existing.Settings = edit.Clone();
                }
                else userPresets.Add(new TolerancePreset { Name = name, Settings = edit.Clone() });
                if (!ToleranceSettingsStore.SavePresets(userPresets))
                    MessageBox.Show(form, "常用設定存檔失敗，關掉面板後就不會保留。", "容差設定");
                refill();
            };
            deleteBtn.Click += (s, e) =>
            {
                var sel = combo.SelectedItem as PresetItem;
                if (sel == null || sel.BuiltIn) return;
                if (MessageBox.Show(form, "要刪除常用設定「" + sel.Preset.Name + "」嗎？（目前的數值不會改變）", "容差設定",
                        MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                userPresets.Remove(sel.Preset);
                if (!ToleranceSettingsStore.SavePresets(userPresets))
                    MessageBox.Show(form, "常用設定存檔失敗。", "容差設定");
                refill();
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(6)
            };
            var saveBtn = new Button { Text = "儲存", Width = 96, Height = 30 };
            var cancelBtn = new Button { Text = "取消", Width = 96, Height = 30 };
            var resetBtn = new Button { Text = "還原系統建議", Width = 110, Height = 30 };
            ToleranceSettings chosen = null;
            saveBtn.Click += (s, e) =>
            {
                string err = edit.Validate();
                if (err != null) { MessageBox.Show(form, err, "容差設定"); return; }
                chosen = edit;
                form.DialogResult = DialogResult.OK;
                form.Close();
            };
            cancelBtn.Click += (s, e) => form.Close();
            resetBtn.Click += (s, e) => { show(new ToleranceSettings()); selectMatching(); };
            buttons.Controls.Add(saveBtn);
            buttons.Controls.Add(cancelBtn);
            buttons.Controls.Add(resetBtn);

            form.Controls.Add(grid);
            form.Controls.Add(top);
            form.Controls.Add(buttons);
            refill();

            if (form.ShowDialog(owner) != DialogResult.OK || chosen == null) return false;
            result = chosen;
            return true;
        }

        // 常用設定的名稱
        private static string AskName(IWin32Window owner, string initial)
        {
            var f = new Form
            {
                Text = "另存為常用設定",
                Width = 400,
                Height = 160,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                TopMost = true,
                StartPosition = FormStartPosition.CenterParent
            };
            var label = new Label { Text = "名稱（例如：HW1 寬鬆）：", Left = 12, Top = 12, AutoSize = true };
            var box = new TextBox { Left = 12, Top = 38, Width = 360, Text = initial ?? "" };
            var ok = new Button { Text = "確定", Left = 196, Top = 74, Width = 84, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Left = 288, Top = 74, Width = 84, DialogResult = DialogResult.Cancel };
            f.Controls.Add(label);
            f.Controls.Add(box);
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
        }
    }
}
