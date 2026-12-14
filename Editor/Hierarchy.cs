using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace KyCollab {
internal static partial class Room {
    static readonly Dictionary<string,byte[]> waitingHierarchy=new Dictionary<string,byte[]>();
    static readonly HashSet<string> createdHierarchy=new HashSet<string>();
    internal static int PendingHierarchy=>waitingHierarchy.Count;
    static readonly HashSet<string> retryingCreation=new HashSet<string>();
    static int retryOffset;
    static double nextHierarchy;
    static void ClearHierarchy(){waitingHierarchy.Clear();retryingCreation.Clear();createdHierarchy.Clear();nextHierarchy=0;}
    static void WaitHierarchy(string key,byte[] bytes){
        if(key.StartsWith("g/",StringComparison.Ordinal))retryingCreation.Add(key);
        if(waitingHierarchy.Count<32768||waitingHierarchy.ContainsKey(key))waitingHierarchy[key]=bytes;
        else warning="Too many pending hierarchy changes. Refresh the project copy.";
    }
    static void HierarchyReady(string key){waitingHierarchy.Remove(key);retryingCreation.Remove(key);}
    static void QueueRecorded(string key,byte[] bytes){
        // A local edit awaiting acknowledgement must keep its value.
        if(!pending.ContainsKey(key)&&!incoming.ContainsKey(key))incoming[key]=bytes;
    }
    static void RetryHierarchy(){
        if(Now<nextHierarchy||waitingHierarchy.Count==0)return;
        nextHierarchy=Now+.5;
        // Rotate the retry window so missing assets cannot starve the rest.
        if(retryOffset>=waitingHierarchy.Count)retryOffset=0;
        var chunk=waitingHierarchy.Skip(retryOffset).Take(512).ToArray();
        retryOffset+=chunk.Length;
        foreach(var item in chunk){
            waitingHierarchy.Remove(item.Key);
            if(values.TryGetValue(item.Key,out var latest)&&ReferenceEquals(latest,item.Value))QueueRecorded(item.Key,latest);
        }
    }
    static void ReplayObject(string id){createdHierarchy.Add(id);nextHierarchy=0;}
    static void ReplayCreatedObjects(){
        if(createdHierarchy.Count==0)return;
        var components=new HashSet<string>();
        foreach(var item in values){
            if(!item.Key.StartsWith("c/",StringComparison.Ordinal)||item.Value.Length==0)continue;
            using(var r=Wire.Read(item.Value))if(createdHierarchy.Contains(r.Str())){components.Add(item.Key.Substring(2));QueueRecorded(item.Key,item.Value);}
        }
        foreach(var item in values){
            if((item.Key.StartsWith("x/",StringComparison.Ordinal)||item.Key.StartsWith("t/",StringComparison.Ordinal))&&createdHierarchy.Contains(item.Key.Substring(2)))QueueRecorded(item.Key,item.Value);
            else if(item.Key.StartsWith("p/",StringComparison.Ordinal)){
                int slash=item.Key.IndexOf('/',2);
                if(slash>2){
                    string owner=item.Key.Substring(2,slash-2);
                    if(createdHierarchy.Contains(owner)||components.Contains(owner))QueueRecorded(item.Key,item.Value);
                }
            }else if(item.Key.StartsWith("f/",StringComparison.Ordinal)&&components.Contains(item.Key.Substring(2)))QueueRecorded(item.Key,item.Value);
        }
        createdHierarchy.Clear();
    }
    static void HierarchyImported(string path){
        if(!Active)return;
        // The pending queue reads current records rather than replaying an obsolete edit.
        nextHierarchy=0;
        bool prefab=path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)||AssetImporter.GetAtPath(path) is ModelImporter;
        if(!prefab)return;
        foreach(var item in values){
            if(!item.Key.StartsWith("g/",StringComparison.Ordinal)||item.Value.Length==0)continue;
            string id=item.Key.Substring(2);
            var go=Identity.Find(id) as GameObject;
            if(!go)continue;
            for(var t=go.transform;t;t=t.parent){
                if(!PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)||PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject)!=path)continue;
                QueueRecorded(item.Key,item.Value);ReplayObject(id);break;
            }
        }
        // Reimport can reconstruct a component and clear its overrides. Restore recorded
        // remote overrides while keeping edits already queued by this user.
        ReplayCreatedObjects();
    }
}
}
