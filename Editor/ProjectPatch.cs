using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace KyCollab {
internal sealed class ProjectPatch {
    internal readonly string root,stage;
    readonly Dictionary<string,string> signatures=new Dictionary<string,string>();
    readonly Dictionary<string,string> known=new Dictionary<string,string>();
    internal bool Known(string path,string signature){
        signatures[path]=signature;
        return known.TryGetValue(path,out var old)&&old==signature&&File.Exists(Local(path));
    }
    internal readonly List<string> changes=new List<string>();
    internal readonly List<string> conflicts=new List<string>();
    internal readonly List<string> removed=new List<string>();
    readonly Dictionary<string,string> before=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> previous=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> next=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly string receipt;
    internal int Count=>changes.Count+removed.Count;
    internal static string Find(string parent,string active,string path,string guid,string owner){
        if(!Directory.Exists(parent)||!Regex.IsMatch(guid,@"\A[a-f0-9]{32}\z"))return null;
        foreach(string dir in new[]{active}.Concat(Directory.EnumerateDirectories(parent))){
            if(string.IsNullOrEmpty(dir))continue;
            var info=new DirectoryInfo(dir);
            if(info.Parent==null||!String.Equals(info.Parent.FullName.TrimEnd('\\','/'),Path.GetFullPath(parent).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase)||
               !Regex.IsMatch(info.Name,@"\A[A-F0-9]{10}-[a-f0-9]{6}\z")||!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            string meta=Path.Combine(dir,path+".meta");
            string ownerPath=Path.Combine(dir,"Library","KyCollabOwner");
            if(File.Exists(ownerPath)&&File.ReadAllText(ownerPath)!=owner)continue;
            if(File.Exists(meta)&&File.ReadLines(meta).Take(8).Any(l=>l.Trim()=="guid: "+guid))return dir;
        }
        return null;
    }
    internal ProjectPatch(string folder,string staging){
        root=folder;stage=staging;
        receipt=Path.Combine(root,"Library","KyCollabBaseline");
        if(File.Exists(receipt))foreach(string line in File.ReadLines(receipt)){
            int cut=line.IndexOf('|');if(cut<1)continue;
            string path=line.Substring(cut+1);
            if(ProjectFiles.Safe(path)){
                var parts=line.Substring(0,cut).Split(':');previous[path]=parts[0];
                if(parts.Length==2)known[path]=parts[1];
            }
        }
    }
    static string Fingerprint(string path){
        if(!File.Exists(path))return "-";
        using(var h=SHA256.Create())using(var s=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
    }
    internal string Local(string path){
        if(!ProjectFiles.Safe(path))throw new IOException("Invalid project path");
        string file=root;
        foreach(var part in path.Split('/')){
            file=Path.Combine(file,part);
            if((Directory.Exists(file)||File.Exists(file))&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked path skipped: "+path);
        }
        return file;
    }
    internal void Inspect(string path){
        string actual=Fingerprint(Local(path));before[path]=actual;
    }
    internal void Same(string path){next[path]=previous.TryGetValue(path,out var old)?old:Fingerprint(Local(path));}
    internal void Incoming(string path){
        string hash=Fingerprint(Path.Combine(stage,path));
        string actual=before[path];
        next[path]=hash;
        if(actual==hash)return;
        bool tracked=previous.TryGetValue(path,out var old);
        if(tracked&&old==hash)return; // host unchanged, preserve our own edits
        if(actual!="-"&&(!tracked||actual!=old))conflicts.Add(path);
        changes.Add(path);
    }
    internal void Finish(){
        foreach(var pair in previous){
            if(next.ContainsKey(pair.Key))continue;
            string current=Fingerprint(Local(pair.Key));
            if(current==pair.Value){
                // Imported folders and their sidecars may still own local-only files.
                if(pair.Key.EndsWith(".meta")&&Directory.Exists(Local(pair.Key.Substring(0,pair.Key.Length-5))))continue;
                removed.Add(pair.Key);before[pair.Key]=current;
            }
        }
    }
    internal void Save(string owner){
        Directory.CreateDirectory(Path.GetDirectoryName(receipt));
        File.WriteAllLines(receipt,next.Select(x=>x.Value+":"+(signatures.TryGetValue(x.Key,out var sign)?sign:"")+"|"+x.Key));
        File.WriteAllText(Path.Combine(root,"Library","KyCollabOwner"),owner);
    }
    internal void Apply(string owner){
        foreach(string path in changes.Concat(removed))
            if(Fingerprint(Local(path))!=before[path])throw new IOException("File changed since download. Check for changes again: "+path);
        string backup=Path.Combine(root,"Library","KyCollabBackups",Guid.NewGuid().ToString("N"));
        var applied=new List<string>();
        try{
            foreach(string path in changes.Concat(removed)){
                string dst=Local(path),src=Path.Combine(stage,path),old=Path.Combine(backup,path);
                Directory.CreateDirectory(Path.GetDirectoryName(old));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if(!next.ContainsKey(path))File.Move(dst,old);
                else if(File.Exists(dst))File.Replace(src,dst,old);
                else File.Move(src,dst);
                applied.Add(path);
            }
            Save(owner);
        }catch{
            applied.Reverse();
            foreach(var path in applied){
                string dst=Local(path),src=Path.Combine(stage,path),old=Path.Combine(backup,path);
                if(File.Exists(dst))File.Move(dst,src);
                if(File.Exists(old))File.Move(old,dst);
            }
            throw;
        }
    }
    internal static void Baseline(string root,Dictionary<string,string> paths,string owner){
        var patch=new ProjectPatch(root,root);
        foreach(var path in paths){patch.next[path.Key]=Fingerprint(patch.Local(path.Key));patch.signatures[path.Key]=path.Value;}
        patch.Save(owner);
    }
}
}
