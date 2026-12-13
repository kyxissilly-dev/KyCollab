using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
namespace KyCollab {
[InitializeOnLoad]
internal static partial class Room {
    internal static string status="Offline",name="",code="",warning="";
    internal static bool ready,debug;
    static Link link;
    static double next,heartbeat,nextPing,retry,lastPong;
    internal static string overlap="";
    internal static int ping;
    internal static bool Active=>link!=null||retry>0;
    const string Prefix="KyCollab.v1.";
    static string Get(string key)=>SessionState.GetString(Prefix+key,"");
    static void Set(string key,string val)=>SessionState.SetString(Prefix+key,val);
    static double Now=>EditorApplication.timeSinceStartup;
    static Room(){
        EditorApplication.update+=Tick;
        AssemblyReloadEvents.beforeAssemblyReload+=()=>{link?.Close();};
        EditorApplication.quitting+=()=>link?.Close();
        SceneView.duringSceneGui+=Draw;
        EditorApplication.hierarchyWindowItemOnGUI+=Row;
        if(Get("token")!="")retry=Now+1;
        Setup();
    }
    static partial void Setup();
    static partial void ResetSync();
    static partial void Seed();
    static partial void Receive(BinaryReader r);
    static partial void Sync();
    static partial void Restore();
    internal static void Leave(string reason="Offline"){
        Set("uploads","");events.Clear();shared=false;ProjectSync.Cancel();ProjectSync.Clear();ProjectSync.publish=ProjectSync.owner=false;
        link?.Close();link=null;ready=false;retry=0;peers.Clear();ResetSync();
        Set("token","");code="";status=reason;SceneView.RepaintAll();EditorApplication.RepaintHierarchyWindow();
    }
    internal static void Connect(int mode,string user,string password,string room,string roomPass){
        string guid=mode==2?Get("project"):AssetDatabase.AssetPathToGUID(SceneManager.GetActiveScene().path);
        if(string.IsNullOrEmpty(guid)){status="Save the active scene first.";return;}
        if(mode!=2)Set("project",guid);
        retry=0;ready=false;ResetSync();peers.Clear();status="Connecting…";warning="";
        link=new Link(Wire.Pack(w=>{w.Write((byte)1);w.Write(mode);w.Str(user);w.Str(password);w.Str(room.Trim().ToUpperInvariant());w.Str(roomPass);w.Str(guid);}));
        lastPong=Now;
    }
    static void Handle(byte[] b){
        using(var r=Wire.Read(b))switch(r.ReadByte()){
            case 2:
                code=r.Str();Set("code",code);Set("token",r.Str());name=r.Str();Set("name",name);
                status="Synchronizing…";
                Welcome(r);
                break;
            case 3:var reason=r.Str();if(reason.StartsWith("Sign in again"))Account.Clear();Leave(reason);break;
            case 15:Activity(r);break;
            case 4:ReadPeer(r);break;
            case 5:peers.Remove(r.Str());EditorApplication.RepaintHierarchyWindow();SceneView.RepaintAll();break;
            case 6:ping=(int)((Now-r.ReadDouble())*1000);lastPong=Now;break;
            case 8:Receive(r);break;
            case 9:Restore();break;
            case 11:ready=true;RestoreUploads();ProjectSync.Ready(Get("token"));status="Connected";lastPong=Now;break;
            case 12:waiting=null;warning="Undo skipped because another edit won on "+r.Str();break;
        }
    }
    static void Tick(){
        if(EditorApplication.isPlayingOrWillChangePlaymode||EditorApplication.isCompiling)return;
        try{
            if(retry>0&&Now>=retry)Connect(2,Get("name"),Get("token"),Get("code"),"");
            if(link==null)return;
            double until=Now+0.006;
            while(link!=null&&Now<until&&link.input.TryDequeue(out byte[] b))Handle(b);
            if(link==null)return;
            if(link.error!=null||Now-lastPong>45){
                status=link.error??"Timed out";link.Close();link=null;ready=false;
                if(Get("token")!=""){retry=Now+3;status+=" • retrying";}return;
            }
            if(seeding!=null){AdvanceSeed();lastPong=Now;return;}
            if(!ready||Now<next)return;
            next=Now+0.04;
            if(Now>=nextPing){nextPing=Now+2;link.Send(Wire.Pack(w=>{w.Write((byte)6);w.Write(Now);}));}
            if(Now>=heartbeat){heartbeat=Now+0.1;Presence();}
            Sync();
        }catch(Exception e){Debug.LogException(e);Leave("Stopped • "+e.Message);}
    }
    internal class Peer {
        internal Vector3 pivot;
        internal Quaternion rotation;
        internal float size;
        internal string selection,label;
        internal Color color;
        internal void Jump(){SceneView.lastActiveSceneView?.LookAt(pivot,rotation,size);}
    }
    internal static readonly Dictionary<string,Peer> peers=new Dictionary<string,Peer>();
    static void Presence(){
        var view=SceneView.lastActiveSceneView;
        if(!view)return;
        var go=Selection.activeGameObject;
        overlap="";
        if(go)foreach(var pair in peers)if(pair.Value.selection==Identity.Id(go))overlap=pair.Key+" also selected "+go.name;
        link.Send(Wire.Pack(w=>{w.Write((byte)4);w.Vec(view.pivot);w.Rot(view.rotation);w.Write(view.size);
            w.Str(go?Identity.Id(go):"");w.Str(go?go.name.Substring(0,Math.Min(100,go.name.Length)):"");}));
    }
    static void ReadPeer(BinaryReader r){
        string user=r.Str();
        uint hash=0;foreach(char c in user)hash=hash*31+c;
        var p=new Peer{pivot=r.Vec(),rotation=r.Rot().normalized,size=r.ReadSingle(),selection=r.Str(),label=r.Str(),color=Color.HSVToRGB(hash%359/359f,.66f,1)};
        peers[user]=p;SceneView.RepaintAll();EditorApplication.RepaintHierarchyWindow();
    }
    static void Row(int id,Rect rect){
        foreach(var pair in peers){
            var go=Identity.Find(pair.Value.selection) as GameObject;
            if(!go||go.GetInstanceID()!=id)continue;
            Color c=pair.Value.color;c.a=.22f;EditorGUI.DrawRect(rect,c);GUI.Label(new Rect(rect.xMax-86,rect.y,86,rect.height),pair.Key,EditorStyles.miniBoldLabel);
        }
    }
    static void Draw(SceneView view){
        if(Event.current.type!=EventType.Repaint)return;
        foreach(var pair in peers){
            var p=pair.Value;var pos=p.pivot-p.rotation*Vector3.forward*p.size*2;
            using(new Handles.DrawingScope(p.color)){
                Handles.ConeHandleCap(0,pos,p.rotation,HandleUtility.GetHandleSize(pos)*.22f,EventType.Repaint);
                Handles.DrawDottedLine(pos,p.pivot,5);Handles.Label(pos,pair.Key);
                var go=Identity.Find(p.selection) as GameObject;
                if(!go)continue;
                var bounds=new Bounds(go.transform.position,Vector3.one*.1f);
                foreach(var renderer in go.GetComponentsInChildren<Renderer>())bounds.Encapsulate(renderer.bounds);
                Handles.DrawWireCube(bounds.center,bounds.size);Handles.Label(bounds.max,pair.Key+" · "+p.label);
            }
        }
    }
}
internal static partial class Identity {
    internal static Func<UnityEngine.Object,string> Id=o=>GlobalObjectId.GetGlobalObjectIdSlow(o).ToString();
    internal static Func<string,UnityEngine.Object> Find=id=>GlobalObjectId.TryParse(id,out var g)?GlobalObjectId.GlobalObjectIdentifierToObjectSlow(g):null;
}
}
