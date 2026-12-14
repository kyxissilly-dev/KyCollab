using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace KyCollab {
internal static partial class Identity {
    internal static bool live;
    static readonly Dictionary<string,Object> objects=new Dictionary<string,Object>();
    static readonly Dictionary<int,string> ids=new Dictionary<int,string>();
    static readonly Dictionary<string,string> aliases=new Dictionary<string,string>();
    const string PathName="Library/KyCollab.ids";
    internal static void Init(){
        Id=Key;Find=Lookup;
        if(File.Exists(PathName))foreach(var line in File.ReadLines(PathName)){
            var a=line.Split('|');if(a.Length==2)aliases[a[0]]=a[1];
        }
        EditorSceneManager.sceneSaved+=s=>{if(Room.Active&&!Room.InPlay)Save();};
        AssemblyReloadEvents.beforeAssemblyReload+=()=>{if(Room.Active&&!Room.InPlay)Save();};
    }
    internal static void RestoreEditorObjects(){
        objects.Clear();ids.Clear();Resume();
    }
    internal static void Save(){
        var saved=objects.Where(p=>p.Value&&(p.Value is GameObject||p.Value is Component)&&!EditorUtility.IsPersistent(p.Value)).ToArray();
        var globals=new GlobalObjectId[saved.Length];
        GlobalObjectId.GetGlobalObjectIdsSlow(saved.Select(p=>p.Value).ToArray(),globals);
        var live=new List<string>(saved.Length);
        for(int i=0;i<saved.Length;i++){
            var item=saved[i];var g=globals[i];
            if(g.targetObjectId!=0&&item.Key!=g.ToString())aliases[g.ToString()]=item.Key;
            live.Add(item.Value.GetInstanceID()+"|"+item.Key);
        }
        SessionState.SetString("KyCollab.live",string.Join("\n",live));
        File.WriteAllLines(PathName,aliases.Select(k=>k.Key+"|"+k.Value));
    }
    internal static void Resume(){
        foreach(string line in SessionState.GetString("KyCollab.live","").Split('\n')){
            var a=line.Split('|');if(a.Length!=2||!int.TryParse(a[0],out int id))continue;
            var o=EditorUtility.InstanceIDToObject(id);if(o)Bind(a[1],o);
        }
    }
    internal static void BeginRoom(string code){
        const string marker="Library/KyCollab.room";
        if(File.Exists(marker)&&File.ReadAllText(marker)==code)return;
        // A fresh host starts with IDs from the saved scene, never aliases from the previous room.
        objects.Clear();ids.Clear();aliases.Clear();
        SessionState.EraseString("KyCollab.live");
        File.WriteAllText(PathName,"");
        File.WriteAllText(marker,code);
    }
    internal static bool BoundElsewhere(Object o,string id){
        return o&&ids.TryGetValue(o.GetInstanceID(),out var bound)&&bound!=id
            &&objects.TryGetValue(bound,out var liveObject)&&liveObject==o;
    }
    internal static void Bind(string key,Object o){
        if(!o)return;
        objects[key]=o;ids[o.GetInstanceID()]=key;
    }
    static string Key(Object o){
        if(!o)return "";
        if(ids.TryGetValue(o.GetInstanceID(),out var key)&&objects.TryGetValue(key,out var known)&&known==o)return key;
        var g=GlobalObjectId.GetGlobalObjectIdSlow(o);
        key=g.ToString();
        if(aliases.TryGetValue(key,out string alias))key=alias;
        else if(g.targetObjectId==0||(live&&!EditorUtility.IsPersistent(o)&&(o is GameObject||o is Component)))key=Guid.NewGuid().ToString("N");
        Bind(key,o);return key;
    }
    static Object Lookup(string key){
        if(string.IsNullOrEmpty(key))return null;
        if(objects.TryGetValue(key,out var o)&&o)return o;
        if(!GlobalObjectId.TryParse(key,out var g))return null;
        o=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(g);if(o&&ids.TryGetValue(o.GetInstanceID(),out var owner)&&owner!=key)return null;
        if(o)Bind(key,o);return o;
    }
}
internal static partial class Room {
    static readonly Dictionary<string,byte[]> values=new Dictionary<string,byte[]>(), pending=new Dictionary<string,byte[]>(), incoming=new Dictionary<string,byte[]>();
    static readonly Dictionary<string,uint> revisions=new Dictionary<string,uint>();
    static readonly HashSet<string> visible=new HashSet<string>();
    static readonly HashSet<int> dirty=new HashSet<int>();
    static readonly Queue<int> dirtyQueue=new Queue<int>();
    static void MarkChanged(int id){if(dirty.Add(id))dirtyQueue.Enqueue(id);}
    static bool Recorded(string key)=>values.TryGetValue(key,out var record)&&record.Length>0;
    static bool structure,applying;
    static IEnumerator<bool> seeding,scan,applicator;
    static bool completing,fullScan;
    static int applyingCount;
    internal static int Backlog=>incoming.Count+applyingCount;
    static bool BusyApplying=>applicator!=null||incoming.Count>0;
    static readonly List<Component> scanComponents=new List<Component>();
    static bool initial;
    static readonly Dictionary<string,byte[]> deferred=new Dictionary<string,byte[]>();
    static double retryRefs;
    static int nextRef;
    static readonly byte[] empty=Array.Empty<byte>();
    static partial void Components(GameObject go,string id,HashSet<string> seen);
    static partial void Changed(Object o);
    static partial void ApplyDetails(string kind,string id,byte[] bytes);
    static partial void Remember(string key,byte[] before,byte[] after,uint revision,bool local);
    static partial void More();
    static partial void ClearMore();
    static partial void AssetTick();
    static partial void Setup(){
        Identity.Init();if(!InPlay)Identity.Resume();
        Lightmapping.bakeCompleted+=BakeFinished;
        EditorSceneManager.activeSceneChangedInEditMode+=(a,b)=>{nextEnvironment=0;retryRefs=0;};
        AssemblyReloadEvents.beforeAssemblyReload+=SaveUploads;
        EditorApplication.hierarchyChanged+=()=>{if(Active&&!InPlay)structure=true;};
        ObjectChangeEvents.changesPublished+=Changes;
        Undo.undoRedoPerformed+=()=>{if(Active&&!InPlay)structure=rescan=true;};
        EditorSceneManager.sceneOpened+=(s,m)=>{
            if(InPlay)return;
            structure=true;
            if(!Active||!s.isLoaded||EditorSceneManager.IsPreviewScene(s))return;
            bool saved=Identity.live;
            try{
                Identity.live=false;
                foreach(var root in s.GetRootGameObjects())foreach(var t in root.GetComponentsInChildren<Transform>(true)){
                    Identity.Id(t.gameObject);foreach(var c in t.GetComponents<Component>())if(c)Identity.Id(c);
                }
            }finally{Identity.live=saved;}
        };
        EditorSceneManager.sceneClosed+=s=>{if(Active&&!InPlay)structure=true;};
    }
    static void Changes(ref ObjectChangeEventStream stream){
        if(!Active||InPlay||applying)return;
        for(int i=0;i<stream.length;i++){
            switch(stream.GetEventType(i)){
                case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(i,out var data);MarkChanged(data.instanceId);break;
                case ObjectChangeKind.UpdatePrefabInstances:structure=true;rescan=true;break;
                case ObjectChangeKind.ChangeAssetObjectProperties:
                    stream.GetChangeAssetObjectPropertiesEvent(i,out var assetEdit);AssetEdited(assetEdit.instanceId);break;
                default:structure=true;break;
            }
        }
    }
    static partial void ResetSync(){
        seeding?.Dispose();scan?.Dispose();applicator?.Dispose();
        seeding=scan=applicator=null;applyingCount=0;initial=completing=structure=rescan=fullScan=false;
        scanComponents.Clear();unacked.Clear();sent.Clear();deferred.Clear();ClearHierarchy();Identity.live=false;values.Clear();pending.Clear();revisions.Clear();incoming.Clear();visible.Clear();dirty.Clear();dirtyQueue.Clear();ClearMore();
    }
    static bool EqualBytes(byte[] a,byte[] b){
        if(ReferenceEquals(a,b))return true;
        if(a.Length!=b.Length)return false;
        return new ReadOnlySpan<byte>(a).SequenceEqual(b);
    }
    static void Put(string key,byte[] value){
        if(values.TryGetValue(key,out var prev)&&EqualBytes(prev,value))return;
        values[key]=pending[key]=value;
    }
    static readonly Dictionary<string,int> unacked=new Dictionary<string,int>();
    static readonly List<string> sent=new List<string>();
    static void Flush(){
        if(pending.Count==0||link.Congested)return;
        sent.Clear();
        using(var m=new MemoryStream())using(var w=new BinaryWriter(m)){
            w.Write((byte)7);
            foreach(var kv in pending){
                if(m.Length>1&&m.Length+kv.Value.Length>512*1024){link.Send(m.ToArray());m.SetLength(0);m.Position=0;w.Write((byte)7);}
                if(link.Congested)break;
                sent.Add(kv.Key);
                unacked.TryGetValue(kv.Key,out int count);unacked[kv.Key]=count+1;
                w.Str(kv.Key);w.Blob(kv.Value);revisions.TryGetValue(kv.Key,out uint rev);w.Write(rev);w.Write(0);
            }
            if(m.Length>1)link.Send(m.ToArray());
        }
        if(debug)Debug.Log("KyCollab sent "+sent.Count+" changes "+string.Join(", ",sent.Take(12)));
        foreach(var key in sent)pending.Remove(key);sent.Clear();
    }
    static partial void Seed(){initial=true;CaptureEnvironment();seeding=Walk();}
    static void AdvanceSeed(){
        if(link.Congested)return;
        if(seeding==null)return;
        double until=Now+.005;
        while(Now<until){
            if(!seeding.MoveNext()){
                Flush();if(pending.Count!=0)return;
                seeding.Dispose();seeding=null;initial=false;Identity.live=true;
                link.Send(new byte[]{10});return;
            }
            if(pending.Count>1000){Flush();if(link.Congested)return;}
        }
        Flush();
    }
    static partial void Receive(BinaryReader r){
        while(r.BaseStream.Position<r.BaseStream.Length){
            uint seq=r.ReadUInt32();string who=r.Str();bool conflict=r.ReadInt32()!=0;string key=r.Str();byte[] b=r.Blob();
            if(revisions.TryGetValue(key,out uint old)&&old>=seq)continue;
            revisions[key]=seq;
            if(key.StartsWith("p/",StringComparison.Ordinal))deferred.Remove(key.Substring(2));
            if(conflict&&ready)warning="Concurrent edit by "+who+" on "+key;
            values.TryGetValue(key,out var prev);
            bool historyAck=waiting!=null&&waiting.key==key&&who==name;
            Remember(key,prev,b,seq,who==name);
            // While local writes are on the ordered socket their acknowledgements
            // will follow this remote write. Do not overwrite the local edit mid-flight.
            if(who==name&&unacked.TryGetValue(key,out int count)){
                if(count==1)unacked.Remove(key);else unacked[key]=count-1;
                if(!historyAck)continue;
            }
            if(ready&&(pending.ContainsKey(key)||unacked.ContainsKey(key)))continue;
            if(!ready||who!=name||historyAck||incoming.ContainsKey(key)){values[key]=incoming[key]=b;}
        }
    }
    static partial void Restore(){Identity.live=true;structure=true;}
    static partial void Sync(){
        if(BusyApplying)return;
        if(deferred.Count>0&&Now>retryRefs){
            retryRefs=Now+1;
            if(nextRef>=deferred.Count)nextRef=0;
            var refs=deferred.Skip(nextRef).Take(256).ToArray();
            nextRef+=refs.Length;
            foreach(var kv in refs){
                deferred.Remove(kv.Key);
                if(values.TryGetValue("p/"+kv.Key,out var latest)&&latest==kv.Value)ApplyDetails("p",kv.Key,kv.Value);
            }
        }
        // New objects are first captured by Walk, including their initial fields.
        // Sending individual deltas earlier would strand them ahead of the creation.
        foreach(var t in Selection.transforms)
            if(t&&Eligible(t.gameObject)&&Recorded("g/"+Identity.Id(t.gameObject)))TransformRecord(t);
        double deadline=Now+.003;
        while(dirtyQueue.Count!=0&&Now<deadline){
            int id=dirtyQueue.Dequeue();dirty.Remove(id);
            Object o=EditorUtility.InstanceIDToObject(id);
            if(o is Component c&&Eligible(c.gameObject)){
                if(c is Transform t){
                    if(!Recorded("g/"+Identity.Id(t.gameObject)))continue;
                    TransformRecord(t);
                }else if(!Recorded("c/"+Identity.Id(c)))continue;
                Changed(c);
            }else if(o is GameObject go&&Eligible(go)&&Recorded("g/"+Identity.Id(go)))Header(go);
        }
        More();ExtendedTick();AssetTick();Flush();
    }
    static bool Eligible(GameObject go)=>go&&go.scene.IsValid()&&go.scene.isLoaded&&!string.IsNullOrEmpty(go.scene.path)&&
        !EditorSceneManager.IsPreviewScene(go.scene)&&(go.hideFlags&HideFlags.DontSaveInEditor)==0;
    // A scan may span frames. Only a stable pass can infer removals.
    static void Scan(){
        if(scan==null){
            if(!structure)return;
            fullScan=rescan;rescan=false;scan=Walk();
        }
        double deadline=Now+.003;
        do{
            if(!scan.MoveNext()){
                scan.Dispose();scan=null;fullScan=false;return;
            }
        }while(Now<deadline);
    }
    static IEnumerator<bool> Walk(){
        structure=false;
        var seen=new HashSet<string>();
        for(int i=0;i<SceneManager.sceneCount;i++){
            var s=SceneManager.GetSceneAt(i);
            if(!s.isLoaded||string.IsNullOrEmpty(s.path)||EditorSceneManager.IsPreviewScene(s))continue;
            var sk="s/"+AssetDatabase.AssetPathToGUID(s.path);
            if(!values.ContainsKey(sk)&&ready&&!initial&&assets)upload.Add(s.path);
            seen.Add(sk);Put(sk,Wire.Pack(w=>w.Str(s.path)));
            foreach(var root in s.GetRootGameObjects())foreach(var t in root?root.GetComponentsInChildren<Transform>(true):Array.Empty<Transform>()){
                if(!t)continue;
                var go=t.gameObject;if(!Eligible(go))continue;
                var id=Identity.Id(go);var key="g/"+id;seen.Add(key);
                if(!visible.Contains(key)||!values.TryGetValue(key,out var existing)||existing.Length==0){
                    var asset=PrefabUtility.IsAnyPrefabInstanceRoot(go)?PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go):"";
                    if(asset.Length>0&&ready&&!initial&&assets)QueueDependencies(asset);
                    Put(key,Wire.Pack(w=>{w.Str(s.path);w.Write(t is RectTransform);w.Str(Identity.Id(t));w.Str(asset);w.Str(t.parent?Identity.Id(t.parent.gameObject):"");w.Write(t.GetSiblingIndex());w.Write(Primitive(go));}));
                }
                Header(go);TransformRecord(t);
                Put("x/"+id,Wire.Pack(w=>{w.Str(s.path);w.Str(t.parent?Identity.Id(t.parent.gameObject):"");w.Write(t.GetSiblingIndex());}));
                Components(go,id,seen);
                yield return true;
            }
        }
        // Reparent, open, close or remote creation while walking makes this view partial.
        if(structure){
            visible.UnionWith(seen);
            yield break;
        }
        bool closed=visible.Any(k=>k.StartsWith("s/",StringComparison.Ordinal)&&!seen.Contains(k));
        foreach(var k in visible)if(!seen.Contains(k)&&(!closed||k.StartsWith("s/",StringComparison.Ordinal)))Put(k,empty);
        visible.Clear();visible.UnionWith(seen);
    }
    static void Header(GameObject go){
        var id=Identity.Id(go);
        Put("p/"+id+"/@name",Wire.Pack(w=>w.Str(go.name)));
        Put("p/"+id+"/@active",new[]{(byte)(go.activeSelf?1:0)});
        Put("p/"+id+"/@layer",new[]{(byte)go.layer});
        Put("p/"+id+"/@tag",Wire.Pack(w=>w.Str(go.tag)));
        Put("p/"+id+"/@static",BitConverter.GetBytes((int)GameObjectUtility.GetStaticEditorFlags(go)));
    }
    static void TransformRecord(Transform t){
        Put("t/"+Identity.Id(t.gameObject),Wire.Pack(w=>{w.Vec(t.localPosition);w.Rot(t.localRotation);w.Vec(t.localScale);}));
    }
    // Classify once, keep the cursor between editor updates, and skip superseded
    // values. Nested array sizes and managed parents must precede child properties.
    static void Apply(){
        if(!BusyApplying)return;
        if(applicator==null)applicator=ApplyBatch();
        applying=true;
        try{
            double until=Now+.004;
            do{
                if(!applicator.MoveNext()){
                    applicator.Dispose();applicator=null;applyingCount=0;
                    SceneView.RepaintAll();return;
                }
            }while(Now<until);
        }finally{applying=false;}
    }
    static IEnumerable<KeyValuePair<string,byte[]>> OrderedBatch(){
        var batch=incoming.ToArray();incoming.Clear();applyingCount=batch.Length;
        var groups=new SortedDictionary<int,List<KeyValuePair<string,byte[]>>>();
        int classified=0;
        foreach(var kv in batch){
            int priority;
            switch(kv.Key[0]){
                case 's':priority=0;break;
                case 'g':priority=kv.Value.Length==0?10001:1;break;
                case 'x':priority=2;break;
                case 'a':priority=3;break;
                case 'c':priority=kv.Value.Length==0?10002:4;break;
                case 't':priority=5;break;
                case 'p':
                    priority=6;
                    for(int i=2;i<kv.Key.Length;i++)if(kv.Key[i]=='.')priority+=2;
                    if(!kv.Key.EndsWith(".Array.size",StringComparison.Ordinal))priority++;
                    break;
                default:priority=10000;break;
            }
            if(!groups.TryGetValue(priority,out var list))groups[priority]=list=new List<KeyValuePair<string,byte[]>>();
            list.Add(kv);
            if((++classified&127)==0)yield return default;
        }
        applyingCount=batch.Length;
        foreach(var group in groups){
            IEnumerable<KeyValuePair<string,byte[]>> rows=group.Value;
            if(group.Key==10002)rows=rows.OrderBy(x=>Identity.Find(x.Key.Substring(2)) is Component c&&Builder(c)?0:1);
            foreach(var kv in rows){
                applyingCount--;
                yield return kv;
            }
        }
    }
    static IEnumerator<bool> ApplyBatch(){
        foreach(var kv in OrderedBatch()){
            yield return true;
            if(kv.Key==null||incoming.ContainsKey(kv.Key)||!values.TryGetValue(kv.Key,out var current)||current!=kv.Value)continue;
            if(kv.Key[0]=='s'){
                string path=AssetDatabase.GUIDToAssetPath(kv.Key.Substring(2));
                if(!path.StartsWith("Assets/",StringComparison.Ordinal)||!path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)){
                    if(kv.Value.Length>0)WaitHierarchy(kv.Key,kv.Value);else HierarchyReady(kv.Key);
                    continue;
                }
                var s=SceneManager.GetSceneByPath(path);
                if(kv.Value.Length>0&&!s.isLoaded){
                    if(!File.Exists(path)){WaitHierarchy(kv.Key,kv.Value);continue;}
                    EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
                }
                if(kv.Value.Length==0&&s.isLoaded&&SceneManager.sceneCount>1){
                    if(!s.isDirty)EditorSceneManager.CloseScene(s,true);else warning="Save locally before closing "+path;
                }
                HierarchyReady(kv.Key);continue;
            }
            if(kv.Key[0]=='g'&&kv.Value.Length!=0){
                var id=kv.Key.Substring(2);
                using(var r=Wire.Read(kv.Value)){
                    var s=SceneManager.GetSceneByPath(r.Str());bool rect=r.ReadBoolean();string tid=r.Str(),asset=r.Str(),parent=r.Str();int index=r.ReadInt32();
                    if(!s.isLoaded){WaitHierarchy(kv.Key,kv.Value);continue;}
                    var go=Identity.Find(id) as GameObject;
                    bool created=false,delayed=retryingCreation.Remove(kv.Key);
                    if(!go){
                        var par=Identity.Find(parent) as GameObject;
                        if(parent.Length>0&&!par){WaitHierarchy(kv.Key,kv.Value);continue;}
                        if(par&&PrefabUtility.IsPartOfPrefabInstance(par)&&index>=0&&index<par.transform.childCount){
                            var child=par.transform.GetChild(index).gameObject;
                            if(PrefabUtility.GetCorrespondingObjectFromSource(child))go=child;
                        }
                        if(!go&&(asset.StartsWith("Assets/",StringComparison.Ordinal)||asset.StartsWith("Packages/",StringComparison.Ordinal))){
                            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(asset);
                            if(!prefab){WaitHierarchy(kv.Key,kv.Value);continue;}
                            go=PrefabUtility.InstantiatePrefab(prefab,s) as GameObject;
                            if(!go){WaitHierarchy(kv.Key,kv.Value);continue;}
                        }
                        if(!go&&r.BaseStream.Position<r.BaseStream.Length){go=CreatePrimitive(r.ReadByte());if(go&&go.scene!=s)SceneManager.MoveGameObjectToScene(go,s);}
                        if(!go){go=rect?new GameObject("Shared",typeof(RectTransform)):new GameObject("Shared");SceneManager.MoveGameObjectToScene(go,s);}
                        created=true;
                    }
                    Identity.Bind(id,go);Identity.Bind(tid,go.transform);visible.Add(kv.Key);
                    HierarchyReady(kv.Key);
                    if(created){structure=true;if(delayed)ReplayObject(id);}
                }
                continue;
            }
            if(kv.Key[0]=='x'&&kv.Value.Length>0){
                var go=Identity.Find(kv.Key.Substring(2)) as GameObject;if(!go||!Eligible(go)){WaitHierarchy(kv.Key,kv.Value);continue;}
                using(var r=Wire.Read(kv.Value)){
                    var scene=SceneManager.GetSceneByPath(r.Str());string parentId=r.Str();var parent=Identity.Find(parentId) as GameObject;int order=r.ReadInt32();
                    if(!scene.isLoaded||(parentId.Length>0&&!parent)){WaitHierarchy(kv.Key,kv.Value);continue;}
                    Transform t=go.transform;
                    if(parent&&parent.transform.IsChildOf(t))continue;
                    if(t.parent!=(parent?parent.transform:null))t.SetParent(parent?parent.transform:null,false);
                    if(!parent&&scene.isLoaded&&go.scene!=scene)SceneManager.MoveGameObjectToScene(go,scene);
                    if(t.GetSiblingIndex()!=order)t.SetSiblingIndex(order);
                    HierarchyReady(kv.Key);
                }
                continue;
            }
            {
                string kind=kv.Key.Substring(0,1);
                string id=kv.Key.Substring(2);var b=kv.Value;
                if(kind=="g"){
                    if(b.Length!=0)continue;
                    HierarchyReady(kv.Key);HierarchyReady("x/"+id);
                    var go=Identity.Find(id) as GameObject;if(Eligible(go))Object.DestroyImmediate(go);
                    visible.Remove(kv.Key);continue;
                }
                if(kind=="t"){
                    var go=Identity.Find(id) as GameObject;if(!Eligible(go)||b.Length==0)continue;
                    using(var r=Wire.Read(b)){
                        var t=go.transform;var pos=r.Vec();var rotation=r.Rot();var scale=r.Vec();
                        if(t.localPosition.Equals(pos)&&t.localRotation.Equals(rotation)&&t.localScale.Equals(scale))continue;
                        t.SetLocalPositionAndRotation(pos,rotation);t.localScale=scale;
                    }
                    if(PrefabUtility.IsPartOfPrefabInstance(go))PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
                    EditorSceneManager.MarkSceneDirty(go.scene);continue;
                }
                if(kind=="p"&&id.Contains("/@")){
                    var parts=id.Split('/');var go=Identity.Find(parts[0]) as GameObject;if(!Eligible(go)||b.Length==0)continue;
                    using(var r=Wire.Read(b))switch(parts[1]){
                        case "@name":var label=r.Str();if(go.name==label)continue;go.name=label;break;
                        case "@active":bool active=r.ReadBoolean();if(go.activeSelf==active)continue;go.SetActive(active);break;
                        case "@layer":int layer=r.ReadByte();if(go.layer==layer||layer>31)continue;go.layer=layer;break;
                        case "@tag":
                            string tag=r.Str();if(go.tag==tag)continue;
                            try{go.tag=tag;}catch(UnityException){warning="Missing tag";continue;}break;
                        case "@static":
                            var flags=(StaticEditorFlags)r.ReadInt32();if(GameObjectUtility.GetStaticEditorFlags(go)==flags)continue;
                            GameObjectUtility.SetStaticEditorFlags(go,flags);break;
                        default:continue;
                    }
                    EditorSceneManager.MarkSceneDirty(go.scene);continue;
                }

                ApplyDetails(kind,id,b);
            }
        }
        ReplayCreatedObjects();
    }
}
}
