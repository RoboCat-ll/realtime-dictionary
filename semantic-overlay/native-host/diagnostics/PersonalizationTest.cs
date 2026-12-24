using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SemanticOverlay.NativeHost
{
    internal static class PersonalizationTest
    {
        private static void Require(bool value, string reason) { if (!value) throw new Exception(reason); }
        private static T Field<T>(object target, string name)
        { return (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target); }
        private static void Set(object target, string name, object value)
        { target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value); }
        private static object Call(object target, string name, params object[] arguments)
        { return target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, arguments); }
        private static void Wait(Task task)
        {
            var clock = Stopwatch.StartNew();
            while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); if (clock.ElapsedMilliseconds > 5000) throw new TimeoutException(); }
            task.GetAwaiter().GetResult(); Application.DoEvents();
        }
        private static SelectionTerm Candidate(string text, string definition)
        { return new SelectionTerm { text = text, explanation = definition }; }
        [STAThread] private static int Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Control.CheckForIllegalCrossThreadCalls = true;
            Application.EnableVisualStyles(); ServiceManager.DisableFloatSizeRestoreForDiagnostics = true;
            string root = Path.Combine(Path.GetTempPath(), "rtd-personalization-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { Decisions(); Console.WriteLine("decisions-ok"); Storage(root); Console.WriteLine("storage-ok"); Interaction(); Console.WriteLine("interaction-ok"); CapacityAndLatency(); Console.WriteLine("PASS: P1 off/session/local, meaning isolation, feedback/undo/requery/wrong, latest cache render, capacity, corrupt/locked/no-write storage; injected responses only"); return 0; }
            catch (Exception error) { Console.WriteLine(error.GetType().Name + ": " + error.Message); return 1; }
            finally { try { Directory.Delete(root, true); } catch { } }
        }
        private static void Decisions()
        {
            using (var store = new TermPreferenceStore(null))
            {
                var p = new TermPersonalizer(store);
                var terms = new[] { Candidate("API", "应用程序接口。"), Candidate("RAG", "检索增强生成。"), Candidate("MoE", "混合专家。") };
                string text = "MoE、API 和 RAG";
                Require(p.Mode == TermPreferenceMode.Off, "Default mode enabled");
                p.Feedback("API", terms[0].explanation, "mastered"); p.NoteQuery("API", terms[0].explanation, "off", true, true);
                Require(store.Snapshot().Count == 0 && p.Select(text, terms, null, null).Count == 3, "Off learned or changed general ordering");
                p.SetMode(TermPreferenceMode.Session);
                string undo = p.Feedback("API", terms[0].explanation, "mastered");
                Require(!p.Select(text, terms, null, null).Any(x => x.text == "API"), "Mastered sense still annotated");
                Require(p.Select(text, new[] { Candidate("API", "不同领域的另一个含义"), Candidate("API", null) }, null, null).Count == 1, "New/unknown meaning inherited mastery");
                Require(p.Undo(undo) && p.Select(text, terms, null, null).Count == 3, "Mastery undo failed");
                undo = p.Feedback("API", "应用程序接口。", "mastered");
                Require(p.Select("API", new[] { Candidate("API", "API 指应用编程接口，用来让不同程序交互。") }, null, null).Count == 0,
                    "Known same-sense paraphrase lost mastery");
                Require(p.Select("API", new[] { Candidate("API", "API 不是应用程序接口，这里是组织名称。") }, null, null).Count == 1,
                    "Negated or different meaning inherited mastery");
                Require(p.Select("API", new[] { Candidate("API", "可能指应用程序接口。") }, null, null).Count == 1,
                    "Uncertain meaning inherited mastery");
                Require(p.Undo(undo), "Alias feedback undo failed");
                store.Put(new TermPreferenceRecord {term="api",meaning=TermPersonalizer.LegacyMeaning("应用程序接口。"),choice="mastered",updated=DateTime.UtcNow.Ticks});
                Require(p.Select("API", new[] {Candidate("API", "应用程序接口。")}, null, null).Count == 0, "Legacy fingerprint no longer readable");
                p.ExplicitRevisit("API", "应用程序接口。");
                Require(p.Select("API", new[] {Candidate("API", "应用程序接口。")}, null, null).Count == 1, "Legacy mastery could not be released");
                p.Feedback("RAG", terms[1].explanation, "wanted");
                Require(p.Select(text, terms, null, null)[0].text == "RAG", "Wanted term not prioritized");
                undo = p.Feedback("API", terms[0].explanation, "mastered");
                string release = p.NoteQuery("API", terms[0].explanation, "q1", true, true);
                Require(release != null && p.Select(text, terms, null, null).Any(x => x.text == "API"), "Explicit query did not release mastery");
                Require(p.Undo(release) && !p.Select(text, terms, null, null).Any(x => x.text == "API"), "Release undo failed");
                release = p.ExplicitRevisit("API", terms[0].explanation);
                Require(release != null && p.Undo(release), "Successful cached explicit revisit cannot release/undo mastery");
                p.NoteQuery("API", terms[0].explanation, "q2", true, true);
                p.ReportWrong("q2"); Require(store.Find("api", TermPersonalizer.Meaning(terms[0].explanation)).choice == "mastered", "Wrong explanation retained inferred mastery release");
                p.NoteQuery("MoE", terms[2].explanation, "q3", true, true);
                var before = store.Find("moe", TermPersonalizer.Meaning(terms[2].explanation));
                p.NoteQuery("MoE", terms[2].explanation, "q3", true, true);
                p.NoteQuery("MoE", terms[2].explanation, "failure", false, true);
                Require(store.Find("moe", TermPersonalizer.Meaning(terms[2].explanation)).demand == before.demand, "Retry/failure accumulated demand");
                p.ReportWrong("q3"); Require(store.Find("moe", TermPersonalizer.Meaning(terms[2].explanation)) == null, "Wrong explanation left new demand record");
                Require(!TermPersonalizer.ValidOccurrence("GPT and APIFoo", "PT") && !TermPersonalizer.ValidOccurrence("APIFoo", "API"), "Illegal source span accepted");
                var skip = new HashSet<string> { "rag" }; Require(!p.Select(text, terms, skip, null).Any(x => x.text == "RAG"), "Current-message skip ignored");
                Require(p.Select(text, terms, null, null).Any(x => x.text == "RAG"), "Skip persisted across messages");
                p.Feedback("MoE", terms[2].explanation, "less"); p.NoteQuery("MoE", terms[2].explanation, "q4", true, true);
                Require(!p.Select(text, terms, null, null).Any(x => x.text == "MoE"), "Query released explicit permanent less choice");
                string replaceLess = p.Feedback("MoE", terms[2].explanation, "wanted");
                Require(p.Select(text, terms, null, null)[0].text == "MoE", "New explicit wanted choice did not replace always-less");
                Require(p.Undo(replaceLess) && !p.Select(text, terms, null, null).Any(x => x.text == "MoE"), "Undo failed to restore replaced always-less");
                var snapshot = store.Snapshot(); p.SetMode(TermPreferenceMode.Off);
                p.NoteQuery("new", "新的含义", "off2", true, true);
                Require(p.Select(text, terms, null, null).Count == 3 && store.Snapshot().Count == snapshot.Count, "Off still applied or collected preferences");
            }
        }
        private static void Storage(string root)
        {
            string path = Path.Combine(root, "preferences.json");
            using (var store = new TermPreferenceStore(path)) {
                var p = new TermPersonalizer(store); p.SetMode(TermPreferenceMode.Session);
                string token = p.Feedback("API", "应用程序接口", "mastered"); p.Undo(token); p.Clear(); store.Flush(800);
                Require(!File.Exists(path), "Session wrote concept data");
                p.SetMode(TermPreferenceMode.Local); p.Feedback("API", "应用程序接口", "mastered");
                Require(store.Flush(2000) && File.Exists(path), "Opted-in preferences not durable");
                string json = File.ReadAllText(path); Require(json.Contains("api") && !json.Contains("应用程序接口"), "Stored definition leaked");
                p.SetMode(TermPreferenceMode.Session); token = p.Feedback("RAG", "检索增强生成", "wanted"); p.Undo(token); p.Clear(); store.Flush(800);
                Require(File.ReadAllText(path) == json, "Session changed earlier saved preferences");
            }
            using (var loaded = new TermPreferenceStore(path)) Require(loaded.Snapshot().Count == 1 && !loaded.LoadFailed, "Restart lost stored preference");
            using (var store = new TermPreferenceStore(path)) {
                var p = new TermPersonalizer(store); p.SetMode(TermPreferenceMode.Session);
                p.Feedback("RAG", "检索增强生成", "wanted"); p.SetMode(TermPreferenceMode.Off);
                p.Remove(store.Find("api", TermPersonalizer.Meaning("应用程序接口")));
                string undo = p.LastUndo; Require(store.Flush(2000), "Off management did not save intentional removal");
                string json = File.ReadAllText(path);
                Require(!json.Contains("api") && !json.Contains("rag"), "Off management promoted unconsented session choices");
                Require(p.Undo(undo) && store.Flush(2000) && File.ReadAllText(path).Contains("api") && !File.ReadAllText(path).Contains("rag"), "Off management undo promoted session choices or lost saved data");
                p.Clear(); string restore = p.LastUndo;
                Require(store.Flush(2000) && !File.ReadAllText(path).Contains("api"), "Off clear retained saved preferences");
                Require(p.Undo(restore) && store.Flush(2000) && File.ReadAllText(path).Contains("api") && !File.ReadAllText(path).Contains("rag"), "Off clear undo persisted session choices");
            }
            File.WriteAllText(path, "{damaged");
            using (var damaged = new TermPreferenceStore(path)) {
                var p = new TermPersonalizer(damaged); p.SetMode(TermPreferenceMode.Local); p.Feedback("RAG", "检索增强生成", "wanted"); p.Clear(); damaged.Flush(800);
                Require(damaged.LoadFailed && p.Mode == TermPreferenceMode.Session && File.ReadAllText(path) == "{damaged", "Corrupt original was overwritten");
            }
            string lockedPath = Path.Combine(root, "locked.json"); File.WriteAllText(lockedPath, "{\"version\":1,\"entries\":[]}");
            using (var store = new TermPreferenceStore(lockedPath)) {
                var p = new TermPersonalizer(store); p.SetMode(TermPreferenceMode.Local);
                using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    p.Feedback("RAG", "检索增强生成", "wanted"); store.Flush(2000);
                    Require(store.WriteFailed && p.Mode == TermPreferenceMode.Session && store.Snapshot().Count == 1, "Write failure did not retain visible session state");
                }
                Require(File.ReadAllText(lockedPath).Contains("\"entries\":[]"), "Locked file replaced");
            }
        }
        private static void Interaction()
        {
            using (var store = new TermPreferenceStore(null))
            {
                var p = new TermPersonalizer(store); p.SetMode(TermPreferenceMode.Session);
                int analysisCalls = 0, queryCalls = 0;
                const string text = "我们用 API 和 RAG。";
                var api = Candidate("API", "应用程序接口。");
                using (var form = new SelectionAnalysisForm(null, null,
                    (term, context, detail) => { queryCalls++; return new LookupResponse { lookup_mode = "model", explanation = "应用程序接口。" }; },
                    (value, a, b) => { analysisCalls++; return new SelectionAnalysisResponse { ok = true, analysis_mode = "model", display_text = value,
                        explanation = "讨论技术方案。", terms = new List<SelectionTerm> { api, Candidate("RAG", "检索增强生成。") } }; }, p))
                {
                    form.OpenText(text, true, "accessibility", "qq", false); Wait((Task)Call(form, "RunAnalysis", false));
                    Wait((Task)Call(form, "ShowTerm", api)); Call(form, "ApplyPreferenceFeedback", "mastered"); Call(form, "ShowSentenceView");
                    Require(!Field<List<Tuple<int,int,SelectionTerm>>>(form,"linkedTerms").Any(x => x.Item3.text == "API"), "Actual source renderer ignored mastery");
                    Require(analysisCalls == 1, "Feedback reranking sent a model request");
                    // Re-render the same cached candidates; RunAnalysis is an explicit
                    // request and legitimately invokes the supplied service delegate.
                    Call(form, "RenderTermsSafely", new List<SelectionTerm> { api, Candidate("RAG", "检索增强生成。") });
                    Require(analysisCalls == 1 && !Field<List<Tuple<int,int,SelectionTerm>>>(form,"linkedTerms").Any(x => x.Item3.text == "API"), "Cached candidates ignored current preferences");
                    Wait((Task)Call(form, "ShowSelectedTerm", Candidate("API", null)));
                    Require(queryCalls == 0 && store.Find("api", TermPersonalizer.Meaning(api.explanation)).choice == "neutral", "Cache revisit did not release mastery locally");
                    Require(Field<Button>(form,"preferenceButton").Visible && Field<Label>(form,"preferenceNotice").Visible,
                        "Word feedback controls are not visible");
                    if (Environment.GetEnvironmentVariable("P1_PREVIEW") == "1") {
                        Call(form, "ApplyPreferenceFeedback", "wanted"); Application.DoEvents();
                        using (var preview = new System.Drawing.Bitmap(form.Width, form.Height)) {
                            form.DrawToBitmap(preview, new System.Drawing.Rectangle(0,0,form.Width,form.Height));
                            preview.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"p1-word-preview.png"));
                        }
                    }
                    Call(form, "ApplyPreferenceFeedback", "skip"); Call(form, "ShowSentenceView");
                    Require(!Field<List<Tuple<int,int,SelectionTerm>>>(form,"linkedTerms").Any(x => x.Item3.text == "API"), "Transient skip not reflected in renderer");
                    p.SetMode(TermPreferenceMode.Off);
                    Require(Field<List<Tuple<int,int,SelectionTerm>>>(form,"linkedTerms").Any(x => x.Item3.text == "API"), "Turning off did not restore general annotations");
                    form.Close();
                }
                using (var manual = new ManualLookupForm(null, (term, refresh) => new LookupResponse { lookup_mode="local_fallback", explanation="failure" }, p)) {
                    p.SetMode(TermPreferenceMode.Session); int before = store.Snapshot().Count;
                    Field<TextBox>(manual,"query").Text="failed"; manual.Show();
                    // Reproduce a missing context: response, error and release must
                    // marshal explicitly, not rely on await capturing a UI context.
                    var prior = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(null);
                    Task pending = (Task)Call(manual,"RunLookup",false);
                    SynchronizationContext.SetSynchronizationContext(prior); Wait(pending);
                    Require(store.Snapshot().Count == before, "Manual failure entered learning");
                    manual.Close();
                }
                p.SetMode(TermPreferenceMode.Off);
                using (var manager = new TermPreferenceForm(p, p.SetMode)) {
                    manager.Show(); Application.DoEvents();
                    var picker=Field<ComboBox>(manager,"mode");
                    Require(picker.SelectedIndex == 0 && picker.Items.Count == 3, "Manager does not start off or offer session/local modes");
                    if (Environment.GetEnvironmentVariable("P1_PREVIEW") == "1") using (var preview = new System.Drawing.Bitmap(manager.Width, manager.Height)) {
                        manager.DrawToBitmap(preview, new System.Drawing.Rectangle(0,0,manager.Width,manager.Height));
                        preview.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"p1-manager-preview.png"));
                    }
                    manager.Close();
                }
            }
        }
        private static void CapacityAndLatency()
        {
            using (var store = new TermPreferenceStore(null))
            {
                var p = new TermPersonalizer(store); p.SetMode(TermPreferenceMode.Session);
                for (int i=0;i<1000;i++) Require(p.Feedback("T"+i,"definition "+i,"wanted") != null,"Capacity filled too early");
                Require(p.Feedback("overflow","new definition","wanted") == null && store.Snapshot().Count == 1000, "Explicit preference silently evicted");
                var terms = Enumerable.Range(0,8).Select(i=>Candidate("T"+i,"definition "+i)).ToList(); string passage=String.Join(" ",terms.Select(x=>x.text));
                for(int i=0;i<3;i++) p.Feedback("T"+i,"definition "+i,"mastered");
                Require(p.Select(passage,terms,null,null).Select(x=>x.text).SequenceEqual(new[]{"T3","T4","T5","T6","T7"}),
                    "Later unknown candidates did not fill five visible slots");
                var times = new List<double>();
                for(int i=0;i<320;i++) {var clock=Stopwatch.StartNew();var selected=p.Select(passage,terms,null,null);clock.Stop();Require(selected.Count==5,"Display cap exceeded");if(i>=20)times.Add(clock.Elapsed.TotalMilliseconds);}
                times.Sort();double p95=times[(int)(times.Count*0.95)-1];Require(p95<=10,"1000-preference ranking P95 exceeded 10ms: "+p95);
                Console.WriteLine("Local rank P95="+p95.ToString("F3")+"ms, 1000 entries, 8 source candidates; synthetic benchmark");
            }
        }
    }
}
