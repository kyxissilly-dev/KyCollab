using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
namespace KyCollab {
[InitializeOnLoad]
internal static class Account {
    const string Key="KyCollab.account.";
    static Link request;
    static double deadline;
    internal static string Error="";
    internal static string Name=>SessionState.GetString(Key+"name","");
    internal static string Token=>SessionState.GetString(Key+"token","");
    internal static bool Signed=>Token!="";
    internal static bool Busy=>request!=null;
    static Account(){
        EditorApplication.update+=Tick;
        AssemblyReloadEvents.beforeAssemblyReload+=()=>request?.Close();
        EditorApplication.quitting+=()=>request?.Close();
    }
    internal static void Set(string name,string token){
        SessionState.SetString(Key+"name",name);
        SessionState.SetString(Key+"token",token);
        if(token!="")SessionState.SetString("KyCollab.username",name);
        Error="";
    }
    internal static void Clear(){
        Set("","");ProjectSync.Clear();Room.warning="";Room.status="Offline";
    }
    internal static void Login(int mode,string name,string password){
        if(Busy)return;
        Error="";deadline=EditorApplication.timeSinceStartup+25;
        request=new Link(Wire.Pack(w=>{w.Write((byte)1);w.Write(mode);w.Str(name.Trim());w.Str(password);
            w.Str("ACCOUNT");w.Str("");w.Str(mode==3?"@logout":"@account");}));
        if(mode==3)Clear();
    }
    static void Tick(){
        if(request==null)return;
        if(!request.input.TryDequeue(out var bytes)){
            if(request.error==null&&EditorApplication.timeSinceStartup<deadline)return;
            Error=request.error??"Sign-in timed out. Try again.";
        }else using(var r=Wire.Read(bytes)){
            var op=r.ReadByte();
            if(op==14){var token=r.Str();Set(r.Str(),token);Room.status="Offline";}
            else Error=op==3?r.Str():"Update the relay to sign in.";
        }
        request.Close();request=null;
    }
}
internal static partial class Room {
    internal static readonly List<string> events=new List<string>();
    internal static bool shared;
    static void Welcome(System.IO.BinaryReader r){
        bool seed=r.ReadInt32()==1;
        Identity.BeginRoom(code);
        events.Clear();
        if(r.BaseStream.Position<r.BaseStream.Length){
            ProjectSync.owner=r.ReadInt32()==1;
            shared=r.ReadInt32()==1;
            Account.Set(name,r.Str());
        }else ProjectSync.owner=seed;
        if(seed)Seed();
    }
    static void Activity(System.IO.BinaryReader r){
        var actor=r.Str();var message=r.Str();var time=r.Str();
        if(!long.TryParse(time,out var stamp))return;
        events.Insert(0,DateTimeOffset.FromUnixTimeMilliseconds(stamp).LocalDateTime.ToString("HH:mm:ss")+"   "+actor+" "+message);
        if(events.Count>12)events.RemoveAt(12);
    }
}
}