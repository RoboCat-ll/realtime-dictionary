using System;
namespace SemanticOverlay.NativeHost
{
    // P0 identity/outcome only. No concept history is persisted or inferred.
    internal sealed class TermQueryEvent
    {
        internal string OperationId, Source, Outcome, Mode;
        internal int Attempt;
        internal bool EvidenceEligible, CacheHit;
    }
    internal sealed class TermQueryOperation
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly string Source;
        private readonly bool sourceVerified;
        private readonly Action<TermQueryEvent> record;
        private readonly object gate = new object();
        private int attempt;
        private bool complete = true, retired, signaled;
        internal bool EvidenceSignaled { get { lock (gate) return signaled; } }
        internal TermQueryOperation(string source, bool verified, Action<TermQueryEvent> callback)
        { Source=source;sourceVerified=verified;record=callback; }
        internal int BeginAttempt()
        {
            lock(gate){ if(retired) return -1; complete=false; return ++attempt; }
        }
        internal void Complete(int token, string outcome, string mode, bool cacheHit,
            bool demandSignalAllowed = true)
        {
            TermQueryEvent item;
            lock(gate)
            {
                if(retired || complete || token!=attempt || token<1) return;
                complete=true;
                bool eligible=demandSignalAllowed && outcome=="success" && sourceVerified && !signaled &&
                    (mode=="model" || mode=="local_glossary" || mode=="local_shortcut" || mode=="inline");
                if(eligible)signaled=true;
                item=new TermQueryEvent {OperationId=Id,Source=Source,Attempt=token,
                    Outcome=outcome,Mode=mode,CacheHit=cacheHit,EvidenceEligible=eligible};
            }
            if(record!=null)record(item);
        }
        internal void Retire(string outcome="cancelled")
        {
            TermQueryEvent item=null;
            lock(gate) {
                if(retired)return;
                retired=true;
                if(!complete && attempt>0) {
                    complete=true;
                    item=new TermQueryEvent {OperationId=Id,Source=Source,Attempt=attempt,
                        Outcome=outcome,Mode="none",EvidenceEligible=false};
                }
            }
            if(item!=null && record!=null)record(item);
        }
        internal static bool Reliable(LookupResponse response)
        {
            return response!=null && String.IsNullOrWhiteSpace(response.error) &&
                !String.IsNullOrWhiteSpace(response.explanation) &&
                (response.lookup_mode=="model" || response.lookup_mode=="local_glossary" ||
                 response.lookup_mode=="local_shortcut");
        }
    }
}
