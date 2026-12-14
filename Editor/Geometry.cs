using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace KyCollab {
internal static partial class Room {
    // ProBuilder generates a private Mesh on each editor. Only its editable source
    // belongs on the wire. Keep this assembly usable without the ProBuilder package.
    const string BuilderName="UnityEngine.ProBuilder.ProBuilderMesh";
    static readonly Type builderType=Type.GetType(BuilderName+", Unity.ProBuilder",false);
    static readonly FieldInfo versionField=builderType?.GetField("m_VersionIndex",BindingFlags.Instance|BindingFlags.NonPublic);
    static readonly MethodInfo bakeMesh=builderType?.GetMethod("ToMesh",new[]{typeof(MeshTopology)});
    static readonly MethodInfo refreshMesh=builderType?.GetMethod("Refresh");
    static readonly Dictionary<Component,int> meshVersions=new Dictionary<Component,int>();
    static readonly HashSet<string> fields=new HashSet<string>{
        "m_MeshFormatVersion","m_Positions","m_SharedVertices","m_SharedTextures","m_Faces",
        "m_Textures0","m_Textures2","m_Textures3","m_Tangents","m_Colors","m_UnwrapParameters"
    };
    static bool Builder(Component c)=>builderType!=null&&c.GetType()==builderType;
    static bool Generated(Component c,string path)=>path=="m_Mesh"&&(c is MeshFilter||c is MeshCollider)&&builderType!=null&&c.GetComponent(builderType);
    static int Version(Component c)=>Convert.ToInt32(versionField?.GetValue(c)??0);
    static double nextGeometry;
    static void WatchGeometry(){
        if(Now<nextGeometry)return;
        nextGeometry=Now+.12;
        if(meshVersions.Count==0)return;
        var changed=new List<Component>();
        foreach(var item in meshVersions)
            if(!item.Key||!Eligible(item.Key.gameObject)||Version(item.Key)!=item.Value)changed.Add(item.Key);
        foreach(var c in changed){
            if(!c||!Eligible(c.gameObject))meshVersions.Remove(c);
            else Changed(c);
        }
    }
    static bool GeometryField(string path){
        int i=path.IndexOf('.');
        return fields.Contains(i<0?path:path.Substring(0,i));
    }
    static void CaptureBuilder(Component c){
        int stamp=Version(c);
        if(!rescan&&!fullScan&&versionField!=null&&meshVersions.TryGetValue(c,out int previous)&&previous==stamp)return;
        using(var so=new SerializedObject(c)){
            if(so.FindProperty("m_Positions")?.arraySize<3||so.FindProperty("m_Faces")?.arraySize<1)return;
            var data=Wire.Pack(w=>{
                var p=so.GetIterator();bool enter=true;
                while(p.Next(enter)){
                    var path=p.propertyPath;enter=false;
                    if(!GeometryField(path))continue;
                    var t=p.propertyType;
                    if(t==SerializedPropertyType.Generic){
                        enter=true;
                        if(p.isArray){w.Str(path);w.Write(-1);w.Write(p.arraySize);}
                        continue;
                    }
                    // Face.m_Material is obsolete. MeshRenderer materials and face submesh indices define the mapping.
                    if(t==SerializedPropertyType.ArraySize||t==SerializedPropertyType.ObjectReference)continue;
                    w.Str(path);w.Write((int)t);
                    switch(t){
                        case SerializedPropertyType.Integer:case SerializedPropertyType.Enum:w.Write(p.intValue);break;
                        case SerializedPropertyType.Boolean:w.Write(p.boolValue);break;
                        case SerializedPropertyType.Float:w.Write(p.floatValue);break;
                        case SerializedPropertyType.Vector2:var v=p.vector2Value;w.Write(v.x);w.Write(v.y);break;
                        case SerializedPropertyType.Vector3:w.Vec(p.vector3Value);break;
                        case SerializedPropertyType.Vector4:var v4=p.vector4Value;w.Write(v4.x);w.Write(v4.y);w.Write(v4.z);w.Write(v4.w);break;
                        case SerializedPropertyType.Color:var color=p.colorValue;w.Write(color.r);w.Write(color.g);w.Write(color.b);w.Write(color.a);break;
                        default:throw new InvalidDataException("Unsupported ProBuilder field "+path+" ("+t+")");
                    }
                    if(w.BaseStream.Length>8*1024*1024)throw new InvalidDataException("ProBuilder shape exceeds 8 MiB.");
                }
            });
            meshVersions[c]=stamp;
            Put("f/"+Identity.Id(c),data);
        }
    }
    static void ApplyBuilder(string id,byte[] bytes){
        var c=Identity.Find(id) as Component;
        if(!c||!Builder(c)||!Eligible(c.gameObject)||bytes.Length==0)return;
        using(var so=new SerializedObject(c))using(var r=Wire.Read(bytes)){
            int count=0;
            while(r.BaseStream.Position<bytes.Length){
                string path=r.Str();int type=r.ReadInt32();
                if(!GeometryField(path))throw new InvalidDataException("Unknown geometry field");
                var p=so.FindProperty(path);
                if(p==null)throw new InvalidDataException("Incompatible ProBuilder field "+path);
                if(type==-1){
                    int n=r.ReadInt32();
                    if(!p.isArray||n<0||n>200000||(count+=n)>500000)throw new InvalidDataException("Geometry array limit");
                    p.arraySize=n;continue;
                }
                if(type!=(int)p.propertyType)throw new InvalidDataException("Incompatible ProBuilder data");
                switch(p.propertyType){
                    case SerializedPropertyType.Integer:case SerializedPropertyType.Enum:p.intValue=r.ReadInt32();break;
                    case SerializedPropertyType.Boolean:p.boolValue=r.ReadBoolean();break;
                    case SerializedPropertyType.Float:p.floatValue=r.ReadSingle();break;
                    case SerializedPropertyType.Vector2:p.vector2Value=new Vector2(r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Vector3:p.vector3Value=r.Vec();break;
                    case SerializedPropertyType.Vector4:p.vector4Value=new Vector4(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());break;
                    case SerializedPropertyType.Color:p.colorValue=new Color(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());break;
                    default:throw new InvalidDataException("Unsupported geometry value");
                }
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        (c as ISerializationCallbackReceiver)?.OnAfterDeserialize();
        bakeMesh.Invoke(c,new object[]{MeshTopology.Triangles});
        refreshMesh.Invoke(c,new[]{refreshMesh.GetParameters()[0].DefaultValue});
        meshVersions[c]=Version(c);
        var filter=c.GetComponent<MeshFilter>();
        if(!filter||!filter.sharedMesh||filter.sharedMesh.vertexCount==0)throw new InvalidDataException("ProBuilder produced an empty mesh");
        var collider=c.GetComponent<MeshCollider>();
        if(collider)collider.sharedMesh=filter.sharedMesh;
        if(PrefabUtility.IsPartOfPrefabInstance(c))PrefabUtility.RecordPrefabInstancePropertyModifications(c);
        EditorUtility.SetDirty(c);EditorSceneManager.MarkSceneDirty(c.gameObject.scene);
    }

    // Only mark Unity's built-in shapes. Never infer a primitive from a user asset's name.
    static byte Primitive(GameObject go){
        var filter=go.GetComponent<MeshFilter>();
        if(!filter||!filter.sharedMesh||!go.GetComponent<MeshRenderer>()||Generated(filter,"m_Mesh"))return 0;
        var mesh=filter.sharedMesh;
        if(!Enum.TryParse(mesh.name,out PrimitiveType type)||!Enum.IsDefined(typeof(PrimitiveType),type))return 0;
        if(AssetDatabase.GetAssetPath(mesh)!="Library/unity default resources")return 0;
        return (byte)(1+(int)type);
    }
    static GameObject CreatePrimitive(byte marker){
        if(marker<1||marker>6)return null;
        var go=GameObject.CreatePrimitive((PrimitiveType)(marker-1));
        // Collider lifetime follows the ordinary component records.
        var autoCollider=go.GetComponent<Collider>();
        if(autoCollider)UnityEngine.Object.DestroyImmediate(autoCollider);
        return go;
    }
}
}
