using System;
using System.Drawing;
using System.Windows.Forms;

namespace SemanticOverlay.NativeHost
{
    internal sealed partial class ManualLookupForm
    {
        private readonly TermPersonalizer manualPreferences;
        private string manualUndo;
        private void InitializeManualPreferences(FlowLayoutPanel actions)
        {
            if (manualPreferences == null) return;
            var action = new LinkLabel { Text = "词语偏好", AutoSize = true, Margin = new Padding(8) };
            actions.Controls.Add(action);
            manualPreferences.Changed += ManualPreferenceChanged;
            FormClosed += delegate { manualPreferences.Changed -= ManualPreferenceChanged; };
            action.LinkClicked += delegate {
                if (!currentExplanationIsModel || String.IsNullOrWhiteSpace(currentExplanation)) return;
                int activeGeneration = generation;
                var menu = new ContextMenuStrip();
                foreach (var item in new[] {new[] {"已掌握", "mastered"}, new[] {"想继续了解", "wanted"}, new[] {"始终少标此词", "less"}})
                {
                    string choice = item[1];
                    var command = new ToolStripMenuItem(item[0]) { Enabled = manualPreferences.Enabled };
                    command.Click += delegate {
                        if (activeGeneration != generation) return;
                        manualUndo = manualPreferences.Feedback(query.Text, currentExplanation, choice);
                        notice.Text = manualPreferences.Store.Warning.Length > 0 ? manualPreferences.Store.Warning : manualPreferences.Notice;
                    }; menu.Items.Add(command);
                }
                var undo = new ToolStripMenuItem("撤销上次偏好") { Enabled = manualUndo != null };
                undo.Click += delegate { if (manualPreferences.Undo(manualUndo)) { manualUndo = null; notice.Text = manualPreferences.Notice; } };
                menu.Items.Add(undo);
                menu.Items.Add("查看或开启偏好…", null, delegate {
                    new TermPreferenceForm(manualPreferences, delegate(TermPreferenceMode mode) {
                        if (services == null) manualPreferences.SetMode(mode); else services.SetTermPreferenceMode(mode);
                    }).Show(this);
                });
                menu.Closed += delegate { menu.Dispose(); }; menu.Show(action, new Point(0, action.Height));
            };
        }
        private void ManualPreferenceChanged()
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(new Action(ManualPreferenceChanged)); return; }
            if (!String.IsNullOrWhiteSpace(manualPreferences.Store.Warning)) notice.Text = manualPreferences.Store.Warning;
        }
    }
}
