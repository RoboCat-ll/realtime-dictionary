using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SemanticOverlay.NativeHost
{
    internal sealed partial class SelectionAnalysisForm
    {
        private readonly TermPersonalizer personalPreferences;
        private List<SelectionTerm> preferenceCandidates = new List<SelectionTerm>();
        private readonly HashSet<string> skippedPreferenceTerms = new HashSet<string>();
        private readonly Button preferenceButton = new Button { Text = "偏好 ▾", Width = 76, Dock = DockStyle.Right };
        private readonly Label preferenceNotice = new Label { AutoSize = true, MaximumSize = new Size(350, 40) };
        private readonly LinkLabel preferenceUndo = new LinkLabel { Text = "撤销", AutoSize = true, Visible = false };
        private string preferenceUndoToken, currentPreferenceDefinition;
        private bool preferenceExplanationWrong;
        private void InitializePersonalization()
        {
            if (personalPreferences == null) return;
            personalPreferences.Changed += OnPreferencesChanged;
            FormClosed += delegate { personalPreferences.Changed -= OnPreferencesChanged; };
            preferenceUndo.LinkClicked += delegate {
                if (preferenceUndoToken != null && preferenceUndoToken.StartsWith("skip:", StringComparison.Ordinal))
                {
                    skippedPreferenceTerms.Remove(preferenceUndoToken.Substring(5)); preferenceUndoToken = null;
                    RefreshPersonalizedTerms(); RefreshPreferenceActions(); return;
                }
                if (personalPreferences.Undo(preferenceUndoToken)) { preferenceUndoToken = null; RefreshPreferenceActions(); }
                else preferenceNotice.Text = "后续操作已改变偏好，无法撤销旧操作。";
            };
            preferenceButton.Click += delegate {
                int menuRevision = termGeneration;
                var menu = new ContextMenuStrip();
                foreach (var item in new[] { new[] {"已掌握", "mastered"}, new[] {"想继续了解", "wanted"},
                    new[] {"本次不需要", "skip"}, new[] {"解释不对", "wrong"}, new[] {"始终少标此词", "less"} })
                {
                    string choice = item[1];
                    var action = new ToolStripMenuItem(item[0]) { Enabled = personalPreferences.Enabled || choice == "wrong" };
                    action.Click += delegate { if (menuRevision == termGeneration) ApplyPreferenceFeedback(choice); }; menu.Items.Add(action);
                }
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(personalPreferences.Enabled ? "查看或关闭偏好…" : "开启词语偏好…", null,
                    delegate { new TermPreferenceForm(personalPreferences, SetPreferenceMode).Show(this); });
                menu.Closed += delegate { menu.Dispose(); };
                menu.Show(preferenceButton, new Point(0, preferenceButton.Height));
            };
        }
        private void SetPreferenceMode(TermPreferenceMode mode)
        { if (services != null) services.SetTermPreferenceMode(mode); else personalPreferences.SetMode(mode); }
        private void AddPreferenceButton(Panel row)
        { if (personalPreferences != null) row.Controls.Add(preferenceButton); }
        private void AddPreferenceNotice()
        {
            if (personalPreferences == null) return;
            wordLayout.RowCount = 5;
            wordLayout.RowStyles[3].SizeType = SizeType.Absolute;
            wordLayout.RowStyles[3].Height = 42;
            wordLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
            panel.Controls.Add(preferenceNotice); panel.Controls.Add(preferenceUndo);
            panel.SizeChanged += delegate { preferenceNotice.MaximumSize = new Size(Math.Max(120, panel.ClientSize.Width - 60), 40); };
            wordLayout.Controls.Add(panel, 0, 3);
        }
        private void OnPreferencesChanged()
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(new Action(OnPreferencesChanged)); return; }
            RefreshPersonalizedTerms(); RefreshPreferenceActions();
        }
        private void RefreshPersonalizedTerms()
        { if (personalPreferences != null && !wordViewActive && layout != null) RenderTermsSafely(preferenceCandidates.ToList()); }
        private string PreferenceDefinition(string term, string fallback)
        {
            var candidate = preferenceCandidates.FirstOrDefault(x => x != null &&
                TermPersonalizer.NormalizeTerm(x.text) == TermPersonalizer.NormalizeTerm(term) && !String.IsNullOrWhiteSpace(x.explanation));
            return candidate == null ? fallback : candidate.explanation;
        }
        private void RecordPreferenceDemand(string explanation)
        {
            if (personalPreferences == null || termQuery == null) return;
            currentPreferenceDefinition = PreferenceDefinition(currentTermText, explanation);
            var token = personalPreferences.NoteQuery(currentTermText, currentPreferenceDefinition, termQuery.Id,
                termQuery.EvidenceSignaled, termQuery.Source == "selected_word");
            if (token != null) preferenceUndoToken = token;
        }
        private void ApplyPreferenceFeedback(string choice)
        {
            if (personalPreferences == null || briefLookupFailed || String.IsNullOrWhiteSpace(briefTermExplanation)) return;
            if (choice == "wrong")
            {
                if (services != null) services.RecordFeedbackMetric("selection_passage", sourceApp, "wrong_explanation");
                preferenceUndoToken = personalPreferences.ReportWrong(termQuery == null ? null : termQuery.Id);
                preferenceExplanationWrong = true;
                preferenceNotice.Text = "已记录解释问题；不作为新的学习需求。";
            }
            else if (choice == "skip")
            {
                if (!personalPreferences.Enabled) return;
                skippedPreferenceTerms.Add(TermPersonalizer.NormalizeTerm(currentTermText));
                preferenceNotice.Text = "只在这条消息中少标，不保存为掌握状态。";
                preferenceUndoToken = "skip:" + TermPersonalizer.NormalizeTerm(currentTermText);
            }
            else preferenceUndoToken = personalPreferences.Feedback(currentTermText, currentPreferenceDefinition, choice);
            preferenceUndo.Visible = preferenceUndoToken != null;
            if (choice != "skip" && choice != "wrong") RefreshPreferenceActions();
        }
        private void RefreshPreferenceActions()
        {
            if (personalPreferences == null) return;
            preferenceButton.Enabled = !briefLookupFailed && !String.IsNullOrWhiteSpace(briefTermExplanation);
            string meaning = TermPersonalizer.Meaning(currentPreferenceDefinition);
            var current = personalPreferences.FindPreference(currentTermText, currentPreferenceDefinition);
            string message = preferenceExplanationWrong ? "已记录解释问题；不增加学习需求。" :
                skippedPreferenceTerms.Contains(TermPersonalizer.NormalizeTerm(currentTermText)) ? "只在这条消息少标，可以撤销。" :
                personalPreferences.Store.Find(TermPersonalizer.NormalizeTerm(currentTermText), "*") != null ? "此词已设为始终少标，仍可查询。" :
                current != null && current.choice == "mastered" ? "这个含义已掌握，仍可选词查询。" :
                current != null && current.choice == "wanted" ? "这个含义将优先标注。" :
                preferenceUndoToken != null ? personalPreferences.Notice : "可反馈当前含义；含义不明时不套用旧偏好。";
            preferenceNotice.Text = !String.IsNullOrWhiteSpace(personalPreferences.Store.Warning) ? personalPreferences.Store.Warning :
                !personalPreferences.Enabled ? "偏好未开启，不记录学习需求。" :
                personalPreferences.Mode == TermPreferenceMode.Session ? "仅本次运行 · " + message : message;
            preferenceUndo.Visible = preferenceUndoToken != null;
        }
    }
}
