using System;
using UnityEditor;
using UnityEngine;
namespace KyCollab {
internal sealed partial class Panel:EditorWindow {
    Vector2 panelScroll;
    string user="",password="",room="",lockText="";
    bool register,host,shareProject,options;
    static readonly Color mint=new Color32(103,221,186,255);
    static Color muted=>EditorGUIUtility.isProSkin?new Color32(187,194,199,255):new Color32(58,67,75,255);
    [MenuItem("Tools/KyCollab/Host")]static void Host()=>Open(true);
    [MenuItem("Tools/KyCollab/Join")]static void Join()=>Open(false);
    [MenuItem("Tools/KyCollab/Leave")]static void Leave()=>Room.Leave();
    [MenuItem("Tools/KyCollab/Users")]static void Users()=>Open(false);
    static void Open(bool h){
        var p=GetWindow<Panel>("KyCollab");p.host=h;p.Show();
    }
    void OnEnable(){user=SessionState.GetString("KyCollab.username","");room=ProjectSync.LastRoom;shareProject=EditorPrefs.GetBool("KyCollab.publish."+Application.dataPath,false);minSize=new Vector2(324,340);}
    void OnInspectorUpdate()=>Repaint();
    partial void Extra();
    static GUIStyle Label(int size=12,bool bold=false,Color? color=null){
        var style=new GUIStyle(EditorStyles.label){fontSize=size,fontStyle=bold?FontStyle.Bold:FontStyle.Normal,wordWrap=true};
        if(color.HasValue)style.normal.textColor=color.Value;
        return style;
    }
    static void Hint(string text)=>GUILayout.Label(text,Label(11,false,muted));
    static void Gap(int n=10)=>GUILayout.Space(n);
    static void Rule(){
        Gap();EditorGUI.DrawRect(EditorGUILayout.GetControlRect(false,1),new Color(.5f,.5f,.5f,.4f));Gap();
    }
    static bool Action(string title){
        Gap(8);
        Rect r=EditorGUILayout.GetControlRect(false,32);
        bool hover=r.Contains(Event.current.mousePosition);
        EditorGUI.DrawRect(r,!GUI.enabled?new Color(.45f,.5f,.49f):hover?Color.Lerp(mint,Color.white,.15f):mint);
        GUI.Label(r,title,new GUIStyle(Label(13,true,new Color(.04f,.13f,.13f))){alignment=TextAnchor.MiddleCenter});
        EditorGUIUtility.AddCursorRect(r,MouseCursor.Link);
        return GUI.Button(r,GUIContent.none,GUIStyle.none);
    }
    static string Field(string title,string text,bool secret=false){
        Gap(6);GUILayout.Label(title,Label(11,true));
        return secret?EditorGUILayout.PasswordField(text,GUILayout.Height(23)):EditorGUILayout.TextField(text,GUILayout.Height(23));
    }
    void Banner(){
        EditorGUILayout.BeginHorizontal();
        var badge=GUILayoutUtility.GetRect(15,18,GUILayout.Width(15));
        EditorGUI.DrawRect(new Rect(badge.x,badge.y+4,6,14),mint);
        EditorGUI.DrawRect(new Rect(badge.x+8,badge.y,6,14),mint);
        GUILayout.Label("KyCollab  0.6.1",Label(15,true));GUILayout.FlexibleSpace();
        bool online=Account.Signed||Room.ready;
        GUILayout.Label(online?"Signed in · "+(Account.Signed?Account.Name:Room.name):"Signed out",Label(11,true,online&&EditorGUIUtility.isProSkin?mint:muted));
        EditorGUILayout.EndHorizontal();
        Rule();
    }
    void Login(){
        register=GUILayout.Toolbar(register?1:0,new[]{"Sign in","Create account"},GUILayout.Height(24))==1;
        user=Field("Username",user);
        password=Field("Account password",password,true);
        if(register)Hint("3–24 letters, digits, _ or - for your name. At least 10 characters for your password.");
        using(new EditorGUI.DisabledScope(Account.Busy||user.Trim()==""||password=="")){
            if(Action(Account.Busy?"Checking account…":register?"Create account":"Sign in")){
                Account.Login(register?1:0,user,password);password="";GUI.FocusControl(null);
            }
        }
        Gap();Hint(host?"After signing in, host the current scene.":"After signing in, enter the host’s session code.");
        if(Account.Error!="")EditorGUILayout.HelpBox(Account.Error,MessageType.Warning);
    }
    void Lobby(){
        bool next=GUILayout.Toolbar(host?1:0,new[]{"Join","Host"},GUILayout.Height(24))==1;
        if(host!=next){host=next;Room.status="Offline";ProjectSync.Clear();lockText="";}
        if(!host)room=Field("Session code",room).Trim().ToUpperInvariant();
        else{
            Gap();GUILayout.Label(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,Label(14,true));
            shareProject=EditorGUILayout.ToggleLeft("Share project when the room opens",shareProject);
            if(shareProject)Hint("Members can download Assets, Packages and ProjectSettings. Remove secrets first.");
        }
        lockText=Field("Room password (optional)",lockText,true);
        if(!host)Hint("Reuses your saved copy. Only changed files download.");
        using(new EditorGUI.DisabledScope(!host&&!System.Text.RegularExpressions.Regex.IsMatch(room,@"\A[A-F0-9]{10}\z"))){
            if(Action(host?"Start session":"Join session")){
                if(host){
                    if(shareProject){
                        if(!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
                        AssetDatabase.SaveAssets();
                    }
                    EditorPrefs.SetBool("KyCollab.publish."+Application.dataPath,shareProject);
                    ProjectSync.Clear();ProjectSync.publish=shareProject;
                    Room.Connect(3,Account.Name,Account.Token,"",lockText);
                }else ProjectSync.Fetch(room,lockText);
                GUI.FocusControl(null);
            }
        }
        Gap(8);
        Extra();
        options=EditorGUILayout.Foldout(options,"Session options",true);
        if(options){Room.debug=EditorGUILayout.ToggleLeft("Debug logging",Room.debug);}
    }
    void Live(){
        if(!Room.ready){GUILayout.Label(Room.status,Label(14,true));if(GUILayout.Button("Cancel"))Room.Leave();return;}
        Hint((ProjectSync.owner?"HOSTING":"CONNECTED")+"     "+Room.ping+" ms");
        if(Room.Progress!="")Hint(Room.Progress);
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label(Room.code,Label(20,true));
        if(GUILayout.Button("Copy code",GUILayout.Width(94),GUILayout.Height(25)))EditorGUIUtility.systemCopyBuffer=Room.code;
        EditorGUILayout.EndHorizontal();
        Hint("Scene switching is local. Open the same scene to edit together.");
        Reviews();
        if(ProjectSync.owner){
            Gap();
            GUILayout.Label(ProjectSync.Busy?(Room.shared?"Updating shared copy":"Uploading project…"):Room.shared?"Project shared":"Scene only · project not shared",Label(13,true,Room.shared&&EditorGUIUtility.isProSkin?mint:muted));
            if(!ProjectSync.Busy){
                Hint(Room.shared?"New members can download this project.":"Guests without a copy need you to share it.");
                if(Action(Room.shared?"Refresh shared copy":"Share project")&&EditorUtility.DisplayDialog("Share this project?","Members can download saved Assets, Packages and ProjectSettings. Remove private data before sharing.","Share","Cancel")){
                    if(UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()){AssetDatabase.SaveAssets();Room.PublishProject();}
                }
            }
        }
        Transfer();
        Rule();
        GUILayout.Label("Online  ·  "+(Room.peers.Count+1),Label(13,true));
        GUILayout.Label(Room.name+"   (you)");
        foreach(var item in Room.peers){
            GUI.contentColor=item.Value.color;
            if(GUILayout.Button(item.Key+"    "+item.Value.label,EditorStyles.linkLabel))item.Value.Jump();
            GUI.contentColor=Color.white;
        }
        if(ProjectSync.owner){
            Gap();GUILayout.Label("Connection activity",Label(13,true));
            if(Room.events.Count==0)Hint("Waiting for someone to enter your code.");
            foreach(var line in Room.events)Hint(line);
        }
        Rule();
        EditorGUILayout.BeginHorizontal();
        if(GUILayout.Button("Undo mine"))Room.UndoMine();
        if(GUILayout.Button("Redo mine"))Room.RedoMine();
        EditorGUILayout.EndHorizontal();
        Gap(6);if(GUILayout.Button("Leave session",GUILayout.Height(24)))Room.Leave();
    }
    void Transfer(){
        if(ProjectSync.report!=""){Gap(6);Hint(ProjectSync.report);}
        if(ProjectSync.Busy&&GUILayout.Button("Cancel transfer"))ProjectSync.Cancel();
    }
    void OnGUI(){
        if(Room.InPlay){
            EditorGUILayout.Space(12);
            GUILayout.Label("KyCollab   /   Play Mode",Label(15,true));
            EditorGUILayout.HelpBox(Room.Active?"Scene and asset sync paused. Your teammates can keep editing. Stop Play Mode to reconnect and catch up.":"Stop Play Mode to start or join a session.",MessageType.Info);
            if(Room.Active&&GUILayout.Button("Leave session"))Room.Leave();
            return;
        }
        panelScroll=EditorGUILayout.BeginScrollView(panelScroll);
        EditorGUILayout.BeginVertical(new GUIStyle{padding=new RectOffset(16,16,15,14)});
        Banner();
        if(Room.warning!=""){
            EditorGUILayout.HelpBox(Room.warning,MessageType.Warning);
            if(GUILayout.Button("Dismiss",EditorStyles.miniButton))Room.warning="";
        }
        if(Room.ready&&Room.overlap!="")EditorGUILayout.HelpBox(Room.overlap,MessageType.Info);
        if(Room.Active)Live();
        else{
            if(Room.status!="Offline")EditorGUILayout.HelpBox(Room.status,MessageType.Info);
            if(!Account.Signed)Login();
            else{
                if(ProjectSync.Busy){GUILayout.Label("Getting your project",Label(16,true));Transfer();}
                else if(ProjectSync.folder!=""){
                    bool patch=ProjectSync.update!=null;
                    GUILayout.Label(patch?"Saved copy found":"Download complete",Label(16,true));Transfer();Gap();
                    if(patch&&ProjectSync.update.conflicts.Count>0)EditorGUILayout.HelpBox(ProjectSync.update.conflicts.Count+" local differences. Originals will be backed up before replacement.",MessageType.Warning);
                    Hint(ProjectSync.folder);
                    if(Action(patch&&ProjectSync.update.Count>0?"Update copy and join":"Open project and join"))ProjectSync.Open();
                    if(GUILayout.Button("Show files"))EditorUtility.RevealInFinder(patch&&System.IO.Directory.Exists(ProjectSync.update.stage)?ProjectSync.update.stage:ProjectSync.folder);
                    if(GUILayout.Button("Back"))ProjectSync.Clear();
                }else{Lobby();Transfer();}
                if(!ProjectSync.Busy){
                    Rule();
                    if(GUILayout.Button("Sign out",EditorStyles.linkLabel)){register=false;password=lockText="";Account.Login(3,Account.Name,Account.Token);}
                }
            }
        }
        EditorGUILayout.EndVertical();EditorGUILayout.EndScrollView();
    }
}
}
