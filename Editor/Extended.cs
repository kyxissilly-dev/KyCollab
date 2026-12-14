using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using Object=UnityEngine.Object;
namespace KyCollab {
internal static partial class Room {
    internal static readonly Dictionary<string,string> missing=new Dictionary<string,string>();
    static double nextEnvironment;
    static void ResetExtended(){missing.Clear();nextEnvironment=0;}
    static void Defer(string id,byte[] bytes){
        if(deferred.Count<16384||deferred.ContainsKey(id))deferred[id]=bytes;
        else warning="Too many pending references. Refresh the project copy.";
    }
    static readonly Dictionary<Type,string> scriptPaths=new Dictionary<Type,string>();
    static string SourcePath(Component c){
        if(!(c is MonoBehaviour script))return "";
        var type=c.GetType();
        if(scriptPaths.TryGetValue(type,out string path))return path;
        var source=MonoScript.FromMonoBehaviour(script);
        return scriptPaths[type]=source?AssetDatabase.GetAssetPath(source):"";
    }
    static Type ResolveComponent(string name,string path){
        var type=Type.GetType(name,false);
        if(type!=null)return type;
        string full=name.Split(',')[0];
        if(path.StartsWith("Assets/",StringComparison.Ordinal)&&path.EndsWith(".cs")&&AllowedFile(path)){
            var source=AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            if(source&&source.GetClass()?.FullName==full)return source.GetClass();
        }
        var matches=TypeCache.GetTypesDerivedFrom<Component>().Where(t=>t.FullName==full).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    internal static void RetryMissing(){
        foreach(var item in values){
            if(!item.Key.StartsWith("p/")&&!item.Key.StartsWith("c/")&&!item.Key.StartsWith("f/"))continue;
            int slash=item.Key.IndexOf('/',2);
            string id=slash<0?item.Key.Substring(2):item.Key.Substring(2,slash-2);
            if(missing.ContainsKey(id)&&InLocalScene(item.Key))QueueRecorded(item.Key,item.Value);
        }
        retryRefs=0;
    }
    static void WriteGradient(BinaryWriter w,Gradient gradient){
        w.Write((int)gradient.mode);w.Write((int)gradient.colorSpace);
        var colors=gradient.colorKeys;var alphas=gradient.alphaKeys;
        w.Write(colors.Length);foreach(var k in colors){w.Write(k.time);w.Write(k.color.r);w.Write(k.color.g);w.Write(k.color.b);}
        w.Write(alphas.Length);foreach(var k in alphas){w.Write(k.time);w.Write(k.alpha);}
    }
    static Gradient ReadGradient(BinaryReader r){
        var g=new Gradient{mode=(GradientMode)r.ReadInt32(),colorSpace=(ColorSpace)r.ReadInt32()};
        int count=r.ReadInt32();if(count<1||count>8)throw new InvalidDataException();
        var colors=new GradientColorKey[count];
        for(int i=0;i<count;i++){float t=r.ReadSingle();colors[i]=new GradientColorKey(new Color(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()),t);}
        count=r.ReadInt32();if(count<1||count>8)throw new InvalidDataException();
        var alpha=new GradientAlphaKey[count];
        for(int i=0;i<count;i++){float t=r.ReadSingle();alpha[i]=new GradientAlphaKey(r.ReadSingle(),t);}
        g.SetKeys(colors,alpha);return g;
    }
    static Type FieldType(string name){
        int i=name.IndexOf(' ');return i<1?null:Type.GetType(name.Substring(i+1).Replace('/','+')+", "+name.Substring(0,i),false);
    }
    static bool AssignManaged(SerializedProperty p,string name){
        if(p.managedReferenceFullTypename==name)return false;
        if(name.Length==0){p.managedReferenceValue=null;return true;}
        var type=FieldType(name);var declared=FieldType(p.managedReferenceFieldTypename);
        if(type==null||declared==null||!declared.IsAssignableFrom(type)||!type.IsClass||type.IsAbstract||
            !type.IsSerializable||type.ContainsGenericParameters||typeof(Object).IsAssignableFrom(type)||
            typeof(Delegate).IsAssignableFrom(type)||type.Assembly==typeof(string).Assembly||
            !type.GetCustomAttributes(typeof(SerializableAttribute),false).Any()){
            warning="Managed field requires a compatible local type: "+name;return false;
        }
        // Unity populates serialized fields separately. Do not invoke user constructors.
        p.managedReferenceValue=System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        return true;
    }
    static Scene SceneFor(string guid)=>SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(guid));
    static bool EnvironmentField(string path)=>path.StartsWith("m_",StringComparison.Ordinal)&&path.IndexOf('.')<0&&!skip.Contains(path);
    static void CaptureEnvironment(){
        var scene=SceneManager.GetActiveScene();
        if(!scene.isLoaded||EditorSceneManager.IsPreviewScene(scene)||string.IsNullOrEmpty(scene.path)||!LocalScene(scene.path)||Lightmapping.isRunning)return;
        string guid=AssetDatabase.AssetPathToGUID(scene.path);
        if(guid.Length!=32)return;
        if(deferred.Keys.Any(k=>k.StartsWith("!env"+guid+"/",StringComparison.Ordinal)||k.StartsWith("!bake"+guid+"/",StringComparison.Ordinal)))return;
        var settings=Unsupported.GetRenderSettings();
        if(settings)CaptureFields(settings,"!env"+guid);
        var lighting=Lightmapping.GetLightingSettingsForScene(scene);
        if(!lighting||EditorUtility.IsPersistent(lighting))Put("p/!bake"+guid+"/settings",Wire.Pack(w=>w.Str(Identity.Id(lighting))));
        var data=Lightmapping.lightingDataAsset;
        if(!data||EditorUtility.IsPersistent(data))Put("p/!bake"+guid+"/data",Wire.Pack(w=>w.Str(Identity.Id(data))));
    }
    static void ApplyBaking(string guid,string path,string id,byte[] bytes){
        if(path!="settings"&&path!="data")return;
        var scene=SceneFor(guid);
        if(!scene.isLoaded||scene!=SceneManager.GetActiveScene()||Lightmapping.isRunning){Defer(id,bytes);return;}
        using(var r=Wire.Read(bytes)){
            string key=r.Str();var asset=Identity.Find(key);
            if(key!=""&&!asset){Defer(id,bytes);return;}
            deferred.Remove(id);
            if(path=="settings"){
                if(asset&&!(asset is LightingSettings)||Lightmapping.GetLightingSettingsForScene(scene)==asset)return;
                Lightmapping.SetLightingSettingsForScene(scene,asset as LightingSettings);
            }else{
                if(asset&&!(asset is LightingDataAsset)||Lightmapping.lightingDataAsset==asset)return;
                Lightmapping.lightingDataAsset=asset as LightingDataAsset;
            }
            EditorSceneManager.MarkSceneDirty(scene);
        }
    }
    static void BakeFinished(){
        if(!ready||InPlay)return;
        nextEnvironment=0;structure=rescan=true;
        if(!assets)return;
        var data=Lightmapping.lightingDataAsset;
        if(data)QueueDependencies(AssetDatabase.GetAssetPath(data));
        foreach(var map in LightmapSettings.lightmaps)
            foreach(var tex in new[]{map.lightmapColor,map.lightmapDir,map.shadowMask})
                if(tex)Imported(AssetDatabase.GetAssetPath(tex));
    }
    static void ExtendedTick(){
        if(Now<nextEnvironment)return;
        nextEnvironment=Now+.65;
        CaptureEnvironment();
    }
}
}
