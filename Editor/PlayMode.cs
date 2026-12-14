using System;
using UnityEditor;
using UnityEngine;

namespace KyCollab {
internal static partial class Room {
    // Do not use isPlaying alone. With domain reload disabled, static state and
    // editor callbacks survive the entire visit to Play Mode.
    static bool suspended,returning,playRequested,playArmed;
    static double playDeadline;
    internal static bool InPlay=>suspended||EditorApplication.isPlayingOrWillChangePlaymode||EditorApplication.isPlaying;
    static bool HasWrites=>pending.Count!=0||unacked.Count!=0||waiting!=null||
        dirty.Count!=0||scan!=null||structure||AutoPending!=0||Queued!=0||slicing.Count!=0||assembling.Count!=0||installing!=0;
    static void SetupPlay(){
        suspended=Get("paused")=="1";
        EditorApplication.playModeStateChanged+=PlayChanged;
        if(suspended){
            name=Get("name");code=Get("code");status="Paused for Play Mode";
            returning=!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isPlaying;
        }
    }
    static void PlayChanged(PlayModeStateChange state){
        if(state==PlayModeStateChange.EnteredEditMode){
            if(suspended)returning=true;
            return;
        }
        if(state==PlayModeStateChange.EnteredPlayMode){returning=false;return;}
        if(state!=PlayModeStateChange.ExitingEditMode||!Active||suspended)return;
        // Unity can request Play between an inspector edit and the next network tick.
        // Let the normal editor loop drain the write and wait for its relay echo.
        // A same-frame Play request may arrive before ObjectChangeEvents. Force
        // one edit-time pass, then retry only when all local writes have landed.
        bool first=!playArmed;playArmed=false;
        if(first&&ready){
            Undo.FlushUndoRecordObjects();
            structure=rescan=true;
        }
        if(first||!ready||BusyApplying||HasWrites||ProjectSync.Busy){
            playRequested=ready;
            if(first)playDeadline=Now+15;
            warning=ready?"Finishing sync before Play Mode…":"Wait for the room to connect before entering Play Mode.";
            EditorApplication.isPlaying=false;
            return;
        }
        playRequested=false;
        Identity.Save();SaveUploads();
        Set("paused","1");suspended=true;returning=false;
        link?.Close();link=null;retry=0;ready=false;peers.Clear();
        ResetSync();status="Paused for Play Mode";
    }
    static void PlayTick(){
        if(!playRequested)return;
        if(!ready||Now>playDeadline){
            playRequested=false;
            warning="Play paused. Wait for KyCollab to finish syncing, then press Play again.";return;
        }
        if(BusyApplying||HasWrites||ProjectSync.Busy)return;
        playRequested=false;playArmed=true;warning="";
        EditorApplication.EnterPlaymode();
    }
    static void ReturnFromPlay(){
        if(!returning)return;
        suspended=returning=false;Set("paused","");
        // Discard runtime identity mappings and restore only the edit-time bindings.
        Identity.RestoreEditorObjects();
        if(Get("token")!=""){
            status="Catching up after Play Mode…";retry=Now+.25;
        }
    }
}
}
