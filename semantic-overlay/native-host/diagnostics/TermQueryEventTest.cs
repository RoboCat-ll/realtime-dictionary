using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace SemanticOverlay.NativeHost {
 internal static class TermQueryEventTest {
  static void Require(bool yes,string message){if(!yes)throw new Exception(message);}
  static T F<T>(object o,string name){return (T)o.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o);}
  static void Set(object o,string name,object value){o.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(o,value);}
  static Task Call(object o,string name,params object[] args){return (Task)o.GetType().GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(o,args);}
  static void Wait(Task task){var deadline=DateTime.UtcNow.AddSeconds(4);while(!task.IsCompleted){Application.DoEvents();Thread.Sleep(5);if(DateTime.UtcNow>deadline)throw new Exception("UI wait timed out");}task.GetAwaiter().GetResult();Application.DoEvents();}
  [STAThread]static int Main(){
   if(Array.IndexOf(Environment.GetCommandLineArgs(),"--inspect-storage")>=0) {
    Console.WriteLine(new UsageMetricsStore().GetStorageReceipt());return 0;
   }
   NativeMethods.SetProcessDPIAware();Application.EnableVisualStyles();ServiceManager.DisableFloatSizeRestoreForDiagnostics=true;
   try {
    var events=new List<TermQueryEvent>();var operation=new TermQueryOperation("selected_word",true,events.Add);
    int a=operation.BeginAttempt();operation.Complete(a,"failed","local_fallback",false);int b=operation.BeginAttempt();
    operation.Complete(a,"success","model",false);Require(events.Count==1,"Stale attempt recorded");
    operation.Complete(b,"success","model",false);operation.Complete(b,"success","model",false);
    int c=operation.BeginAttempt();operation.Complete(c,"success","model",true);
    Require(events.Count==3 && events[1].EvidenceEligible && !events[2].EvidenceEligible && events[0].OperationId==events[2].OperationId,"Retry identity/once-only evidence broken");
    var cancelled=new TermQueryOperation("active_lookup",true,events.Add);a=cancelled.BeginAttempt();cancelled.Retire();cancelled.Complete(a,"success","model",false);
    Require(!events[3].EvidenceEligible && events[3].Outcome=="cancelled" && cancelled.BeginAttempt()==-1,"Cancelled query learned");
    var ocr=new TermQueryOperation("selected_word",false,events.Add);a=ocr.BeginAttempt();ocr.Complete(a,"success","model",false);
    Require(!events[4].EvidenceEligible,"Unconfirmed OCR learned");
    Require(!TermQueryOperation.Reliable(new LookupResponse {lookup_mode="model",explanation="answer",error="failed"}),"Response error accepted");
    var firstCached=new TermQueryOperation("selected_word",true,events.Add);
    a=firstCached.BeginAttempt();firstCached.Complete(a,"success","model",true);
    Require(events[5].EvidenceEligible,"First genuine lookup served by service cache lost evidence");
    int calls=0;bool fail=true;ManualResetEvent block=null;events.Clear();
    using(var form=new SelectionAnalysisForm(null,null,(term,context,detail)=>{
     calls++;if(block!=null)block.WaitOne();return new LookupResponse {lookup_mode=fail?"local_fallback":"model",explanation=fail?"failure":"可靠解释"};
    })) {
     form.QueryEventObserver=events.Add;Set(form,"textSource","accessibility");Set(form,"passageText","我们研究RAG和API。");form.Show();
     Wait(Call(form,"ShowSelectedTerm",new SelectionTerm {text="RAG"}));Require(events.Count==1 && !events[0].EvidenceEligible,"Failure learned");
     fail=false;Wait(Call(form,"ToggleTermDetails"));Require(events.Count==2 && events[0].OperationId==events[1].OperationId && events[1].EvidenceEligible,"Retry not same intent");
     string firstId=events[1].OperationId;
     Wait(Call(form,"ShowSelectedTerm",new SelectionTerm {text="RAG"}));Require(calls==2 && events.Count==3 && events[2].CacheHit && events[2].OperationId!=firstId,"Cached visit not recorded locally");
     Require(!events[2].EvidenceEligible,"Same-message answer readback added demand evidence");
     using(var signal=new ManualResetEvent(false)){
      block=signal;Task pending=Call(form,"ShowSelectedTerm",new SelectionTerm {text="API"});
      // A source edit must retire the operation before a late response is delivered.
      F<TextBox>(form,"source").Text="用户改了原文。";signal.Set();Wait(pending);block=null;
      Require(events.Count==4 && events[3].Outcome=="edited" && !events[3].EvidenceEligible,"Late edited query learned");
     }
     Wait(Call(form,"ShowSelectedTerm",new SelectionTerm {text="inline",explanation="已提供的释义"}));
     Wait(Call(form,"ShowSelectedTerm",new SelectionTerm {text="inline",explanation="已提供的释义"}));
     Require(events.Count==6 && events[4].EvidenceEligible && !events[5].EvidenceEligible,
         "Inline answer readback added demand evidence");
    }
    events.Clear();fail=true;
    using(var manual=new ManualLookupForm(null,(term,refresh)=>new LookupResponse {lookup_mode=fail?"local_fallback":"model",explanation="answer"})){
     manual.QueryEventObserver=events.Add;manual.Show();F<TextBox>(manual,"query").Text="RAG";
     Wait(Call(manual,"RunLookup",false));fail=false;Wait(Call(manual,"RunLookup",true));
     Require(events.Count==2 && !events[0].EvidenceEligible && events[1].EvidenceEligible && events[0].OperationId==events[1].OperationId,"Manual failure/retry identity broken");
    }
    string temp=Path.Combine(Path.GetTempPath(),"term-events-"+Guid.NewGuid().ToString("N")+".jsonl");
    try {var metrics=new UsageMetricsStore(temp);metrics.RecordTermQuery(events[1]);string json=File.ReadAllText(temp);
      Require(json.Contains("term_query_completed") && !json.Contains("RAG") && !json.Contains("answer") && !json.Contains("concept"),"Term/context leaked into anonymous usage");
      var parser=new System.Web.Script.Serialization.JavaScriptSerializer();
      var receipt=parser.Deserialize<Dictionary<string,object>>(metrics.GetStorageReceipt());
      Require((string)receipt["state"]=="readable" && (string)receipt["last_term_operation_id"]==events[1].OperationId &&
          receipt.ContainsKey("resolved_path") && Convert.ToInt64(receipt["bytes"])==new FileInfo(temp).Length,
          "Read-only storage receipt did not identify the actual file and saved event");
      string privateContent="private sentence and answer";
      File.AppendAllText(temp,"\n{broken\n{\"event_name\":\"term_query_completed\",\"operation_id\":\""+privateContent+"\"}\n");
      string redactedReceipt=metrics.GetStorageReceipt();
      Require(!redactedReceipt.Contains(privateContent) && redactedReceipt.Contains(events[1].OperationId),
          "Storage receipt leaked invalid identifier or failed to skip malformed records");
      File.AppendAllText(temp,new string('x',20000));
      Require(!metrics.GetStorageReceipt().Contains(privateContent),"Bounded receipt exposed oversized tail");
    }finally{if(File.Exists(temp))File.Delete(temp);}
    // A directory is an invalid file destination: deterministic write failure
    // without changing any user's file, ACL, encryption or environment.
    var unavailable=new UsageMetricsStore(Path.GetTempPath());
    string directoryReceipt=unavailable.GetStorageReceipt();
    var directoryStatus=new System.Web.Script.Serialization.JavaScriptSerializer()
        .Deserialize<Dictionary<string,object>>(directoryReceipt);
    Require((string)directoryStatus["state"]!="readable","Invalid storage path was reported readable");
    string serialized;
    Require(!unavailable.RecordTermQuery(events[1],out serialized) && unavailable.FailedWrites==1,
        "Write failure not reported");
    Require(unavailable.RecentTermQueryEvents().Length==1 && serialized.Contains("operation_id") &&
        !serialized.Contains("RAG"),"Failed write lost anonymous session event");
    for(int i=0;i<300;i++) unavailable.RecordTermQuery(events[1]);
    Require(unavailable.RecentTermQueryEvents().Length==256,"Session journal unbounded");
    Console.WriteLine("PASS: intent/retry/once-only/stale/cancel/OCR/error/cache/manual/UI delivery/privacy/bounded write-failure fallback; no model or real preferences");return 0;
   }catch(Exception e){Console.WriteLine(e.GetType().FullName+": "+e.Message);return 1;}
  }
 }
}



