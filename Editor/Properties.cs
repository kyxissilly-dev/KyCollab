using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using Object=UnityEngine.Object;
namespace KyCollab {
internal static partial class Room {
    static readonly HashSet<string> skip=new HashSet<string>{
        "m_GameObject","m_Script","m_ObjectHideFlags","m_CorrespondingSourceObject","m_PrefabInstance","m_PrefabAsset",
        "m_Father","m_Children","m_RootOrder","m_LocalRotation","m_LocalPosition","m_LocalScale","m_LocalEulerAnglesHint"
    };
    static readonly Dictionary<string,byte[]> confirmed=new Dictionary<string,byte[]>();
    class Change {internal string key;internal uint seq;internal byte[] old,current;internal double time;}
    static readonly Stack<Change> undo=new Stack<Change>(),redo=new Stack<Change>();
    static Change waiting;
    static bool reversing;
    static partial void ClearMore(){ResetExtended();meshVersions.Clear();confirmed.Clear();undo.Clear();redo.Clear();waiting=null;ResetAssets();}
    static partial void ResetAssets();
    static partial void Remember(string key,byte[] before,byte[] after,uint revision,bool local){
        confirmed.TryGetValue(key,out var previous);confirmed[key]=after;
        if(!ready||!local)return;
        if(waiting!=null&&waiting.key==key){
            waiting.seq=revision;(reversing?redo:undo).Push(waiting);
            var remaining=reversing?undo:redo;
            if(remaining.Count>0&&remaining.Peek().key==key&&(reversing?remaining.Peek().current:remaining.Peek().old).SequenceEqual(after))remaining.Peek().seq=revision;
            waiting=null;return;
        }
        if(previous==null||!(key.StartsWith("p/")||key.StartsWith("t/")||key.StartsWith("x/")))return;
        if(undo.Count>0&&undo.Peek().key==key&&Now-undo.Peek().time<.45&&undo.Peek().current.SequenceEqual(previous)){
            var item=undo.Peek();item.current=after;item.seq=revision;item.time=Now;
        }else undo.Push(new Change{key=key,old=previous,current=after,seq=revision,time=Now});
        if(undo.Count>2048){
            var recent=undo.Take(1536).ToArray();undo.Clear();
            for(int i=recent.Length-1;i>=0;i--)undo.Push(recent[i]);
        }
        redo.Clear();
    }
    [MenuItem("Tools/KyCollab/Undo my edit")]internal static void UndoMine()=>History(true);
    [MenuItem("Tools/KyCollab/Redo my edit")]internal static void RedoMine()=>History(false);
    static void History(bool back){
        var stack=back?undo:redo;
        if(!ready||waiting!=null||stack.Count==0){warning="No acknowledged edit available.";return;}
        var candidate=stack.Peek();
        if(unacked.ContainsKey(candidate.key)||pending.ContainsKey(candidate.key)||BusyApplying){
            warning="Waiting for edits to finish syncing. Try again shortly.";return;
        }
        var item=stack.Pop();
        if(!revisions.TryGetValue(item.key,out uint current)||current!=item.seq){warning="Skipped a superseded edit.";return;}
        reversing=back;waiting=item;
        link.Send(Wire.Pack(w=>{w.Write((byte)7);w.Str(item.key);w.Blob(back?item.old:item.current);w.Write(item.seq);w.Write(1);}));
    }
    static partial void Components(GameObject go,string id,HashSet<string> seen){
        go.GetComponents(scanComponents);
        Dictionary<Type,int> counts=null;
        foreach(var c in scanComponents){
            if(!c||(c.hideFlags&HideFlags.DontSaveInEditor)!=0)continue;
            if(c is Transform){if(c is RectTransform)Changed(c);continue;}
            if(counts==null)counts=new Dictionary<Type,int>();
            var type=c.GetType();counts.TryGetValue(type,out int n);counts[type]=n+1;
            var key="c/"+Identity.Id(c);
            seen.Add(key);
            Put(key,Wire.Pack(w=>{w.Str(id);w.Str(type.AssemblyQualifiedName);w.Write(n);w.Str(SourcePath(c));}));
            if(!visible.Contains(key)&&ready&&!initial&&assets&&c is MonoBehaviour behaviour)OfferSource(behaviour);
            if(!visible.Contains(key)||fullScan)Changed(c);
        }
    }
    static bool rescan;
    static partial void More(){WatchGeometry();}
    static bool Allowed(string path){
        int dot=path.IndexOf('.');
        return !skip.Contains(dot<0?path:path.Substring(0,dot))&&path.Length<3000;
    }
    static partial void Changed(Object o){
        if(!(o is Component component)||!Eligible(component.gameObject)||component is Transform&&!(component is RectTransform))return;
        if(Builder(component)){
            try{CaptureBuilder(component);}catch(Exception e){warning=e.GetBaseException().Message;if(debug)Debug.LogException(e);}
            return;
        }
        CaptureFields(o,Identity.Id(o));
    }
    static void CaptureFields(Object o,string id){
        var component=o as Component;
        HashSet<long> visited=null;
        string newNode=null;
        using(var so=new SerializedObject(o)){
            var p=so.GetIterator();bool enter=true;
            while(p.Next(enter)){
                enter=true;
                string path=p.propertyPath;
                if(!Allowed(path)||component&&Generated(component,path)){enter=false;continue;}
                var type=p.propertyType;
                if(type==SerializedPropertyType.Generic)continue;
                if(type==SerializedPropertyType.FixedBufferSize){enter=false;continue;}
                enter=false;
                if(type==SerializedPropertyType.ManagedReference&&p.managedReferenceValue!=null){
                    if(visited==null)visited=new HashSet<long>();
                    enter=visited.Add(p.managedReferenceId);
                }
                string field="p/"+id+"/"+path;
                if(deferred.ContainsKey(id+"/"+path))continue;
                try {
                    var bytes=Wire.Pack(w=>{
                        w.Write((int)type);
                        switch(type){
                            case SerializedPropertyType.ArraySize:w.Write(p.intValue);break;
                            case SerializedPropertyType.Enum:case SerializedPropertyType.LayerMask:case SerializedPropertyType.Character:
                            case SerializedPropertyType.Integer:w.Write(p.longValue);break;
                            case SerializedPropertyType.Boolean:w.Write(p.boolValue);break;
                            case SerializedPropertyType.Float:w.Write(p.doubleValue);break;
                            case SerializedPropertyType.String:w.Str(p.stringValue);break;
                            case SerializedPropertyType.ObjectReference:w.Str(Identity.Id(p.objectReferenceValue));break;
                            case SerializedPropertyType.ExposedReference:w.Str(Identity.Id(p.exposedReferenceValue));break;
                            case SerializedPropertyType.Gradient:WriteGradient(w,p.gradientValue);break;
                            case SerializedPropertyType.ManagedReference:w.Str(p.managedReferenceFullTypename);break;
                            case SerializedPropertyType.Vector2:var v=p.vector2Value;w.Write(v.x);w.Write(v.y);break;
                            case SerializedPropertyType.Vector3:w.Vec(p.vector3Value);break;
                            case SerializedPropertyType.Vector4:var v4=p.vector4Value;w.Write(v4.x);w.Write(v4.y);w.Write(v4.z);w.Write(v4.w);break;
                            case SerializedPropertyType.Color:var c=p.colorValue;w.Write(c.r);w.Write(c.g);w.Write(c.b);w.Write(c.a);break;
                            case SerializedPropertyType.Quaternion:w.Rot(p.quaternionValue);break;
                            case SerializedPropertyType.Rect:var a=p.rectValue;w.Write(a.x);w.Write(a.y);w.Write(a.width);w.Write(a.height);break;
                            case SerializedPropertyType.Bounds:var b=p.boundsValue;w.Vec(b.center);w.Vec(b.size);break;
                            case SerializedPropertyType.Vector2Int:var i=p.vector2IntValue;w.Write(i.x);w.Write(i.y);break;
                            case SerializedPropertyType.Vector3Int:var j=p.vector3IntValue;w.Write(j.x);w.Write(j.y);w.Write(j.z);break;
                            case SerializedPropertyType.RectInt:var ri=p.rectIntValue;w.Write(ri.x);w.Write(ri.y);w.Write(ri.width);w.Write(ri.height);break;
                            case SerializedPropertyType.BoundsInt:var bi=p.boundsIntValue;foreach(var v3 in new[]{bi.position,bi.size}){w.Write(v3.x);w.Write(v3.y);w.Write(v3.z);}break;
                            case SerializedPropertyType.Hash128:w.Str(p.hash128Value.ToString());break;
                            case SerializedPropertyType.AnimationCurve:
                                var curve=p.animationCurveValue;w.Write((int)curve.preWrapMode);w.Write((int)curve.postWrapMode);w.Write(curve.length);
                                foreach(var k in curve.keys){w.Write(k.time);w.Write(k.value);w.Write(k.inTangent);w.Write(k.outTangent);w.Write(k.inWeight);w.Write(k.outWeight);w.Write((int)k.weightedMode);}break;
                        }
                    });
                    if(newNode!=null&&!path.StartsWith(newNode,StringComparison.Ordinal))newNode=null;
                    if(type==SerializedPropertyType.ManagedReference&&newNode==null&&values.TryGetValue(field,out var oldType)&&!oldType.SequenceEqual(bytes))
                        newNode=path+".";
                    // Shrinking an array leaves old child keys at the relay. Regrowing
                    // must resend matching values, since Unity duplicates the last row.
                    if(type==SerializedPropertyType.ArraySize&&newNode==null&&path.EndsWith(".Array.size",StringComparison.Ordinal)
                        &&values.TryGetValue(field,out var previousSize)&&previousSize.Length==8&&p.intValue>BitConverter.ToInt32(previousSize,4))
                        newNode=path.Substring(0,path.Length-4)+"data[";
                    // Changing a polymorphic type resets its child fields even when some values match.
                    if(newNode!=null&&path.StartsWith(newNode,StringComparison.Ordinal))values.Remove(field);
                    if(bytes.Length>4&&bytes.Length<1024*1024)Put(field,bytes);
                    else if(bytes.Length>=1024*1024)warning="Property exceeds 1 MiB: "+path;
                }catch(Exception e){if(debug)Debug.LogWarning("KyCollab skipped "+path+" "+e.Message);}
            }
        }
    }
    static partial void ApplyAsset(string id,byte[] b);
    static partial void ApplyDetails(string kind,string id,byte[] bytes){
        if(kind=="a"){ApplyAsset(id,bytes);return;}
        try{
            if(kind=="f"){ApplyBuilder(id,bytes);return;}
            if(kind=="c"){
                var c=Identity.Find(id) as Component;
                missing.Remove(id);
                if(bytes.Length==0){
                    if(c&&!(c is Transform)&&Eligible(c.gameObject)){
                        if(Builder(c))meshVersions.Remove(c);
                        Object.DestroyImmediate(c);
                    }
                    visible.Remove("c/"+id);return;
                }
                using(var r=Wire.Read(bytes)){
                    var go=Identity.Find(r.Str()) as GameObject;if(!Eligible(go))return;
                    string typeName=r.Str();int n=r.ReadInt32();
                    string script=r.BaseStream.Position<r.BaseStream.Length?r.Str():"";
                    var type=ResolveComponent(typeName,script);
                    if(type==null||!typeof(Component).IsAssignableFrom(type)||type.IsAbstract||typeof(Transform).IsAssignableFrom(type)){RequestSource(id);missing[id]=typeName.Split(',')[0]+(script==""?"":" • "+script);return;}
                    if(!c||c.gameObject!=go||c.GetType()!=type){
                        var matches=go.GetComponents(type).Where(x=>x&&x.GetType()==type).ToArray();
                        c=n>=0&&n<matches.Length&&!Identity.BoundElsewhere(matches[n],id)?matches[n]:go.AddComponent(type);
                    }
                    if(c){Identity.Bind(id,c);visible.Add("c/"+id);if(scan!=null)structure=true;}
                    else missing[id]=type.Name+" • Unity could not attach this component";
                }
                return;
            }
            if(kind!="p"||bytes.Length==0)return;
            int slash=id.IndexOf('/');if(slash<1)return;
            string key=id.Substring(0,slash),path=id.Substring(slash+1);
            if(!Allowed(path))return;
            if(key.StartsWith("!bake",StringComparison.Ordinal)){ApplyBaking(key.Substring(5),path,id,bytes);return;}
            bool environment=key.StartsWith("!env",StringComparison.Ordinal);
            var scene=environment?SceneFor(key.Substring(4)):default;
            if(environment&&(!scene.isLoaded||scene!=UnityEngine.SceneManagement.SceneManager.GetActiveScene())){Defer(id,bytes);return;}
            var component=environment?null:Identity.Find(key) as Component;
            if(!environment&&(!component||!Eligible(component.gameObject)||Generated(component,path)||Builder(component)))return;
            Object obj=environment?Unsupported.GetRenderSettings():component;
            if(!obj)return;
            using(var so=new SerializedObject(obj))using(var r=Wire.Read(bytes)){
                var p=so.FindProperty(path);if(p==null||!p.editable||p.propertyType!=(SerializedPropertyType)r.ReadInt32())return;
                if(environment&&!EnvironmentField(path))return;
                switch(p.propertyType){
                    case SerializedPropertyType.ArraySize:int size=r.ReadInt32();if(size<0||size>100000)return;p.intValue=size;break;
                    case SerializedPropertyType.Integer:case SerializedPropertyType.Enum:case SerializedPropertyType.LayerMask:case SerializedPropertyType.Character:p.longValue=r.ReadInt64();break;
                    case SerializedPropertyType.Boolean:p.boolValue=r.ReadBoolean();break;
                    case SerializedPropertyType.Float:p.doubleValue=r.ReadDouble();break;
                    case SerializedPropertyType.String:p.stringValue=r.Str();break;
                    case SerializedPropertyType.Gradient:p.gradientValue=ReadGradient(r);break;
                    case SerializedPropertyType.ManagedReference:if(!AssignManaged(p,r.Str()))return;break;
                    case SerializedPropertyType.ExposedReference:
                    case SerializedPropertyType.ObjectReference:
                        string target=r.Str();Object value=Identity.Find(target);
                        if(target!=""&&!value){Defer(id,bytes);return;}
                        deferred.Remove(id);
                        if(p.propertyType==SerializedPropertyType.ExposedReference)p.exposedReferenceValue=value;
                        else p.objectReferenceValue=value;break;
                    case SerializedPropertyType.Vector2:p.vector2Value=new Vector2(r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Vector3:p.vector3Value=r.Vec();break;
                    case SerializedPropertyType.Vector4:p.vector4Value=new Vector4(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Color:p.colorValue=new Color(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Quaternion:p.quaternionValue=r.Rot();break;
                    case SerializedPropertyType.Rect:p.rectValue=new Rect(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Bounds:p.boundsValue=new Bounds(r.Vec(),r.Vec());break;
                    case SerializedPropertyType.Vector2Int:p.vector2IntValue=new Vector2Int(r.ReadInt32(),r.ReadInt32());break;
                    case SerializedPropertyType.Vector3Int:p.vector3IntValue=new Vector3Int(r.ReadInt32(),r.ReadInt32(),r.ReadInt32());break;
                    case SerializedPropertyType.RectInt:p.rectIntValue=new RectInt(r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32());break;
                    case SerializedPropertyType.BoundsInt:p.boundsIntValue=new BoundsInt(r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32());break;
                    case SerializedPropertyType.Hash128:p.hash128Value=Hash128.Parse(r.Str());break;
                    case SerializedPropertyType.AnimationCurve:
                        var curve=new AnimationCurve{preWrapMode=(WrapMode)r.ReadInt32(),postWrapMode=(WrapMode)r.ReadInt32()};
                        int count=r.ReadInt32();if(count<0||count>65536)return;
                        var keys=new Keyframe[count];for(int i=0;i<count;i++)keys[i]=new Keyframe(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle()){weightedMode=(WeightedMode)r.ReadInt32()};
                        curve.keys=keys;p.animationCurveValue=curve;break;
                    default:return;
                }
                if(so.ApplyModifiedPropertiesWithoutUndo()){
                    if(component&&PrefabUtility.IsPartOfPrefabInstance(component))PrefabUtility.RecordPrefabInstancePropertyModifications(component);
                    EditorSceneManager.MarkSceneDirty(environment?scene:component.gameObject.scene);
                }
            }
        }catch(Exception e){warning="Could not apply "+id+" • "+e.Message;if(debug)Debug.LogException(e);}
    }
}
}
