using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SemanticOverlay.NativeHost
{
    internal sealed class TermPreferenceRecord
    {
        public string term { get; set; }
        public string meaning { get; set; }
        public string choice { get; set; }
        public int demand { get; set; }
        public long updated { get; set; }
        internal TermPreferenceRecord Copy() { return (TermPreferenceRecord)MemberwiseClone(); }
    }
    internal sealed class TermPreferenceFile
    {
        public int version { get; set; }
        public List<TermPreferenceRecord> entries { get; set; }
    }
    // Independent opt-in storage. Never reads or migrates old familiarity misses.
    internal sealed class TermPreferenceStore : IDisposable
    {
        internal const int Capacity = 1000;
        private readonly object gate = new object();
        private readonly string path;
        private readonly Timer timer;
        private readonly Dictionary<string, TermPreferenceRecord> records = new Dictionary<string, TermPreferenceRecord>();
        private bool persistent, dirty, busy, forced, disposed;
        private int epoch, revision;
        private List<TermPreferenceRecord> undoSnapshot;
        private List<TermPreferenceRecord> savedSnapshot = new List<TermPreferenceRecord>();
        private List<TermPreferenceRecord> managementSnapshot, undoSavedSnapshot;
        private string undoToken;
        private int undoRevision;
        internal bool LoadFailed { get; private set; }
        internal bool WriteFailed { get; private set; }
        internal event Action StorageChanged;
        internal bool CanPersist { get { lock (gate) return path != null && !LoadFailed && !WriteFailed; } }
        internal string Warning { get { return LoadFailed ? "偏好文件无法读取，原文件未覆盖；仅本次运行生效。" :
            WriteFailed ? "偏好保存失败，当前选择仅本次运行生效。" : String.Empty; } }

        internal TermPreferenceStore(string storagePath)
        {
            path = storagePath;
            timer = new Timer(SavePending, null, Timeout.Infinite, Timeout.Infinite);
            if (path == null || !File.Exists(path)) return;
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException();
                var file = new JavaScriptSerializer().Deserialize<TermPreferenceFile>(File.ReadAllText(path, Encoding.UTF8));
                if (file == null || file.version != 1 || file.entries == null || file.entries.Count > Capacity)
                    throw new InvalidDataException();
                foreach (var item in file.entries)
                {
                    if (!Valid(item) || records.ContainsKey(Key(item.term, item.meaning))) throw new InvalidDataException();
                    records.Add(Key(item.term, item.meaning), item.Copy());
                }
                savedSnapshot = records.Values.Select(x => x.Copy()).ToList();
            }
            catch { LoadFailed = true; records.Clear(); }
        }
        private static bool Valid(TermPreferenceRecord item)
        {
            return item != null && !String.IsNullOrWhiteSpace(item.term) && item.term.Length <= 80 &&
                !item.term.Any(Char.IsControl) && item.term == TermPersonalizer.NormalizeTerm(item.term) &&
                (item.meaning == "*" || (item.meaning != null && item.meaning.Length == 64 &&
                    item.meaning.All(c => "0123456789abcdef".IndexOf(c) >= 0))) &&
                (item.choice == "mastered" || item.choice == "wanted" || item.choice == "less" || item.choice == "neutral") &&
                (item.meaning != "*" || item.choice == "less") && item.demand >= 0 && item.demand <= 3 &&
                item.updated >= 0 && item.updated <= DateTime.MaxValue.Ticks;
        }
        internal static string Key(string term, string meaning) { return term + "\0" + meaning; }
        internal List<TermPreferenceRecord> Snapshot()
        { lock (gate) return records.Values.Select(x => x.Copy()).ToList(); }
        internal TermPreferenceRecord Find(string term, string meaning)
        {
            lock (gate) { TermPreferenceRecord value; return records.TryGetValue(Key(term, meaning), out value) ? value.Copy() : null; }
        }
        internal void SetPersistence(bool enabled)
        {
            lock (gate) {
                persistent = enabled && CanPersist; epoch++;
                if (!persistent) { dirty = false; forced = false; managementSnapshot = null; timer.Change(Timeout.Infinite, Timeout.Infinite); }
                else if (records.Count > 0) QueueSave(false);
            }
        }
        internal string Put(TermPreferenceRecord item, bool releaseLess = false)
        {
            if (!Valid(item)) return null;
            lock (gate)
            {
                string key = Key(item.term, item.meaning);
                string wildcard = Key(item.term, "*");
                bool removesLess = releaseLess && item.meaning != "*" && records.ContainsKey(wildcard);
                if (!records.ContainsKey(key) && records.Count >= Capacity && !removesLess)
                {
                    var oldest = records.Where(x => x.Value.choice == "neutral").OrderBy(x => x.Value.updated).FirstOrDefault();
                    if (oldest.Key == null) return null;
                    BeginUndo(); records.Remove(oldest.Key);
                }
                else BeginUndo();
                if (removesLess) records.Remove(wildcard);
                records[key] = item.Copy(); revision++; undoRevision = revision;
                QueueSave(false); return undoToken;
            }
        }
        private void BeginUndo()
        {
            // One bounded undo, invalidated by the next actual change.
            undoSnapshot = records.Values.Select(x => x.Copy()).ToList();
            undoSavedSnapshot = (managementSnapshot ?? savedSnapshot).Select(x => x.Copy()).ToList();
            undoToken = Guid.NewGuid().ToString("N");
        }
        internal string Clear(bool saveManagement = false)
        {
            lock (gate) { BeginUndo(); records.Clear(); revision++; undoRevision = revision;
                if (saveManagement && !persistent) managementSnapshot = new List<TermPreferenceRecord>();
                QueueSave(saveManagement); return undoToken; }
        }
        internal string Remove(string term, string meaning, bool saveManagement = false)
        {
            lock (gate) {
                if (!records.ContainsKey(Key(term, meaning))) return null;
                BeginUndo(); records.Remove(Key(term, meaning)); revision++; undoRevision = revision;
                if (saveManagement && !persistent) managementSnapshot = (managementSnapshot ?? savedSnapshot)
                    .Where(x => Key(x.term, x.meaning) != Key(term, meaning)).Select(x => x.Copy()).ToList();
                QueueSave(saveManagement); return undoToken;
            }
        }
        internal bool Undo(string token, bool saveManagement = false)
        {
            lock (gate)
            {
                if (token == null || token != undoToken || undoSnapshot == null || revision != undoRevision) return false;
                records.Clear(); foreach (var item in undoSnapshot) records.Add(Key(item.term, item.meaning), item.Copy());
                if (saveManagement && !persistent) managementSnapshot = undoSavedSnapshot.Select(x => x.Copy()).ToList();
                undoSnapshot = null; undoToken = null; revision++; QueueSave(saveManagement); return true;
            }
        }
        private void QueueSave(bool management)
        {
            if (disposed || !CanPersist || (!persistent && !management)) return;
            forced |= management; dirty = true; timer.Change(200, Timeout.Infinite);
        }
        private void SavePending(object unused)
        {
            List<TermPreferenceRecord> snapshot; int observed; bool management;
            lock (gate)
            {
                if (disposed || busy || !dirty || !CanPersist || (!persistent && !forced)) return;
                busy = true; dirty = false; observed = epoch; management = forced; forced = false;
                snapshot = (persistent ? records.Values.AsEnumerable() : managementSnapshot ?? savedSnapshot).Select(x => x.Copy()).ToList();
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool failed = false;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(
                    new TermPreferenceFile { version = 1, entries = snapshot }), new UTF8Encoding(false));
                lock (gate)
                {
                    if (!disposed && observed == epoch && (persistent || management))
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                        savedSnapshot = snapshot.Select(x => x.Copy()).ToList();
                        if (!dirty) managementSnapshot = null;
                    }
                }
            }
            catch { lock (gate) { WriteFailed = true; persistent = false; dirty = false; } failed = true; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                lock (gate) { busy = false; if (!disposed && dirty && CanPersist) timer.Change(200, Timeout.Infinite); }
            }
            if (failed && StorageChanged != null) StorageChanged();
        }
        internal bool Flush(int milliseconds)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ThreadPool.QueueUserWorkItem(SavePending);
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                lock (gate) if (!busy && !dirty) return !WriteFailed;
                Thread.Sleep(10);
            }
            return false;
        }
        public void Dispose()
        {
            Flush(800);
            lock (gate) { disposed = true; epoch++; timer.Dispose(); }
        }
    }
}
