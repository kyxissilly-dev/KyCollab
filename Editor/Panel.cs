using UnityEditor;
using UnityEngine;
namespace KyCollab {
internal sealed partial class Panel:EditorWindow {
    Vector2 panelScroll;
    string user="",password="",room="",lockText="";
    bool register,host;
    [MenuItem("Tools/KyCollab/Host")]static void Host()=>Open(true);
    [MenuItem("Tools/KyCollab/Join")]static void Join()=>Open(false);
    [MenuItem("Tools/KyCollab/Leave")]static void Leave()=>Room.Leave();
    [MenuItem("Tools/KyCollab/Users")]static void Users()=>Open(false);
    static void Open(bool h){
        var p=GetWindow<Panel>("KyCollab");p.minSize=new Vector2(325,335);p.host=h;p.Show();
    }
    void OnEnable(){user=EditorPrefs.GetString("KyCollab.username","");}
    void OnInspectorUpdate()=>Repaint();
    partial void Extra();
    void OnGUI(){
        panelScroll=EditorGUILayout.BeginScrollView(panelScroll);
        GUILayout.Space(12);EditorGUILayout.BeginVertical(new GUIStyle{padding=new RectOffset(14,14,0,12)});
        GUILayout.Label("KyCollab",EditorStyles.boldLabel);
        GUILayout.Label(Room.status,EditorStyles.wordWrappedLabel);
        if(Room.warning!=""){
            EditorGUILayout.HelpBox(Room.warning,MessageType.Warning);
            if(GUILayout.Button("Dismiss",EditorStyles.miniButton))Room.warning="";
        }
        if(Room.ready&&Room.overlap!="")EditorGUILayout.HelpBox(Room.overlap,MessageType.Info);
        GUILayout.Space(10);
        TransferControls();
        if(!Room.Active){
            host=GUILayout.Toolbar(host?0:1,new[]{"Host","Join"})==0;
            register=EditorGUILayout.ToggleLeft("Create a new account",register);
            user=EditorGUILayout.TextField("Username",user);
            password=EditorGUILayout.PasswordField("Password",password);
            if(register)GUILayout.Label("Use at least 10 characters.",EditorStyles.miniLabel);
            if(!host)room=EditorGUILayout.TextField("Session code",room);
            lockText=EditorGUILayout.PasswordField("Room password",lockText);
            Extra();
            if(host){
                shareProject=EditorGUILayout.ToggleLeft("Share project automatically on host",shareProject);
                if(shareProject)EditorGUILayout.HelpBox("Room members can download Assets, Packages and ProjectSettings, including source. Remove secrets first. Use a room password.",MessageType.Warning);
            }
            using(new EditorGUI.DisabledScope(ProjectSync.Busy||(!host&&string.IsNullOrWhiteSpace(room)))){
                if(!host&&GUILayout.Button("Download host project",GUILayout.Height(28)))GetProject();
                if(GUILayout.Button(host?"Start session":"Join existing copy",GUILayout.Height(25))){
                    if(host&&shareProject){
                        if(!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
                        AssetDatabase.SaveAssets();
                    }
                    ProjectSync.publish=host&&shareProject;
                    EditorPrefs.SetString("KyCollab.username",user);
                    Room.Connect(register?1:0,user.Trim(),password,host?"":room,lockText);
                    password=lockText="";
                }
            }
        }else{
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.SelectableLabel(Room.code,EditorStyles.boldLabel,GUILayout.Height(20));
            if(GUILayout.Button("Copy code",GUILayout.Width(94)))EditorGUIUtility.systemCopyBuffer=Room.code;
            EditorGUILayout.EndHorizontal();
            GUILayout.Label((Room.peers.Count+1)+" online    "+Room.ping+" ms");
            GUILayout.Label(Room.name+" (you)");
            foreach(var item in Room.peers){
                GUI.contentColor=item.Value.color;
                if(GUILayout.Button(item.Key+"    "+item.Value.label,EditorStyles.linkLabel))item.Value.Jump();
                GUI.contentColor=Color.white;
            }
            if(Room.ready&&ProjectSync.owner&&!ProjectSync.Busy&&GUILayout.Button("Share / refresh project snapshot")&&
                EditorUtility.DisplayDialog("Share this project?","All room members can download Assets, Packages and ProjectSettings, including source. Check for private data before sharing.","Share","Cancel"))Room.PublishProject();
            Reviews();
            GUILayout.Space(10);
            EditorGUILayout.BeginHorizontal();
            if(GUILayout.Button("Undo mine"))Room.UndoMine();
            if(GUILayout.Button("Redo mine"))Room.RedoMine();
            EditorGUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            if(GUILayout.Button("Leave session"))Room.Leave();
        }
        Room.debug=EditorGUILayout.ToggleLeft("Debug logging",Room.debug);
        EditorGUILayout.EndVertical();EditorGUILayout.EndScrollView();
    }
}
}
