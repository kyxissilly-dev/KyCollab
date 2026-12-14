using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace KyCollab {
internal static partial class Room {
    // Scene records describe where edits belong. They never control another editor's tabs.
    static readonly Dictionary<string,string> openScenes=new Dictionary<string,string>();
    static readonly Dictionary<string,string> roomScenes=new Dictionary<string,string>();
    static readonly Dictionary<string,string> objectScenes=new Dictionary<string,string>();
    static readonly Dictionary<string,string> ownerOf=new Dictionary<string,string>();
    static void ResetSceneIndex(){
        roomScenes.Clear();objectScenes.Clear();ownerOf.Clear();RefreshOpenScenes();
    }
    static void RefreshOpenScenes(){
        openScenes.Clear();
        for(int i=0;i<SceneManager.sceneCount;i++){
            var scene=SceneManager.GetSceneAt(i);
            if(scene.isLoaded&&!string.IsNullOrEmpty(scene.path)&&!EditorSceneManager.IsPreviewScene(scene))
                openScenes[scene.path]=AssetDatabase.AssetPathToGUID(scene.path);
        }
    }
    static void IndexSceneRecord(string key,byte[] data){
        // Keep ownership through deletions so reopening can also replay tombstones.
        if(data.Length==0)return;
        char kind=key[0];
        if(kind!='g'&&kind!='c'&&kind!='s'&&kind!='x')return;
        string id=key.Substring(2);
        if(kind=='x'&&objectScenes.ContainsKey(id))return;
        using(var reader=Wire.Read(data)){
            string first=reader.Str();
            if(kind=='s'){
                roomScenes[first]=id;
                if(openScenes.TryGetValue(first,out var local)&&local!=id)
                    warning="Scene GUID mismatch. Sync paused for "+first;
            }else if(kind=='c')ownerOf[id]=first;
            else{
                objectScenes[id]=first;
                if(kind=='g'){reader.ReadBoolean();ownerOf[reader.Str()]=id;}
            }
        }
    }
    static bool LocalScene(string path){
        return openScenes.TryGetValue(path,out var guid)&&(!roomScenes.TryGetValue(path,out var remote)||remote==guid);
    }
    static string ScenePathOf(string key){
        if(key[0]=='a'||key[0]=='s')return null;
        int end=key[0]=='p'?key.IndexOf('/',2):-1;
        string id=end>2?key.Substring(2,end-2):key.Substring(2);
        if(id.StartsWith("!env",StringComparison.Ordinal))return AssetDatabase.GUIDToAssetPath(id.Substring(4));
        if(id.StartsWith("!bake",StringComparison.Ordinal))return AssetDatabase.GUIDToAssetPath(id.Substring(5));
        if(ownerOf.TryGetValue(id,out var gameObject))id=gameObject;
        if(objectScenes.TryGetValue(id,out var path))return path;
        if(id.StartsWith("GlobalObjectId_",StringComparison.Ordinal)&&GlobalObjectId.TryParse(id,out var global))
            return AssetDatabase.GUIDToAssetPath(global.assetGUID.ToString());
        return null;
    }
    static bool InLocalScene(string key){
        if(key[0]=='s')return false;
        if(key[0]=='a')return true;
        var path=ScenePathOf(key);
        return path==null||LocalScene(path);
    }
    static bool RemovedFromLoadedScene(string key,HashSet<string> seen){
        if(key[0]=='s'||seen.Contains(key))return false;
        string path=ScenePathOf(key);
        return !string.IsNullOrEmpty(path)&&LocalScene(path);
    }
    static void SceneLayoutChanged(){
        RefreshOpenScenes();
        structure=true;
        // A scan that started with a different set of open scenes cannot infer deletes.
        scan?.Dispose();scan=null;
        foreach(var k in waitingHierarchy.Keys.Where(k=>!InLocalScene(k)).ToArray())HierarchyReady(k);
        foreach(var id in missing.Keys.Where(id=>!InLocalScene("c/"+id)).ToArray())missing.Remove(id);
        foreach(var id in deferred.Keys.Where(id=>!InLocalScene("p/"+id)).ToArray())deferred.Remove(id);
    }
    static void ReplayScene(string path){
        if(!LocalScene(path)||!roomScenes.ContainsKey(path))return;
        foreach(var item in values)
            if(ScenePathOf(item.Key)==path&&!unacked.ContainsKey(item.Key))QueueRecorded(item.Key,item.Value);
        nextHierarchy=retryRefs=0;
    }
}
}
