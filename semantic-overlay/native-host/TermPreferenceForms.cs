using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SemanticOverlay.NativeHost
{
    internal sealed class TermPreferenceForm : Form
    {
        private readonly TermPersonalizer personalizer;
        private readonly Action<TermPreferenceMode> setMode;
        private readonly ComboBox mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ListView choices = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
        private readonly Label status = new Label { Dock = DockStyle.Fill };
        private string undo;
        internal TermPreferenceForm(TermPersonalizer profile, Action<TermPreferenceMode> changeMode)
        {
            personalizer = profile; setMode = changeMode;
            Text = "词语偏好"; Size = new Size(530, 490); MinimumSize = new Size(460, 400);
            StartPosition = FormStartPosition.CenterParent; Font = new Font("Microsoft YaHei UI", 9); TopMost = true;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text =
                "默认关闭。开启后，只保存词语、含义指纹和你的选择，不保存聊天或释义。\n" +
                "本机模式会保存当前选择及以后的反馈；关闭后恢复通用标注，已有数据可清空。\n" +
                "开启后可分析更多候选词，单次模型用量可能增加。" }, 0, 0);
            mode.Items.AddRange(new object[] { "关闭", "仅本次运行，不保存", "保存在本机，下次继续" });
            mode.SelectedIndex = (int)profile.Mode;
            var modeRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            modeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); modeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            var apply = new Button { Text = "应用", Dock = DockStyle.Fill };
            apply.Click += delegate { setMode((TermPreferenceMode)mode.SelectedIndex); RefreshChoices(); };
            modeRow.Controls.Add(mode, 0, 0); modeRow.Controls.Add(apply, 1, 0); layout.Controls.Add(modeRow, 0, 1);
            choices.Columns.Add("词语", 150); choices.Columns.Add("选择", 130); choices.Columns.Add("更新时间", 130);
            layout.Controls.Add(choices, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill };
            var remove = new Button { Text = "撤销选中偏好", AutoSize = true };
            remove.Click += delegate { if (choices.SelectedItems.Count == 1) {
                profile.Remove((TermPreferenceRecord)choices.SelectedItems[0].Tag); undo = profile.LastUndo; RefreshChoices(); } };
            var restore = new Button { Text = "撤销上次操作", AutoSize = true };
            restore.Click += delegate { if (profile.Undo(undo)) { undo = null; RefreshChoices(); } else status.Text = "后续选择已改变，无法撤销旧操作。"; };
            var clear = new Button { Text = "清空偏好", AutoSize = true };
            clear.Click += delegate {
                string target = profile.Mode == TermPreferenceMode.Session ? "本次运行中的偏好" : "本机保存的词语偏好";
                if (MessageBox.Show(this, "确认清空" + target + "？不会删除聊天或密钥。", "清空偏好",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                profile.Clear(); undo = profile.LastUndo; RefreshChoices();
            };
            actions.Controls.Add(remove); actions.Controls.Add(restore); actions.Controls.Add(clear);
            layout.Controls.Add(actions, 0, 3); layout.Controls.Add(status, 0, 4); Controls.Add(layout);
            profile.Changed += Changed; FormClosed += delegate { profile.Changed -= Changed; };
            RefreshChoices();
        }
        private void Changed()
        { if (IsDisposed || Disposing) return; if (InvokeRequired) { BeginInvoke(new Action(RefreshChoices)); return; } RefreshChoices(); }
        private void RefreshChoices()
        {
            if (IsDisposed || Disposing) return;
            choices.Items.Clear(); mode.SelectedIndex = (int)personalizer.Mode;
            foreach (var item in personalizer.Store.Snapshot().Where(x => x.choice != "neutral").OrderBy(x => x.term).ThenByDescending(x => x.updated))
            {
                string label = item.choice == "mastered" ? "已掌握此含义" : item.choice == "wanted" ? "想继续了解" : "始终少标";
                var row = new ListViewItem(new[] { item.term, label, new DateTime(item.updated, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm") });
                row.Tag = item; choices.Items.Add(row);
            }
            status.Text = !String.IsNullOrWhiteSpace(personalizer.Store.Warning) ? personalizer.Store.Warning :
                personalizer.Mode == TermPreferenceMode.Off ? "已关闭：不应用、不新增学习需求。含义不明时保留通用标注。" :
                personalizer.Mode == TermPreferenceMode.Session ? "仅本次运行，不写入本机偏好文件。" : "仅本机保存，不发送给模型；已有含义变化时不套用旧掌握状态。";
        }
    }
}
