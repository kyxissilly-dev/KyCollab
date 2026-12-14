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
using UnityEngine.SceneManagement;

namespace KyCollab {
internal sealed class ImportHook:AssetPostprocessor {
    static void OnPostprocessAllAssets(string[] imported,string[] removed,string[] moved,string[] old){
        foreach(var path in imported)Room.Imported(path);
        foreach(var path in moved)Room.Imported(path);
    }
}
internal sealed class SaveHook:AssetModificationProcessor {
    static string[] OnWillSaveAssets(string[] paths){
        foreach(var path in paths)Room.Saved(path);
        return paths;
    }
}
internal static partial class Room {
    internal static bool assets {
        get=>SessionState.GetBool("KyCollab.assets",false);
        set{
            if(value==assets)return;
            SessionState.SetBool("KyCollab.assets",value);
            if(!value){AutoImport=false;Set("uploads","");ResetAssets();return;}
            if(!ready)return;
            foreach(var id in missing.Keys)RequestSource(id);
            foreach(var item in values.Where(x=>x.Key.StartsWith("a/",StringComparison.Ordinal)).ToArray())
                ApplyAsset(item.Key.Substring(2),item.Value);
        }
    }
    // This choice belongs to one live room on this editor. SessionState persists
    // through script compilation and Play, but never grants a future room trust.
    static string ImportScope=>code+"|"+ProjectGuid+"|"+name;
    static int trustRevision;
    static double importAfter;
    static readonly HashSet<string> autoQueue=new HashSet<string>();
    internal static bool AutoImport {
        get=>assets&&ready&&!InPlay&&code!=""&&Get("importScope")==ImportScope;
        set{
            trustRevision++;
            autoQueue.Clear();
            Set("importScope",value&&ready&&assets&&!InPlay&&code!=""?ImportScope:"");
            if(!AutoImport)return;
            autoQueue.UnionWith(reviews.Keys);
            importAfter=Now+.65;
        }
    }
    internal static int AutoPending=>autoQueue.Count;
    static bool OpenSceneFile(string path)=>path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)&&SceneManager.GetSceneByPath(path).isLoaded;
    static void AutoImportTick(){
        if(autoQueue.Count==0||!AutoImport||installing!=0||Now<importAfter||
            EditorApplication.isCompiling||EditorApplication.isUpdating||BusyApplying)return;
        // Coalesce script, assembly and helper arrivals into one AssetDatabase refresh.
        if(requested.Keys.Any(RequiresReview)||assembling.Keys.Any(RequiresReview))return;
        var batch=new Dictionary<string,byte[]>();
        foreach(string path in autoQueue){
            if(!reviews.TryGetValue(path,out var content)||!StillCurrent(path,content))continue;
            if(OpenSceneFile(path)){
                reviews.Remove(path);lastFile="Live scene kept open: "+path;continue;
            }
            batch[path]=content;
        }
        autoQueue.Clear();
        if(batch.Count==0)return;
        lastFile="Auto-importing "+batch.Count+" file(s)";
        Install(batch,true);
    }
    internal static bool autoSave {
        get=>SessionState.GetBool("KyCollab.saveAssets",false);
        set=>SessionState.SetBool("KyCollab.saveAssets",value);
    }
    static readonly Dictionary<int,double> changedAssets=new Dictionary<int,double>();
    internal static void AssetEdited(int instance){
        if(ready&&assets&&autoSave)changedAssets[instance]=Now+1;
    }
    static void SaveEdited(){
        if(!autoSave){changedAssets.Clear();return;}
        foreach(var item in changedAssets.Where(x=>x.Value<=Now).Take(4).ToArray()){
            changedAssets.Remove(item.Key);
            var obj=EditorUtility.InstanceIDToObject(item.Key);
            if(!obj||!EditorUtility.IsPersistent(obj)||!EditorUtility.IsDirty(obj)||obj is MonoScript||obj is AssetImporter)continue;
            string path=AssetDatabase.GetAssetPath(obj);
            if(!AllowedFile(path)||RequiresReview(path)||suppressed.ContainsKey(path)||requested.ContainsKey(path))continue;
            if(!(obj is Material||obj is ScriptableObject||obj is AnimationClip||obj is LightingSettings||
                path.EndsWith(".asset",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".controller",StringComparison.OrdinalIgnoreCase)))continue;
            AssetDatabase.SaveAssetIfDirty(obj);Saved(path);
        }
    }
    const int FileLimit=48*1024*1024;
    static readonly HashSet<string> extensions=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        ".mat",".prefab",".asset",".anim",".controller",".overridecontroller",".mask",".avatar",".playable",".signal",
        ".lighting",".rendertexture",".cubemap",".physicmaterial",".physicsmaterial2d",".terrainlayer",".brush",".giparams",
        ".flare",".guiskin",".spriteatlas",".spriteatlasv2",".preset",".mixer",".shadervariants",".vfx",".vfxoperator",".vfxblock",
        ".png",".jpg",".jpeg",".tga",".psd",".psb",".bmp",".gif",".tif",".tiff",".exr",".hdr",".iff",".pict",".dds",".ktx",".ktx2",".svg",
        ".fbx",".obj",".mtl",".dae",".3ds",".dxf",".blend",".gltf",".glb",".abc",".ply",".stl",".usd",".usda",".usdc",".usdz",
        ".wav",".mp3",".ogg",".aif",".aiff",".flac",".xm",".mod",".it",".s3m",".mp4",".mov",".webm",".avi",".ogv",".asf",
        ".ttf",".otf",".fontsettings",".uxml",".uss",".tss",".inputactions",".spriteLib",".spriteShape",".tile",".splines",
        ".shader",".shadergraph",".shadersubgraph",".hlsl",".cginc",".glslinc",".hlslinc",".compute",".raytrace",".cg",".glsl",
        ".spriteatlasvariant",".spriteanim",".spriteanimation",".texture2darray",".mesh",".animator",".terrain",".lightingdata",".shaderinclude",".shadergraphsubgraph",".mixercontroller",".scenetemplate",".timeline",".playableasset",".graph",".vfxgraph",".sbsar",".spine",".skel",".atlas",".tmx",".tsx",".ldtk",".ase",".aseprite",".kra",".xcf",".emf",".eot",".woff",".woff2",".srt",".vtt",".localization",".po",".mo",".tsv",".xml",".txt",".json",".csv",".yaml",".yml",".bytes",
        ".cs",".asmdef",".asmref",".unity"
    };
    static readonly HashSet<string> codeFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".cs",".asmdef",".asmref"};
    static readonly HashSet<string> resend=new HashSet<string>();
    static readonly HashSet<string> offeredSources=new HashSet<string>();
    static readonly HashSet<string> upload=new HashSet<string>();
    static readonly HashSet<string> inFlight=new HashSet<string>();
    static readonly Dictionary<string,double> saved=new Dictionary<string,double>();
    static readonly Dictionary<string,byte[]> suppressed=new Dictionary<string,byte[]>();
    internal static readonly Dictionary<string,byte[]> reviews=new Dictionary<string,byte[]>();
    static readonly Dictionary<string,byte[]> fileRevisions=new Dictionary<string,byte[]>();
    static bool StillCurrent(string path,byte[] data){
        if(!fileRevisions.TryGetValue(path,out var revision)||!values.TryGetValue("a/"+path,out var current)||revision!=current)return false;
        return current==data||deliveredAssets.TryGetValue(path,out var delivered)&&delivered==current;
    }
    static readonly Dictionary<string,byte[]> requested=new Dictionary<string,byte[]>();
    static readonly ConcurrentQueue<Action> work=new ConcurrentQueue<Action>();
    static volatile int generation;
    static Task jobs=Task.CompletedTask;
    internal static string lastFile="";
    static int installing;
    internal static bool Installing=>installing!=0;
    internal static int Queued=>upload.Count+inFlight.Count+saved.Count+requested.Count;
    internal static int PendingRefs=>deferred.Count;
    static void Background(Action job){
        int g=generation;
        jobs=jobs.ContinueWith(_=>{
            if(g!=generation)return;
            try{job();}catch(Exception e){work.Enqueue(()=>{if(g==generation)warning=e.Message;});}
        },TaskScheduler.Default);
    }
    static partial void ResetAssets(){
        generation++;autoQueue.Clear();installing=0;resend.Clear();offeredSources.Clear();scriptPaths.Clear();upload.Clear();reviews.Clear();suppressed.Clear();saved.Clear();inFlight.Clear();
        changedAssets.Clear();requested.Clear();fileRevisions.Clear();lastFile="";ClearChunks();while(work.TryDequeue(out _)){}
    }
    static bool AllowedFile(string path){
        if(!path.StartsWith("Assets/",StringComparison.Ordinal)||path.Length>480||!ProjectFiles.Safe(path)||
           !extensions.Contains(Path.GetExtension(path))||Regex.IsMatch(path,@"(^|[/._-])(credentials?|secrets?|privatekey|service-account|id_rsa|google-services)([._/-]|$)",RegexOptions.IgnoreCase))return false;
        string current="";
        foreach(string part in path.Split('/')){
            current=Path.Combine(current,part);
            if((Directory.Exists(current)||File.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return false;
        }
        return !File.Exists(path+".meta")||(File.GetAttributes(path+".meta")&FileAttributes.ReparsePoint)==0;
    }
    static void SaveUploads(){
        if(ready&&assets){
            var outstanding=unacked.Keys.Concat(pending.Keys).Where(k=>k.StartsWith("a/Assets/",StringComparison.Ordinal)).Select(k=>k.Substring(2));
            Set("uploads",string.Join("\n",upload.Concat(inFlight).Concat(saved.Keys).Concat(outstanding).Concat(slicing).Distinct()));
        }
    }
    static void RestoreUploads(){
        if(assets)foreach(string path in Get("uploads").Split('\n'))if(path.Length>0)upload.Add(path);
        Set("uploads","");
    }
    internal static void Imported(string path){
        if(InPlay)return;
        if(codeFiles.Contains(Path.GetExtension(path)))scriptPaths.Clear();
        if(!assets||!path.StartsWith("Assets/",StringComparison.Ordinal)||!extensions.Contains(Path.GetExtension(path)))return;
        if(ready){
            if(path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)&&SceneManager.GetSceneByPath(path).isLoaded)return;
            upload.Add(path);
        }else if(Get("token")!=""&&codeFiles.Contains(Path.GetExtension(path))){
            var edits=Get("uploads").Split('\n');
            if(!edits.Contains(path))Set("uploads",Get("uploads")+"\n"+path);
        }
    }
    internal static void Saved(string path){
        if(InPlay)return;
        if(!ready||!assets||!path.StartsWith("Assets/",StringComparison.Ordinal)||!extensions.Contains(Path.GetExtension(path)))return;
        if(path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)){
            if(!values.ContainsKey("s/"+AssetDatabase.AssetPathToGUID(path)))saved[path]=Now+.6;
        }else saved[path]=Now+.6;
    }
    static void QueueDependencies(string path){
        if(string.IsNullOrEmpty(path))return;
        foreach(var dep in AssetDatabase.GetDependencies(path,true))
            if(!dep.EndsWith(".unity",StringComparison.OrdinalIgnoreCase))Imported(dep);
    }
    static void RequestSource(string id){
        if(assets&&id.Length<160)Put("a/!need/"+id,new byte[]{1});
    }
    static void OfferSource(MonoBehaviour behaviour){
        string path=SourcePath(behaviour);
        if(!path.StartsWith("Assets/",StringComparison.Ordinal)||!offeredSources.Add(path))return;
        foreach(string source in RelatedScripts(path))Imported(source);
    }
    static IEnumerable<string> RelatedScripts(string path){
        yield return path;
        // Ship small related script groups together, including custom inspectors and helper types.
        string folder=Path.GetDirectoryName(path)?.Replace('\\','/');
        if(folder!=null&&folder.StartsWith("Assets/",StringComparison.Ordinal)){
            var group=AssetDatabase.FindAssets("t:MonoScript",new[]{folder}).Select(AssetDatabase.GUIDToAssetPath)
                .Where(p=>p.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).Take(25).ToArray();
            if(group.Length<=24)foreach(var sibling in group)yield return sibling;
        }
        var asm=UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(path);
        if(!string.IsNullOrEmpty(asm))yield return asm;
    }
    internal static string[] ScriptsFor(GameObject go){
        if(!go)return Array.Empty<string>();
        return go.GetComponents<MonoBehaviour>().Where(c=>c).Select(SourcePath)
            .Where(p=>p.StartsWith("Assets/",StringComparison.Ordinal)).Distinct()
            .SelectMany(RelatedScripts).Distinct().Where(p=>AllowedFile(p)&&File.Exists(p)).OrderBy(p=>p).ToArray();
    }
    internal static void SendObjectScripts(){
        var paths=ScriptsFor(Selection.activeGameObject);
        if(paths.Length==0){warning="Select a scene object with project scripts, or send a folder from the Project window.";return;}
        if(EditorUtility.DisplayDialog("Send scripts for selection?",string.Join("\n",paths)+"\nEditors with auto-import enabled will load this code.","Send","Cancel"))
            SendAgain(paths);
    }
    internal static void SendAgain(IEnumerable<string> paths){
        if(!ready||!assets)return;
        foreach(var path in paths){resend.Add(path);upload.Add(path);}
        lastFile="Requested resend of "+resend.Count+" files";
    }
    internal static void CheckSharedScripts(){
        if(!ready||!assets)return;
        int count=0;
        foreach(var entry in values.ToArray()){
            if(!entry.Key.StartsWith("a/Assets/",StringComparison.Ordinal)||entry.Value.Length==0||
                !codeFiles.Contains(Path.GetExtension(entry.Key)))continue;
            var path=entry.Key.Substring(2);
            deliveredAssets.Remove(path);
            ApplyAsset(path,entry.Value);count++;
        }
        foreach(string id in missing.Keys)RequestSource(id);
        lastFile=count==0?"No scripts shared yet. Ask the sender to select the object and send its scripts.":"Checking "+count+" shared code files";
    }
    [MenuItem("Assets/KyCollab/Send selected files and dependencies",true)]
    static bool CanShare()=>ready&&assets&&Selection.assetGUIDs.Length>0;
    [MenuItem("Assets/KyCollab/Send selected files and dependencies")]
    static void ShareSelected(){
        if(!CanShare())return;
        var files=new HashSet<string>();
        foreach(string guid in Selection.assetGUIDs){
            string path=AssetDatabase.GUIDToAssetPath(guid);
            if(!path.StartsWith("Assets/",StringComparison.Ordinal))continue;
            if(AssetDatabase.IsValidFolder(path)){
                foreach(string id in AssetDatabase.FindAssets("",new[]{path}))files.Add(AssetDatabase.GUIDToAssetPath(id));
            }else files.Add(path);
        }
        files.UnionWith(AssetDatabase.GetDependencies(files.ToArray(),true));
        files.RemoveWhere(p=>!AllowedFile(p)||!File.Exists(p));
        if(files.Count==0){warning="Select supported files under Assets.";return;}
        if(!EditorUtility.DisplayDialog("Send saved assets?",files.Count+" files with dependencies. Check for private data. Trusted rooms may import code and scenes automatically.","Send","Cancel"))return;
        SendAgain(files);
    }
    static partial void AssetTick(){
        double until=Now+.003;
        for(int i=0;i<6&&Now<until&&work.TryDequeue(out var task);i++)task();
        if(!assets)return;
        AutoImportTick();
        SaveEdited();
        foreach(var pair in saved.Where(x=>Now>=x.Value).ToArray()){upload.Add(pair.Key);saved.Remove(pair.Key);}
        if(link.Congested||slicing.Count>=2||inFlight.Count>=4)return;
        foreach(string item in upload.Where(path=>!inFlight.Contains(path)).Take(4-inFlight.Count).ToArray()){
            string path=item;
            if(inFlight.Contains(path))continue;
            upload.Remove(path);inFlight.Add(path);bool force=resend.Remove(path);int g=generation;
            Background(()=>{
                try{
                    if(!AllowedFile(path)||!File.Exists(path)||!File.Exists(path+".meta"))return;
                    if(new FileInfo(path).Length+new FileInfo(path+".meta").Length+8>FileLimit)
                        throw new IOException("Over 48 MiB, use Refresh shared copy • "+path);
                    var bytes=Wire.Pack(w=>{w.Blob(File.ReadAllBytes(path));w.Blob(File.ReadAllBytes(path+".meta"));});
                    work.Enqueue(()=>{
                        if(g!=generation)return;
                        if(suppressed.TryGetValue(path,out var cached)){
                            suppressed.Remove(path);if(!force&&EqualBytes(cached,bytes))return;
                        }
                        PublishAsset(path,bytes,force);
                    });
                }finally{work.Enqueue(()=>{if(g==generation)inFlight.Remove(path);});}
            });
        }
    }
    static partial void ApplyAsset(string path,byte[] bytes){
        if(!assets||ConsumeChunk(path,bytes)||bytes.Length==0)return;
        if(path.StartsWith("!need/",StringComparison.Ordinal)){
            string id=path.Substring(6);
            if(values.TryGetValue("c/"+id,out var record)&&record.Length>0&&
                Identity.Find(id) is MonoBehaviour source&&source&&Eligible(source.gameObject))OfferSource(source);
            return;
        }
        ReceiveFile(path,bytes);
    }
    static bool RequiresReview(string path)=>codeFiles.Contains(Path.GetExtension(path))||path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase);
    static string GuidOf(byte[] meta){
        var match=Regex.Match(Encoding.UTF8.GetString(meta),@"(?m)^guid: ([a-f0-9]{32})\s*$");
        if(!match.Success)throw new IOException("Invalid asset metadata");
        return match.Groups[1].Value;
    }
    static void ReceiveFile(string path,byte[] bytes){
        if(!assets||bytes.Length>FileLimit||!AllowedFile(path))return;
        int g=generation;
        if(!values.TryGetValue("a/"+path,out var revision))return;
        fileRevisions[path]=revision;
        autoQueue.Remove(path);reviews.Remove(path);requested[path]=bytes;
        Background(()=>{
            try{
            using(var r=Wire.Read(bytes)){
                var file=r.Blob();var meta=r.Blob();var guid=GuidOf(meta);
                bool same=File.Exists(path)&&File.Exists(path+".meta")&&EqualBytes(File.ReadAllBytes(path),file)&&EqualBytes(File.ReadAllBytes(path+".meta"),meta);
                work.Enqueue(()=>{
                    if(g!=generation||!requested.TryGetValue(path,out var latest)||latest!=bytes)return;
                    requested.Remove(path);
                    if(same||!StillCurrent(path,bytes))return;
                    string existing=AssetDatabase.GUIDToAssetPath(guid);
                    if(!string.IsNullOrEmpty(existing)&&existing!=path){
                        warning="Asset moved. Match this path first: "+existing+" → "+path;return;
                    }
                    if(RequiresReview(path)){
                        reviews[path]=bytes;
                        if(AutoImport){autoQueue.Add(path);importAfter=Now+.65;}
                        return;
                    }
                    Install(new Dictionary<string,byte[]>{{path,bytes}});
                });
            }
            }catch{
                work.Enqueue(()=>{if(g==generation&&requested.TryGetValue(path,out var item)&&item==bytes)requested.Remove(path);});
                throw;
            }
        });
    }
    internal static string Script(byte[] bytes){
        using(var r=Wire.Read(bytes))return Encoding.UTF8.GetString(r.Blob());
    }
    internal static void Approve(string path=null){
        var batch=reviews.Where(k=>path==null||path==k.Key).ToDictionary(k=>k.Key,k=>k.Value);
        if(batch.Count!=0)Install(batch);
    }
    static void Install(Dictionary<string,byte[]> files,bool automatic=false){
        int g=generation,approval=trustRevision;
        var expected=files.Keys.ToDictionary(p=>p,p=>fileRevisions.TryGetValue(p,out var revision)?revision:null);
        installing++;
        string backup="Library/KyCollabBackups/"+Guid.NewGuid().ToString("N")+"/";
        Background(()=>{
            try{
            foreach(var item in files){
                if(g!=generation||!AllowedFile(item.Key))return;
                using(var r=Wire.Read(item.Value)){
                    var file=r.Blob();var meta=r.Blob();string path=item.Key;
                    if(File.Exists(path+".meta")&&GuidOf(File.ReadAllBytes(path+".meta"))!=GuidOf(meta))
                        throw new IOException("Different local GUID • "+path);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup+path));
                    File.WriteAllBytes(backup+path+".incoming",file);
                    File.WriteAllBytes(backup+path+".meta.incoming",meta);
                }
            }
            work.Enqueue(()=>{
                if(g!=generation||automatic&&(!AutoImport||approval!=trustRevision))return;
                var imports=new List<string>();
                AssetDatabase.StartAssetEditing();
                try{
                    foreach(var item in files){
                        string path=item.Key;
                        if(!AllowedFile(path)||requested.ContainsKey(path)||!StillCurrent(path,item.Value)||fileRevisions[path]!=expected[path])continue;
                        if(RequiresReview(path)&&(!reviews.TryGetValue(path,out var current)||current!=item.Value))continue;
                        if(OpenSceneFile(path)){
                            warning="Close the scene before importing a saved copy • "+path;continue;
                        }
                        if(File.Exists(path+".meta")&&GuidOf(File.ReadAllBytes(path+".meta"))!=GuidOf(File.ReadAllBytes(backup+path+".meta.incoming"))){
                            warning="Different local GUID • "+path;continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        // If the asset is locked, restore its original sidecar as well.
                        string side=path+".meta";
                        bool existed=File.Exists(side);
                        try{
                            if(existed)File.Replace(backup+side+".incoming",side,backup+side);
                            else File.Move(backup+side+".incoming",side);
                            try{
                                if(File.Exists(path))File.Replace(backup+path+".incoming",path,backup+path);
                                else File.Move(backup+path+".incoming",path);
                            }catch{
                                if(existed)File.Replace(backup+side,side,null);
                                else File.Move(side,backup+side+".incoming");
                                throw;
                            }
                        }catch(IOException ex){warning="Could not update "+path+" • "+ex.Message;continue;}
                        reviews.Remove(path);suppressed[path]=item.Value;
                        AssetDatabase.ImportAsset(path);
                        imports.Add(path);lastFile="Received "+path;
                        if(debug)Debug.Log("KyCollab "+lastFile);
                    }
                }catch(Exception e){warning="Import stopped • "+e.Message;}
                finally{AssetDatabase.StopAssetEditing();}
                retryRefs=0;
                foreach(var path in imports){
                    HierarchyImported(path);
                    if(path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase))structure=rescan=true;
                }
            });
            }finally{work.Enqueue(()=>{if(g==generation)installing--;});}
        });
    }
}
internal sealed partial class Panel {
    Vector2 scroll;
    string reviewPath="";
    string previewText;
    byte[] previewFile;
    void AssetSwitch(){
        Room.assets=EditorGUILayout.ToggleLeft("Sync assets with trusted collaborators",Room.assets);
    }
    partial void Extra(){
        AssetSwitch();
        if(Room.assets)EditorGUILayout.HelpBox("Saved files can replace local assets. Adding a script can share related scripts in small folders. Choose automatic or manual code and scene imports in Users after connecting.",MessageType.Warning);
    }
    void Reviews(){
        Gap();Rule();AssetSwitch();
        if(Room.assets){
            bool automatic=EditorGUILayout.ToggleLeft("Auto-import code and scenes in this room",Room.AutoImport);
            if(automatic!=Room.AutoImport)Room.AutoImport=automatic;
            Hint(automatic?"All room members can send code that runs on this PC. Open scenes stay live.":"Only enable auto-import if you trust everyone in the room. Unity can run their code.");
        }
        if(Room.missing.Count!=0){
            var list=Room.missing.Values.Distinct().ToArray();
            EditorGUILayout.HelpBox("Waiting for "+list.Length+" component types\n"+string.Join("\n",list.Take(5))+
                "\nEnable sync on both sides. Import missing code or install its package, then check the Console.",MessageType.Warning);
            if(GUILayout.Button("Retry missing components"))Room.RetryMissing();
        }
        if(!Room.assets){Hint("Scene edits only. Enable on both sides for saved assets and code.");return;}
        EditorGUILayout.BeginHorizontal();
        if(GUILayout.Button("Check shared scripts"))Room.CheckSharedScripts();
        if(GUILayout.Button("Send selected scripts"))Room.SendObjectScripts();
        EditorGUILayout.EndHorizontal();
        Room.autoSave=EditorGUILayout.ToggleLeft("Auto-save edited data assets after 1 second",Room.autoSave);
        if(Room.PendingHierarchy>0)Hint(Room.PendingHierarchy+" hierarchy changes waiting for scenes, parents or prefabs");
        if(Room.Queued>0)Hint(Room.Queued+" files queued");
        if(Room.lastFile!="")Hint(Room.lastFile);
        if(Room.PendingRefs>0)Hint(Room.PendingRefs+" references or scene settings waiting");
        if(Room.AutoImport&&Room.AutoPending>0){Hint("Waiting to import "+Room.AutoPending+" file(s) together");return;}
        if(Room.AutoImport&&Room.Installing)return;
        if(Room.reviews.Count==0)return;
        Gap();GUILayout.Label((Room.AutoImport?"Needs attention":"Review incoming files")+"  ·  "+Room.reviews.Count,Label(13,true));
        var paths=Room.reviews.Keys.OrderBy(p=>p).ToArray();
        int index=Math.Max(0,Array.IndexOf(paths,reviewPath));
        reviewPath=paths[EditorGUILayout.Popup(index,paths)];
        var bytes=Room.reviews[reviewPath];
        if(previewFile!=bytes){
            previewFile=bytes;
            previewText=bytes.Length>256*1024?"Large file • "+(bytes.Length/1024)+" KiB":Room.Script(bytes);
            scroll=Vector2.zero;
        }
        Hint(reviewPath);
        scroll=EditorGUILayout.BeginScrollView(scroll,GUILayout.Height(120));
        EditorGUILayout.SelectableLabel(previewText,EditorStyles.textArea,GUILayout.Height(Math.Max(130,Math.Min(30000,previewText.Split('\n').Length*17))));
        EditorGUILayout.EndScrollView();
        Hint("Scripts can run in the Editor. Only import code you trust.");
        EditorGUILayout.BeginHorizontal();
        if(GUILayout.Button("Import selected"))Room.Approve(reviewPath);
        if(GUILayout.Button("Skip"))Room.reviews.Remove(reviewPath);
        EditorGUILayout.EndHorizontal();
        if(paths.Length>1&&GUILayout.Button("Review and import all ("+paths.Length+")")&&
            EditorUtility.DisplayDialog("Trust these files?",string.Join("\n",paths.Take(12))+
                (paths.Length>12?"\n… and "+(paths.Length-12)+" more":"")+"\nCode can run on this PC. Import together and recompile?","Import all","Cancel"))Room.Approve();
    }
}
}
