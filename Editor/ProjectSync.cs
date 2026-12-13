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
    internal static ProjectPatch update;
    static string publisher;
    internal static string LastRoom=>EditorPrefs.GetString(Key(Path.GetDirectoryName(Application.dataPath))+".room","");
    internal static void RememberRoom()=>EditorPrefs.SetString(Key(Path.GetDirectoryName(Application.dataPath))+".room",Room.code);
    internal static string Home=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"KyCollab");
    internal static void Clear(){update=null;report=folder=ticket=user=code=scene="";}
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
        if(update!=null&&update.Count>0){
            string message=update.Count+" changed files. Originals will be backed up under Library/KyCollabBackups. Updated scripts and plugins can run when Unity opens.";
            if(update.conflicts.Count>0)message+="\n\n"+update.conflicts.Count+" files also differ locally, including "+update.conflicts[0]+". The host version will replace them in this copy.";
            if(!EditorUtility.DisplayDialog("Update your saved copy?",message,"Back up and update","Cancel"))return;
        }else if(!EditorUtility.DisplayDialog("Open the downloaded project?",
          "Unity will resolve packages, compile scripts and may run editor code and native plugins. Open only if you trust the host and have reviewed the project.\n\n"+folder,"Trust and open","Cancel"))return;
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
        if(update!=null&&update.Count>0){
            try{
                AssetDatabase.DisallowAutoRefresh();
                update.Apply(publisher);
            }catch(Exception e){report=e.Message;return;}
            finally{AssetDatabase.AllowAutoRefresh();}
        }
        EditorPrefs.SetString(Key(folder),string.Join("|",user,ticket,code,scene,Room.assets?"1":"0"));
        EditorApplication.OpenProject(folder);
    }
    internal static void Ready(string token){
        RememberRoom();
        if(!publish)return;
        publish=false;Share(token);
    }
    internal static void Share(string token){
        if(Busy)return;
        string root=Path.GetDirectoryName(Application.dataPath),active=SceneManager.GetActiveScene().path,version=Application.unityVersion;
        if(!active.StartsWith("Assets/")||AssetDatabase.AssetPathToGUID(active)!=Room.ProjectGuid){report="Reopen the original saved host scene before sharing.";return;}
        Run(async(c,show)=>{
            using(var files=new ProjectFiles(token,c,show))await files.Upload(root,active,version);c.ThrowIfCancellationRequested();Room.shared=true;
        });
    }
    internal static void Fetch(string room,string roomPass){
        var username=Account.Name;var password=Account.Token;const int mode=3;
        string parent=Home;
        string root=Path.GetDirectoryName(Application.dataPath);
        if((Path.GetFullPath(parent).Replace('\\','/')+"/").StartsWith(Path.GetFullPath(root).Replace('\\','/')+"/",StringComparison.OrdinalIgnoreCase))
            parent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KyCollab","Projects");
        string localGuid=AssetDatabase.AssetPathToGUID(SceneManager.GetActiveScene().path);
        Room.status="Offline";Room.warning="";
        if(Busy)return;
        update=null;folder="";string roomCode=room.Trim().ToUpperInvariant();
        string cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KyCollab","Blocks");
        string target=Path.Combine(parent,roomCode+"-"+Guid.NewGuid().ToString("N").Substring(0,6));
        string join=null;
        Run(async(c,show)=>{
            var auth=new Link(Wire.Pack(w=>{w.Write((byte)1);w.Write(mode);w.Str(username);w.Str(password);w.Str(roomCode);w.Str(roomPass);w.Str("@copy");}));
            string token,guid;bool shared=true;publisher="";
            try{
                byte[] data;var end=DateTime.UtcNow.AddSeconds(30);
                while(!auth.input.TryDequeue(out data)){
                    if(auth.error!=null||DateTime.UtcNow>end)throw new IOException(auth.error??"Sign-in timeout");
                    await Task.Delay(40,c);
                }
                using(var r=Wire.Read(data)){
                    int op=r.ReadByte();if(op==3)throw new IOException(r.Str());
                    if(op!=13)throw new IOException("Project downloads unavailable on this relay.");
                    code=r.Str();token=r.Str();user=r.Str();guid=r.Str();if(r.BaseStream.Position<data.Length){publisher=r.Str();shared=r.ReadInt32()!=0;}
                }
            }finally{auth.Close();}
            if(guid==localGuid&&guid!=""&&(!shared||!string.Equals(Path.GetDirectoryName(root),parent,StringComparison.OrdinalIgnoreCase))){join=token;return;}
            using(var files=new ProjectFiles(token,c,show)){
                show("Checking the host's project…");
                await files.Download(target,cache,guid,parent,root,publisher);
                update=files.patch;
                if(update!=null&&update.Count==0&&guid==localGuid&&string.Equals(root,files.resultRoot,StringComparison.OrdinalIgnoreCase)){
                    update.Save(publisher);join=token;return;
                }
                ticket=await files.Ticket();scene=files.scene;c.ThrowIfCancellationRequested();folder=files.resultRoot;
            }
        },()=>{if(join!=null){report="";Room.ResumeProject(user,join,code);}});
    }
    static async void Run(Func<CancellationToken,Action<string>,Task> job,Action done=null){
        stop=new CancellationTokenSource();var source=stop;
        report="Connecting…";
        try{await Task.Run(()=>job(source.Token,message=>report=message));source.Token.ThrowIfCancellationRequested();done?.Invoke();}
        catch(OperationCanceledException){report="Canceled. Verified blocks retained.";}
        catch(Exception e){string reason=e.GetBaseException().Message;if(reason.StartsWith("Sign in again"))Account.Clear();report=reason;}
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
}