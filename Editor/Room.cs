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
    static int failures;
    static byte[] lastPresence;
    static double repeatPresence;
    internal static string Progress=>Backlog>0?"Applying "+Backlog+" changes":link?.Congested==true?"Catching up on uploads":scan!=null?"Checking hierarchy":"";
    static double next,heartbeat,nextPing,retry,lastPong;
    internal static string overlap="";
    internal static int ping;
    internal static bool Active=>suspended||link!=null||retry>0;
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
        SetupPlay();
        if(!suspended&&Get("token")!="")retry=Now+1;
        Setup();
    }
    static partial void Setup();
    static partial void ResetSync();
    static partial void Seed();
    static partial void Receive(BinaryReader r);
    static partial void Sync();
    static partial void Restore();
    internal static void Leave(string reason="Offline"){
        AutoImport=false;
        playRequested=playArmed=suspended=returning=false;Set("paused","");
        Set("uploads","");events.Clear();shared=false;ProjectSync.Cancel();ProjectSync.Clear();ProjectSync.publish=ProjectSync.owner=false;
        link?.Close();link=null;ready=false;retry=0;peers.Clear();ResetSync();
        Set("token","");code="";status=reason;SceneView.RepaintAll();EditorApplication.RepaintHierarchyWindow();
    }
    internal static void Connect(int mode,string user,string password,string room,string roomPass){
        if(InPlay){warning="Leave Play Mode to connect.";return;}
        string guid=mode==2?Get("project"):AssetDatabase.AssetPathToGUID(SceneManager.GetActiveScene().path);
        if(string.IsNullOrEmpty(guid)){status="Save the active scene first.";return;}
        if(mode!=2)Set("project",guid);
        if(mode!=2){AutoImport=false;failures=0;}
        link?.Close();lastPresence=null;ping=0;overlap="";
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
            case 11:completing=true;lastPong=Now;break;
            case 12:waiting=null;warning="Undo skipped because another edit won on "+r.Str();break;
        }
    }
    static void Tick(){
        if(EditorApplication.isPlayingOrWillChangePlaymode||EditorApplication.isPlaying||EditorApplication.isCompiling)return;
        try{
            if(suspended){ReturnFromPlay();return;}
            PlayTick();
            if(InPlay)return;
            if(retry>0&&Now>=retry)Connect(2,Get("name"),Get("token"),Get("code"),"");
            if(link==null)return;
            double until=Now+0.003;
            while(link!=null&&Now<until&&link.TryRead(out byte[] b)){lastPong=Now;Handle(b);}
            if(link==null)return;
            if((link.error!=null&&!link.Buffered)||Now-lastPong>45){
                SaveUploads();
                status=link.error??"Timed out";link.Close();link=null;ready=false;
                if(Get("token")!=""){int delay=Math.Min(30,2<<Math.Min(failures++,4));retry=Now+delay;status+=" • retry in "+delay+"s";}return;
            }
            if(seeding!=null){AdvanceSeed();lastPong=Now;return;}
            if(!ready&&!completing)return;
            if(!link.Congested&&Now>=nextPing){nextPing=Now+2;link.Send(Wire.Pack(w=>{w.Write((byte)6);w.Write(Now);}));}
            if(!link.Congested&&Now>=heartbeat){heartbeat=Now+0.1;Presence();}
            if(ready)RetryHierarchy();
            Apply();
            if(BusyApplying){
                if(completing)status="Applying snapshot • "+Backlog+" left";
                return;
            }
            if(completing){
                completing=false;failures=0;ready=true;
                RestoreUploads();ProjectSync.Ready(Get("token"));status="Connected";
            }
            if(!link.Congested)Scan();
            if(Now<next)return;
            next=Now+0.04;
            Sync();
        }catch(Exception e){Debug.LogException(e);Leave("Stopped • "+e.Message);}
    }
    internal class Peer {
        internal Vector3 pivot;
        internal Quaternion rotation;
        internal float size;
        internal string selection,label;
        internal Color color;
        internal GameObject selected;
        internal Bounds bounds;
        internal double resolveAt,boundsAt;
        internal GameObject Selected(){
            if(!selected&&Now>=resolveAt){selected=Identity.Find(selection) as GameObject;resolveAt=Now+.5;}
            return selected;
        }
        internal void Jump(){SceneView.lastActiveSceneView?.LookAt(pivot,rotation,size);}
    }
    internal static readonly Dictionary<string,Peer> peers=new Dictionary<string,Peer>();
    static void Presence(){
        var view=SceneView.lastActiveSceneView;
        if(!view)return;
        var go=Selection.activeGameObject;
        overlap="";
        var selection=go?Identity.Id(go):"";
        if(go)foreach(var pair in peers)if(pair.Value.selection==selection)overlap=pair.Key+" also selected "+go.name;
        var packet=Wire.Pack(w=>{w.Write((byte)4);w.Vec(view.pivot);w.Rot(view.rotation);w.Write(view.size);
            w.Str(selection);w.Str(go?go.name.Substring(0,Math.Min(100,go.name.Length)):"");});
        if(lastPresence!=null&&Now<repeatPresence&&System.Linq.Enumerable.SequenceEqual(lastPresence,packet))return;
        lastPresence=packet;repeatPresence=Now+1;link.Send(packet);
    }
    static void ReadPeer(BinaryReader r){
        string user=r.Str();
        uint hash=0;foreach(char c in user)hash=hash*31+c;
        var p=new Peer{pivot=r.Vec(),rotation=r.Rot().normalized,size=r.ReadSingle(),selection=r.Str(),label=r.Str(),color=Color.HSVToRGB(hash%359/359f,.66f,1)};
        bool exists=peers.TryGetValue(user,out var previous);
        if(exists&&previous.selection==p.selection&&previous.label==p.label&&previous.pivot==p.pivot&&previous.rotation==p.rotation&&previous.size==p.size)return;
        if(exists&&previous.selection==p.selection){
            p.selected=previous.selected;p.resolveAt=previous.resolveAt;
            p.bounds=previous.bounds;p.boundsAt=previous.boundsAt;
        }
        peers[user]=p;SceneView.RepaintAll();
        if(!exists||previous.selection!=p.selection)EditorApplication.RepaintHierarchyWindow();
    }
    static void Row(int id,Rect rect){
        if(Event.current.type!=EventType.Repaint)return;
        foreach(var pair in peers){
            var go=pair.Value.Selected();
            if(!go||go.GetInstanceID()!=id)continue;
            Color c=pair.Value.color;c.a=.22f;EditorGUI.DrawRect(rect,c);GUI.Label(new Rect(rect.xMax-86,rect.y,86,rect.height),pair.Key,EditorStyles.miniBoldLabel);
        }
    }
    static readonly List<Renderer> renderers=new List<Renderer>();
    static void Draw(SceneView view){
        if(Event.current.type!=EventType.Repaint)return;
        foreach(var pair in peers){
            var p=pair.Value;var pos=p.pivot-p.rotation*Vector3.forward*p.size*2;
            using(new Handles.DrawingScope(p.color)){
                Handles.ConeHandleCap(0,pos,p.rotation,HandleUtility.GetHandleSize(pos)*.22f,EventType.Repaint);
                Handles.DrawDottedLine(pos,p.pivot,5);Handles.Label(pos,pair.Key);
                var go=p.Selected();
                if(!go)continue;
                if(Now>=p.boundsAt){
                    p.boundsAt=Now+.1;
                    p.bounds=new Bounds(go.transform.position,Vector3.one*.1f);
                    go.GetComponentsInChildren(false,renderers);
                    foreach(var renderer in renderers)p.bounds.Encapsulate(renderer.bounds);
                    renderers.Clear();
                }
                var bounds=p.bounds;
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
