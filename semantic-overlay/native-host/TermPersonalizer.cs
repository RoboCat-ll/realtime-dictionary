using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SemanticOverlay.NativeHost
{
    internal enum TermPreferenceMode { Off, Session, Local }
    internal sealed class TermPersonalizer
    {
        internal readonly TermPreferenceStore Store;
        private TermPreferenceMode mode;
        private readonly HashSet<string> recorded = new HashSet<string>();
        private readonly Queue<string> order = new Queue<string>();
        private sealed class DemandChange
        { internal TermPreferenceRecord Previous; internal string Term, Meaning; internal long Applied; }
        private readonly Dictionary<string, DemandChange> demands = new Dictionary<string, DemandChange>();
        internal event Action Changed;
        internal string LastUndo { get; private set; }
        internal string Notice { get; private set; }
        internal TermPreferenceMode Mode { get { return mode == TermPreferenceMode.Local && !Store.CanPersist ? TermPreferenceMode.Session : mode; } }
        internal bool Enabled { get { return Mode != TermPreferenceMode.Off; } }
        internal TermPersonalizer(TermPreferenceStore store)
        {
            Store = store;
            store.StorageChanged += RaiseChanged;
        }
        internal void SetMode(TermPreferenceMode value)
        {
            mode = value; Store.SetPersistence(value == TermPreferenceMode.Local);
            Notice = value == TermPreferenceMode.Local && !Store.CanPersist ? Store.Warning : String.Empty;
            RaiseChanged();
        }
        internal static string NormalizeTerm(string text)
        { return (text ?? String.Empty).Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant(); }
        // Explicit known definition aliases may share identity. Unknown meanings
        // retain exact fingerprints; old records are read without migration.
        internal static string Meaning(string definition)
        { return LegacyMeaning(TermSenseIdentity.Canonical(definition) ?? definition); }
        internal static string LegacyMeaning(string definition)
        {
            if (String.IsNullOrWhiteSpace(definition) || definition.Length > 8000) return null;
            string normalized = new string(definition.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
                .Where(c => !Char.IsWhiteSpace(c) && !Char.IsPunctuation(c)).ToArray());
            if (normalized.Length < 2) return null;
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(normalized))).Replace("-", "").ToLowerInvariant();
        }
        internal TermPreferenceRecord FindPreference(string term, string definition)
        {
            string meaning = Meaning(definition);
            if (meaning == null) return null;
            return Store.Find(NormalizeTerm(term), meaning) ??
                Store.Find(NormalizeTerm(term), LegacyMeaning(definition));
        }
        internal string Feedback(string term, string definition, string choice)
        {
            if (!Enabled || !(choice == "mastered" || choice == "wanted" || choice == "less")) return null;
            string meaning = choice == "less" ? "*" : Meaning(definition);
            string name = NormalizeTerm(term);
            if (meaning == null || name.Length < 1 || name.Length > 80 || name.Any(Char.IsControl)) return null;
            var prior = choice == "less" ? Store.Find(name, meaning) : FindPreference(term, definition);
            LastUndo = Store.Put(new TermPreferenceRecord { term = name, meaning = meaning, choice = choice,
                demand = prior == null ? 0 : prior.demand, updated = DateTime.UtcNow.Ticks }, choice != "less");
            Notice = LastUndo == null ? "偏好已满；请先撤销不再需要的选择。" :
                choice == "mastered" ? "这个含义已标为掌握；仍可选词查询。" :
                choice == "wanted" ? "这个含义将优先标注。" : "此词将减少自动标注；仍可手动查询。";
            RaiseChanged(); return LastUndo;
        }
        internal string NoteQuery(string term, string definition, string operationId, bool eligible, bool deliberate)
        {
            if (!Enabled || !eligible || operationId == null || !recorded.Add(operationId)) return null;
            order.Enqueue(operationId); while (order.Count > 256) { string expired = order.Dequeue(); recorded.Remove(expired); demands.Remove(expired); }
            string meaning = Meaning(definition), name = NormalizeTerm(term);
            if (meaning == null || name.Length < 1 || name.Length > 80 || name.Any(Char.IsControl)) return null;
            var previous = FindPreference(term, definition);
            var record = previous == null ? new TermPreferenceRecord { term = name, meaning = meaning, choice = "neutral" } : previous.Copy();
            bool release = deliberate && record.choice == "mastered";
            if (release) record.choice = "neutral";
            record.demand = Math.Min(3, record.demand + (deliberate ? 2 : 1)); record.updated = DateTime.UtcNow.Ticks;
            string undo = Store.Put(record);
            if (undo != null) demands[operationId] = new DemandChange { Previous = previous, Term = name, Meaning = record.meaning, Applied = record.updated };
            if (release) { LastUndo = undo; Notice = "再次主动查词，已恢复这个含义的标注；可以撤销。"; }
            RaiseChanged(); return release ? undo : null;
        }
        internal string ReportWrong(string operationId)
        {
            DemandChange change; string token = null;
            if (Enabled && operationId != null && demands.TryGetValue(operationId, out change))
            {
                var current = Store.Find(change.Term, change.Meaning);
                if (current != null && current.updated == change.Applied)
                    token = change.Previous == null ? Store.Remove(change.Term, change.Meaning) : Store.Put(change.Previous);
                demands.Remove(operationId);
            }
            LastUndo = token; Notice = "已记录解释问题，不增加学习需求。"; RaiseChanged(); return token;
        }
        internal string ExplicitRevisit(string term, string definition)
        {
            if (!Enabled) return null;
            string meaning = Meaning(definition);
            var record = FindPreference(term, definition);
            if (record == null || record.choice != "mastered") return null;
            record.choice = "neutral"; record.updated = DateTime.UtcNow.Ticks;
            LastUndo = Store.Put(record); Notice = "再次主动查词，已恢复这个含义的标注；可以撤销。";
            RaiseChanged(); return LastUndo;
        }
        internal bool Undo(string token)
        { bool restored = Store.Undo(token, Mode != TermPreferenceMode.Session); if (restored) { LastUndo = null; Notice = "已撤销，标注已恢复。"; RaiseChanged(); } return restored; }
        internal void Clear()
        { LastUndo = Store.Clear(Mode != TermPreferenceMode.Session); Notice = "已清空偏好。"; RaiseChanged(); }
        internal void Remove(TermPreferenceRecord record)
        { LastUndo = Store.Remove(record.term, record.meaning, Mode != TermPreferenceMode.Session); Notice = "已撤销这条偏好。"; RaiseChanged(); }
        private void RaiseChanged() { if (Changed != null) Changed(); }
        internal List<SelectionTerm> Select(string passage, IEnumerable<SelectionTerm> candidates, ISet<string> skipped,
            Func<string, bool> ignored)
        {
            var valid = (candidates ?? Enumerable.Empty<SelectionTerm>()).Where(x => x != null &&
                !String.IsNullOrWhiteSpace(x.text) && x.text.Length <= 80 && ValidOccurrence(passage, x.text.Trim()) &&
                (ignored == null || !ignored(x.text))).GroupBy(x => NormalizeTerm(x.text)).Select(x => x.First()).ToList();
            if (!Enabled) return valid.Take(5).ToList();
            return valid.Where(x => skipped == null || !skipped.Contains(NormalizeTerm(x.text)))
                .Where(x => !Hidden(x)).OrderByDescending(Score)
                .ThenBy(x => passage.IndexOf(x.text, StringComparison.Ordinal)).Take(5).ToList();
        }
        private bool Hidden(SelectionTerm item)
        {
            string name = NormalizeTerm(item.text), meaning = Meaning(item.explanation);
            var less = Store.Find(name, "*"); if (less != null) return true;
            var record = FindPreference(item.text, item.explanation);
            return record != null && record.choice == "mastered";
        }
        private double Score(SelectionTerm item)
        {
            string meaning = Meaning(item.explanation);
            var record = FindPreference(item.text, item.explanation);
            if (record == null) return 0;
            if (record.choice == "wanted") return 2;
            double age = Math.Max(0, (DateTime.UtcNow.Ticks - record.updated) / (double)TimeSpan.TicksPerDay);
            return 0.2 * record.demand / 3.0 * Math.Pow(0.5, age / 14.0);
        }
        internal static bool ValidOccurrence(string passage, string term)
        {
            if (String.IsNullOrEmpty(passage) || String.IsNullOrWhiteSpace(term)) return false;
            int start = 0;
            while (start < passage.Length)
            {
                int at = passage.IndexOf(term, start, StringComparison.Ordinal); if (at < 0) return false;
                int end = at + term.Length;
                if (ValidSpan(passage, at, term)) return true;
                start = at + 1;
            }
            return false;
        }
        internal static bool ValidSpan(string passage, int at, string term)
        {
            int end = at + term.Length;
            return at >= 0 && end <= passage.Length &&
                (!AsciiToken(term[0]) || at == 0 || !AsciiToken(passage[at-1])) &&
                (!AsciiToken(term[term.Length-1]) || end == passage.Length || !AsciiToken(passage[end]));
        }
        private static bool AsciiToken(char value)
        { return value <= 127 && (Char.IsLetterOrDigit(value) || value == '_'); }
    }
}
