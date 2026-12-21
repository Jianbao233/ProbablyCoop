using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ProbablyCoop.Core;

// Main-thread ownership of dirtiness. Encoder completions carry a stamp, so
// an old completion cannot clear a newer mutation or a new session's work.
internal sealed class CaptureChangeJournal<TKey> where TKey:class
{
    private sealed class Entry
    {
        internal ulong Version;
        internal readonly HashSet<object> Sources=new HashSet<object>(References.Instance);
    }
    private sealed class References:IEqualityComparer<object>
    {
        internal static readonly References Instance=new References();
        public new bool Equals(object a,object b)=>ReferenceEquals(a,b);
        public int GetHashCode(object value)=>RuntimeHelpers.GetHashCode(value);
    }
    private readonly Dictionary<TKey,Entry> entries=new Dictionary<TKey,Entry>(References.Instance);
    // Most tag objects belong to just one item. Allocate a set only for
    // shared sources (including parent/child relationships).
    private readonly struct Owners
    {
        private readonly TKey single;
        private readonly HashSet<TKey> shared;
        internal Owners(TKey owner) { single=owner; shared=null; }
        private Owners(HashSet<TKey> set) { single=null; shared=set; }
        internal Owners Add(TKey key)
        {
            if(shared==null) return new Owners(new HashSet<TKey>(References.Instance){single,key});
            shared.Add(key);
            return this;
        }
        internal bool RemoveAndEmpty(TKey key)
        {
            if(shared==null) return ReferenceEquals(single,key);
            shared.Remove(key);
            return shared.Count==0;
        }
        internal void AppendTo(List<TKey> target)
        {
            if(shared==null) target.Add(single);
            else target.AddRange(shared);
        }
    }
    private readonly Dictionary<object,Owners> owners=new Dictionary<object,Owners>(References.Instance);
    private readonly List<TKey> propagation=new List<TKey>();
    private ulong serial;
    internal int Count=>entries.Count;
    internal int SourceCount=>owners.Count;
    internal ulong Version(TKey key)
    {
        if(!entries.TryGetValue(key,out var entry)) entries.Add(key,entry=new Entry {Version=++serial});
        return entry.Version;
    }
    internal bool IsCurrent(TKey key,ulong version)=>entries.TryGetValue(key,out var entry) && entry.Version==version;
    internal bool Tracks(object source)=>source!=null && owners.ContainsKey(source);
    internal void Observe(TKey key,object source)
    {
        if(source==null) return;
        if(!entries.TryGetValue(key,out var entry)) entries.Add(key,entry=new Entry {Version=++serial});
        if(!entry.Sources.Add(source)) return;
        owners[source]=owners.TryGetValue(source,out var list) ? list.Add(key) : new Owners(key);
    }
    internal bool Changed(object source)
    {
        if(source==null || !owners.TryGetValue(source,out var list)) return false;
        ulong stamp=++serial;
        list.AppendTo(propagation);
        for(int i=0;i<propagation.Count;i++)
        {
            var key=propagation[i]; var entry=entries[key];
            if(entry.Version==stamp) continue;
            entry.Version=stamp;
            if(owners.TryGetValue(key,out var parents)) parents.AppendTo(propagation);
        }
        propagation.Clear();
        return true;
    }
    internal void InvalidateAll()
    { foreach(var entry in entries.Values) entry.Version=++serial; }
    internal void Forget(TKey key)
    {
        if(!entries.TryGetValue(key,out var entry)) return;
        Detach(entry,key);
        entries.Remove(key);
    }
    private void Detach(Entry entry,TKey entryKey)
    {
        foreach(var source in entry.Sources)
            if(owners.TryGetValue(source,out var list) && list.RemoveAndEmpty(entryKey)) owners.Remove(source);
    }
    internal void Recapture(TKey key)
    {
        if(!entries.TryGetValue(key,out var entry)) { Version(key); return; }
        Detach(entry,key);
        entry.Sources.Clear();
        entry.Version=++serial;
    }
    internal void Clear() { entries.Clear(); owners.Clear(); propagation.Clear(); ++serial; }
}
