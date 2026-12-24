using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SemanticOverlay.NativeHost
{
    internal sealed class MessageOperation
    {
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly Action<string, int, string, bool> record;
        private int completed;
        internal bool IsCompleted { get { return completed != 0; } }
        internal MessageOperation(Action<string, int, string, bool> callback) { record = callback; }
        internal void Complete(string outcome, string textSource = "unknown", bool cacheHit = false)
        {
            if (Interlocked.Exchange(ref completed, 1) != 0) return;
            watch.Stop();
            record(outcome, (int)Math.Min(600000, watch.ElapsedMilliseconds), textSource, cacheHit);
        }
    }

    // Product evidence only. The API intentionally accepts bounded categorical
    // fields and numbers, never chat text, terms, explanations, screenshots or keys.
    internal sealed class UsageMetricsStore
    {
        private const long MaximumBytes = 5 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly string path;
        private readonly string sessionId = Guid.NewGuid().ToString("N");
        private readonly Queue<string> recentTermQueries = new Queue<string>();
        internal int FailedWrites;

        internal string Path { get { return path; } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(
            SafeFileHandle handle, StringBuilder buffer, uint size, uint flags);

        // Resolve the opened handle, not the path string: packaged callers may
        // see an MSIX copy for the same nominal user-data path. Read metadata and
        // bounded anonymous identifiers only, without creating or repairing files.
        internal string GetStorageReceipt()
        {
            var fields = new Dictionary<string, object> {
                { "configured_path", path }, { "state", "unavailable" }
            };
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    var resolved = new StringBuilder(32768);
                    uint size = GetFinalPathNameByHandle(stream.SafeFileHandle, resolved,
                        (uint)resolved.Capacity, 0);
                    if (size > 0 && size < resolved.Capacity)
                        fields["resolved_path"] = resolved.ToString();
                    else fields["resolve_error"] = Marshal.GetLastWin32Error();
                    fields["state"] = "readable";
                    long length = stream.Length;
                    fields["bytes"] = length;
                    long offset = Math.Max(0, length - 8192);
                    stream.Seek(offset, SeekOrigin.Begin);
                    char[] buffer = new char[8192];
                    int count;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        count = reader.ReadBlock(buffer, 0, buffer.Length);
                    string[] lines = new string(buffer, 0, count).Split('\n');
                    var parser = new JavaScriptSerializer { MaxJsonLength = 8192 };
                    for (int index = lines.Length - 1; index >= (offset == 0 ? 0 : 1); index--)
                    {
                        try
                        {
                            var item = parser.Deserialize<Dictionary<string, object>>(lines[index]);
                            object name, id;
                            Guid parsed;
                            if (item != null && item.TryGetValue("event_name", out name) &&
                                name as string == "term_query_completed" &&
                                item.TryGetValue("operation_id", out id) &&
                                Guid.TryParseExact(id as string, "N", out parsed))
                            {
                                fields["last_term_operation_id"] = parsed.ToString("N");
                                break;
                            }
                        }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            catch (FileNotFoundException) { fields["state"] = "missing"; }
            catch (DirectoryNotFoundException) { fields["state"] = "missing"; }
            catch (Exception error) {
                fields["state"] = "unavailable";
                fields["error_type"] = error.GetType().Name;
            }
            return new JavaScriptSerializer().Serialize(fields);
        }

        internal UsageMetricsStore(string overridePath = null)
        {
            path = overridePath ?? System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RealtimeDictionary",
                "usage-events.jsonl");
        }

        internal void RecordTermQuery(TermQueryEvent item)
        {
            string ignored;
            RecordTermQuery(item, out ignored);
        }

        internal bool RecordTermQuery(TermQueryEvent item, out string serialized)
        {
            var fields=BaseEvent("term_query_completed");
            fields["operation_id"]=item.OperationId;
            fields["entry"]=Category(item.Source,"selected_word","linked_term","active_lookup","auto_highlight");
            fields["outcome"]=Category(item.Outcome,"success","failed","cancelled","edited","invalid_input");
            fields["lookup_mode"]=SafeMode(item.Mode);
            fields["attempt"]=Math.Min(100,item.Attempt);
            fields["evidence_eligible"]=item.EvidenceEligible;
            fields["cache_hit"]=item.CacheHit;
            fields["policy_version"]="p0-events-v1";
            lock (gate)
            {
                serialized = serializer.Serialize(fields);
                recentTermQueries.Enqueue(serialized);
                while (recentTermQueries.Count > 256) recentTermQueries.Dequeue();
            }
            return Append(fields);
        }

        internal string[] RecentTermQueryEvents()
        {
            lock (gate) { return recentTermQueries.ToArray(); }
        }

        internal void RecordLookup(
            string triggerMode,
            string sourceApp,
            string textSource,
            string lookupMode,
            int elapsedMs,
            bool manualCorrection,
            bool cacheHit,
            bool success)
        {
            var fields = BaseEvent("lookup_completed");
            fields["trigger_mode"] = Category(triggerMode, "active_lookup", "auto_highlight");
            fields["source_app"] = Category(sourceApp, "wechat", "qq", "other");
            fields["text_source"] = Category(textSource,
                "accessibility", "clipboard", "ocr", "typed", "highlight");
            fields["lookup_mode"] = SafeMode(lookupMode);
            fields["elapsed_ms"] = Math.Max(0, Math.Min(elapsedMs, 600000));
            fields["manual_correction"] = manualCorrection;
            fields["cache_hit"] = cacheHit;
            fields["success"] = success;
            Append(fields);
        }

        internal void RecordSelection(
            string sourceApp,
            string textSource,
            string analysisMode,
            int elapsedMs,
            bool manualCorrection,
            bool success,
            int termCount)
        {
            var fields = BaseEvent("selection_analysis_completed");
            fields["trigger_mode"] = "selection_passage";
            fields["source_app"] = Category(sourceApp, "wechat", "qq", "other");
            fields["text_source"] = Category(textSource,
                "message_accessibility", "bubble_ocr", "accessibility", "ocr");
            fields["lookup_mode"] = SafeMode(analysisMode);
            fields["elapsed_ms"] = Math.Max(0, Math.Min(elapsedMs, 600000));
            fields["manual_correction"] = manualCorrection;
            fields["success"] = success;
            fields["count"] = Math.Max(0, Math.Min(termCount, 5));
            Append(fields);
        }

        internal MessageOperation BeginMessageOperation(string sourceApp)
        {
            string id = Guid.NewGuid().ToString("N");
            return new MessageOperation(delegate(string outcome, int elapsed, string source, bool cached) {
                var fields = BaseEvent("message_operation_completed");
                fields["operation_id"] = id;
                fields["source_app"] = Category(sourceApp, "wechat", "qq", "other");
                fields["outcome"] = Category(outcome, "model", "local_result", "local_unavailable", "local_fallback", "read_failed", "busy", "cancelled", "edited", "client_error", "invalid_input");
                fields["elapsed_ms"] = elapsed;
                fields["text_source"] = Category(source, "message_accessibility", "bubble_ocr", "accessibility", "ocr");
                fields["cache_hit"] = cached;
                Append(fields);
            });
        }

        internal void RecordCaption(string outcome, int elapsedMs, int attempts)
        {
            var fields = BaseEvent("caption_chunk_completed");
            fields["outcome"] = Category(outcome, "transcript", "empty", "gap", "dropped", "cancelled");
            fields["elapsed_ms"] = Math.Max(0, Math.Min(600000, elapsedMs));
            fields["attempts"] = Math.Max(0, Math.Min(2, attempts));
            Append(fields);
        }

        internal void RecordFeedback(string triggerMode, string sourceApp, string feedback)
        {
            var fields = BaseEvent("feedback_submitted");
            fields["trigger_mode"] = Category(triggerMode, "active_lookup", "auto_highlight");
            fields["source_app"] = Category(sourceApp, "wechat", "qq", "other");
            fields["feedback"] = Category(feedback,
                "useful", "unnecessary_highlight", "wrong_explanation");
            Append(fields);
        }

        internal void RecordHighlights(string sourceApp, int count, string analysisMode)
        {
            var fields = BaseEvent("highlights_rendered");
            fields["trigger_mode"] = "auto_highlight";
            fields["source_app"] = Category(sourceApp, "wechat", "qq", "other");
            fields["count"] = Math.Max(0, Math.Min(count, 5));
            fields["lookup_mode"] = SafeMode(analysisMode);
            Append(fields);
        }

        private Dictionary<string, object> BaseEvent(string name)
        {
            return new Dictionary<string, object> {
                { "timestamp_utc", DateTime.UtcNow.ToString("o") },
                { "session_id", sessionId },
                { "event_name", name },
            };
        }

        private static string Category(string value, params string[] allowed)
        {
            foreach (string item in allowed)
                if (String.Equals(value, item, StringComparison.OrdinalIgnoreCase))
                    return item;
            return "unknown";
        }

        private static string SafeMode(string value)
        {
            value = (value ?? String.Empty).Trim().ToLowerInvariant();
            if (value.Length == 0 || value.Length > 40) return "unknown";
            foreach (char character in value)
                if (!(character >= 'a' && character <= 'z') &&
                    !(character >= '0' && character <= '9') &&
                    character != '_' && character != '-') return "unknown";
            return value;
        }

        private bool Append(Dictionary<string, object> fields)
        {
            try
            {
                lock (gate)
                {
                    BoundedJournal.Append(path, serializer.Serialize(fields), MaximumBytes);
                }
                return true;
            }
            catch { Interlocked.Increment(ref FailedWrites); return false; }
        }
    }
}
