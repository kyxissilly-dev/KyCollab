using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
namespace KyCollab {
internal sealed class ImportHook:AssetPostprocessor {
    static void OnPostprocessAllAssets(string[] imported,string[] removed,string[] moved,string[] old){
        foreach(var path in imported)Room.Imported(path);
    }
}
internal static partial class Room {
    internal static bool assets {
        get=>SessionState.GetBool("KyCollab.assets",false);
        set=>SessionState.SetBool("KyCollab.assets",value);
    }
    const int Limit=8*1024*1024;
    static readonly HashSet<string> extensions=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        ".mat",".prefab",".png",".jpg",".jpeg",".tga",".psd",".fbx",".obj",".wav",".mp3",".cs",".anim",".controller",".exr",".tif",".tiff"
    };
    static readonly HashSet<string> upload=new HashSet<string>();
    static readonly Dictionary<string,byte[]> suppressed=new Dictionary<string,byte[]>();
    internal static readonly Dictionary<string,byte[]> reviews=new Dictionary<string,byte[]>();
    static readonly ConcurrentQueue<Action> work=new ConcurrentQueue<Action>();
    static int generation;
    static Task jobs=Task.CompletedTask;
    static void Background(Action job){
        int g=generation;
        jobs=jobs.ContinueWith(_=>{
            if(g!=generation)return;
            try{job();}catch(Exception e){work.Enqueue(()=>warning=e.Message);}
        },TaskScheduler.Default);
    }
    static partial void ResetAssets(){
        generation++;upload.Clear();reviews.Clear();suppressed.Clear();while(work.TryDequeue(out _)){}
    }
    static bool AllowedFile(string path){
        if(!path.StartsWith("Assets/",StringComparison.Ordinal)||path.Length>220||!extensions.Contains(Path.GetExtension(path)))return false;
        string current="";
        foreach(string part in path.Split('/')){
            if(!Regex.IsMatch(part,@"^[\p{L}\p{N}_() \[\].-]+$")||part.StartsWith(".")||part.Trim()!=part||part.EndsWith(".")||
               Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase))return false;
            current=Path.Combine(current,part);
            if((Directory.Exists(current)||File.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return false;
        }
        return !File.Exists(path+".meta")||(File.GetAttributes(path+".meta")&FileAttributes.ReparsePoint)==0;
    }
    internal static void Imported(string path){
        if(ready&&assets&&extensions.Contains(Path.GetExtension(path)))upload.Add(path);
    }
    static partial void AssetTick(){
        for(int i=0;i<4&&work.TryDequeue(out var task);i++)task();
        if(!assets)return;
        foreach(string path in upload.ToArray()){
            upload.Remove(path);int g=generation;
            Background(()=>{
                if(!AllowedFile(path)||!File.Exists(path)||!File.Exists(path+".meta"))return;
                if(new FileInfo(path).Length+new FileInfo(path+".meta").Length>Limit)throw new IOException("Over 8 MiB • "+path);
                var bytes=Wire.Pack(w=>{w.Blob(File.ReadAllBytes(path));w.Blob(File.ReadAllBytes(path+".meta"));});
                work.Enqueue(()=>{
                    if(g!=generation)return;
                    if(suppressed.TryGetValue(path,out var cached)){
                        suppressed.Remove(path);if(cached.SequenceEqual(bytes))return;
                    }
                    Put("a/"+path,bytes);
                });
            });
        }
    }
    static partial void ApplyAsset(string path,byte[] bytes){
        if(!assets||bytes.Length>Limit+8||!AllowedFile(path))return;
        if(path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)){reviews[path]=bytes;return;}
        Accept(path,bytes);
    }
    internal static string Script(byte[] bytes){
        using(var r=Wire.Read(bytes))return Encoding.UTF8.GetString(r.Blob());
    }
    internal static void Accept(string path,byte[] bytes){
        int g=generation;
        Background(()=>{
            if(!AllowedFile(path))return;
            using(var r=Wire.Read(bytes)){
                byte[] file=r.Blob(),meta=r.Blob();
                var match=Regex.Match(Encoding.UTF8.GetString(meta),@"(?m)^guid: ([a-f0-9]{32})\s*$");
                if(!match.Success)throw new IOException("Invalid metadata • "+path);
                if(File.Exists(path+".meta")&&!File.ReadAllText(path+".meta").Contains("guid: "+match.Groups[1].Value))
                    throw new IOException("Different local GUID • "+path);
                if(g!=generation)return;
                if(File.Exists(path)&&File.Exists(path+".meta")&&File.ReadAllBytes(path).SequenceEqual(file)&&File.ReadAllBytes(path+".meta").SequenceEqual(meta))return;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var backup="Library/KyCollabBackups/"+Guid.NewGuid().ToString("N")+"/"+path;
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                foreach(string ext in new[]{".meta",""}){
                    string dest=path+ext,tmp=backup+ext+".incoming";
                    File.WriteAllBytes(tmp,ext==""?file:meta);
                    if(File.Exists(dest))File.Replace(tmp,dest,backup+ext);
                    else File.Move(tmp,dest);
                }
                work.Enqueue(()=>{
                    if(g!=generation)return;
                    suppressed[path]=bytes;AssetDatabase.ImportAsset(path);
                    if(path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)){structure=rescan=true;}
                    if(debug)Debug.Log("KyCollab received "+path);
                });
            }
        });
    }
}
internal sealed partial class Panel {
    Vector2 scroll;
    partial void Extra(){
        Room.assets=EditorGUILayout.ToggleLeft("Sync assets with trusted collaborators",Room.assets);
        if(Room.assets)EditorGUILayout.HelpBox("Imported files can replace local assets. Scripts require approval. Use a project copy.",MessageType.Warning);
    }
    void Reviews(){
        if(Room.reviews.Count==0)return;
        var change=Room.reviews.First();
        GUILayout.Label("Review script • "+change.Key,EditorStyles.wordWrappedLabel);
        scroll=EditorGUILayout.BeginScrollView(scroll,GUILayout.Height(150));
        EditorGUILayout.SelectableLabel(Room.Script(change.Value),EditorStyles.textArea,GUILayout.ExpandHeight(true),GUILayout.Height(Math.Max(160,Room.Script(change.Value).Split('\n').Length*17)));
        EditorGUILayout.EndScrollView();
        if(GUILayout.Button("Import and compile script")){Room.Accept(change.Key,change.Value);Room.reviews.Remove(change.Key);}
        if(GUILayout.Button("Skip script"))Room.reviews.Remove(change.Key);
    }
}
}
