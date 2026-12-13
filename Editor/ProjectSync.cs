using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace KyCollab {
[InitializeOnLoad]
internal static class ProjectSync {
    internal static bool publish,owner;
    internal static string report="",folder="";
    static string ticket,user,code,scene;
    static CancellationTokenSource stop;
    internal static bool Busy=>stop!=null;
    static string Key(string path)=>"KyCollab.open."+Path.GetFullPath(path).Replace('\\','/').TrimEnd('/').ToLowerInvariant();
    static ProjectSync(){
        AssemblyReloadEvents.beforeAssemblyReload+=Cancel;
        EditorApplication.quitting+=Cancel;
        EditorApplication.delayCall+=Resume;
    }
    static void Resume(){
        var key=Key(Path.GetDirectoryName(Application.dataPath));
        if(!EditorPrefs.HasKey(key))return;
        string[] a=EditorPrefs.GetString(key).Split('|');EditorPrefs.DeleteKey(key);
        if(a.Length!=5||!File.Exists(a[3])||!a[3].StartsWith("Assets/")||!a[3].EndsWith(".unity"))return;
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
        EditorSceneManager.OpenScene(a[3],OpenSceneMode.Single);
        Room.assets=a[4]=="1";
        Room.ResumeProject(a[0],a[1],a[2]);
        EditorWindow.GetWindow<Panel>("KyCollab").Show();
    }
    internal static void Cancel(){stop?.Cancel();}
    internal static void Open(){
        if(Busy||folder=="")return;
        if(!EditorUtility.DisplayDialog("Open the downloaded project?",
          "Unity will resolve packages, compile scripts and may run editor code and native plugins. Open only if you trust the host and have reviewed the project.\n\n"+folder,"Trust and open","Cancel"))return;
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
        EditorPrefs.SetString(Key(folder),string.Join("|",user,ticket,code,scene,Room.assets?"1":"0"));
        EditorApplication.OpenProject(folder);
    }
    internal static void Ready(string token){
        if(!publish)return;
        publish=false;Share(token);
    }
    internal static void Share(string token){
        if(Busy)return;
        string root=Path.GetDirectoryName(Application.dataPath),active=SceneManager.GetActiveScene().path,version=Application.unityVersion;
        if(!active.StartsWith("Assets/")||AssetDatabase.AssetPathToGUID(active)!=Room.ProjectGuid){report="Reopen the original saved host scene before sharing.";return;}
        Run(async(c,show)=>{
            using(var files=new ProjectFiles(token,c,show))await files.Upload(root,active,version);
        });
    }
    internal static void Fetch(int mode,string username,string password,string room,string roomPass,string parent){
        if(Busy)return;
        folder="";string roomCode=room.Trim().ToUpperInvariant();
        string cache=Path.Combine(Path.GetDirectoryName(Application.dataPath),"Library","KyCollabCache");
        string target=Path.Combine(parent,"KyCollab-"+Guid.NewGuid().ToString("N").Substring(0,10));
        Run(async(c,show)=>{
            var auth=new Link(Wire.Pack(w=>{w.Write((byte)1);w.Write(mode);w.Str(username);w.Str(password);w.Str(roomCode);w.Str(roomPass);w.Str("@copy");}));
            string token,guid;
            try{
                byte[] data;var end=DateTime.UtcNow.AddSeconds(30);
                while(!auth.input.TryDequeue(out data)){
                    if(auth.error!=null||DateTime.UtcNow>end)throw new IOException(auth.error??"Sign-in timeout");
                    await Task.Delay(40,c);
                }
                using(var r=Wire.Read(data)){
                    int op=r.ReadByte();if(op==3)throw new IOException(r.Str());
                    if(op!=13)throw new IOException("Project downloads unavailable on this relay.");
                    code=r.Str();token=r.Str();user=r.Str();guid=r.Str();
                }
            }finally{auth.Close();}
            using(var files=new ProjectFiles(token,c,show)){
                show("Checking the host's project…");
                await files.Download(target,cache,guid);
                ticket=await files.Ticket();scene=files.scene;folder=target;
            }
        });
    }
    static async void Run(Func<CancellationToken,Action<string>,Task> job){
        stop=new CancellationTokenSource();var source=stop;
        report="Connecting…";
        try{await Task.Run(()=>job(source.Token,message=>report=message));}
        catch(OperationCanceledException){report="Canceled. Verified blocks retained.";}
        catch(Exception e){report=e.GetBaseException().Message;}
        finally{stop=null;source.Dispose();}
    }
}
internal static partial class Room {
    internal static string ProjectGuid=>Get("project");
    internal static void PublishProject()=>ProjectSync.Share(Get("token"));
    internal static void ResumeProject(string username,string ticket,string room){
        Set("project",AssetDatabase.AssetPathToGUID(SceneManager.GetActiveScene().path));
        Connect(2,username,ticket,room,"");
    }
}
internal sealed partial class Panel {
    bool shareProject;
    void TransferControls(){
        if(ProjectSync.report!="")EditorGUILayout.HelpBox(ProjectSync.report,MessageType.Info);
        if(ProjectSync.Busy){
            if(GUILayout.Button("Cancel transfer"))ProjectSync.Cancel();
        }else if(ProjectSync.folder!=""&&!Room.Active){
            EditorGUILayout.SelectableLabel(ProjectSync.folder,GUILayout.Height(20));
            if(GUILayout.Button("Review downloaded files"))EditorUtility.RevealInFinder(ProjectSync.folder);
            if(GUILayout.Button("Open project and join",GUILayout.Height(27)))ProjectSync.Open();
        }
    }
    void GetProject(){
        string parent=EditorUtility.OpenFolderPanel("Choose a parent folder for a new project",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"");
        if(string.IsNullOrEmpty(parent))return;
        string root=Path.GetFullPath(Path.GetDirectoryName(Application.dataPath)).Replace('\\','/')+"/";
        if((Path.GetFullPath(parent).Replace('\\','/')+"/").StartsWith(root,StringComparison.OrdinalIgnoreCase)){
            ProjectSync.report="Choose a folder outside this Unity project.";return;
        }
        EditorPrefs.SetString("KyCollab.username",user);
        ProjectSync.Fetch(register?1:0,user.Trim(),password,room,lockText,parent);
        register=false;password=lockText="";
    }
}
}
