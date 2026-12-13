using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KyCollab {
internal sealed class ProjectFiles:IDisposable {
    internal const string Git="https://github.com/kyxissilly-dev/KyCollab.git";
    const int Block=2*1024*1024;
    const long Limit=12L*1024*1024*1024;
    readonly HttpClient client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false});
    readonly CancellationToken cancel;
    readonly Action<string> progress;
    internal int sent,received;
    internal string scene,version;
    internal ProjectFiles(string token,CancellationToken stop,Action<string> report,string url="https://kycollab.kyxissilly.dev/project/"){
        client.BaseAddress=new Uri(url);
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token);
        client.Timeout=TimeSpan.FromMinutes(3);
        client.MaxResponseContentBufferSize=25*1024*1024;
        cancel=stop;progress=report;
    }
    public void Dispose()=>client.Dispose();
    static void Check(bool ok,string message="Invalid KyCollab project data"){
        if(!ok)throw new InvalidDataException(message);
    }
    static string Hash(byte[] b){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(b)).Replace("-","").ToLowerInvariant();
    }
    async Task<byte[]> Post(string action,byte[] data){
        for(int attempt=0;;attempt++){
            cancel.ThrowIfCancellationRequested();
            try{
                using(var content=new ByteArrayContent(data))
                using(var res=await client.PostAsync(action,content,cancel)){
                    int code=(int)res.StatusCode;
                    if(code==404)throw new IOException("The host has no project copy available. Ask them to click Share project, then retry Join.");
                    if(code==403)throw new IOException("Room access expired. Join again.");
                    if(code==507)throw new IOException("Project storage limit reached.");
                    res.EnsureSuccessStatusCode();
                    return await res.Content.ReadAsByteArrayAsync();
                }
            }catch(HttpRequestException)when(attempt<3){await Task.Delay(500<<attempt,cancel);}
        }
    }
    internal async Task<string> Ticket()=>Encoding.ASCII.GetString(await Post("ticket",Array.Empty<byte>()));
    internal static bool Safe(string path){
        if(path.Length>1024||!(path.StartsWith("Assets/",StringComparison.Ordinal)||path.StartsWith("Packages/",StringComparison.Ordinal)||path.StartsWith("ProjectSettings/",StringComparison.Ordinal)))return false;
        foreach(var part in path.Split('/')){
            if(part.Length==0||part.StartsWith(".")||part.EndsWith(".")||part.Trim()!=part||
            Regex.IsMatch(part,@"[\\:\x00-\x1F*?""<>|]|^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase))return false;
        }
        return true;
    }
    static IEnumerable<string> Files(string root,string rel){
        var dir=Path.Combine(root,rel);
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)yield break;
        foreach(var entry in Directory.EnumerateFileSystemEntries(dir)){
            string name=Path.GetFileName(entry),path=rel+"/"+name;
            if(name.StartsWith(".")||name.EndsWith("~")||name=="node_modules"||name=="dev.kyxissilly.kycollab"||
               Regex.IsMatch(name,@"(^|[._-])(credentials?|secrets?|privatekey|service-account|id_rsa)([._-]|$)|\.(key|pem|pfx|p12|keystore|jks|kdbx|mobileprovision)(\.meta)?$",RegexOptions.IgnoreCase))continue;
            var attr=File.GetAttributes(entry);
            if((attr&FileAttributes.ReparsePoint)!=0)continue;
            Check(Safe(path),"Unsupported project path "+path);
            if((attr&FileAttributes.Directory)!=0){foreach(var f in Files(root,path))yield return f;}
            else yield return path;
        }
    }
    static byte[] Manifest(byte[] raw){
        string json=Encoding.UTF8.GetString(raw);
        string pattern=@"""dev\.kyxissilly\.kycollab""\s*:\s*""[^""]*""";
        string value="\"dev.kyxissilly.kycollab\":\""+Git+"\"";
        if(Regex.IsMatch(json,pattern))json=Regex.Replace(json,pattern,value);
        else json=Regex.Replace(json,@"""dependencies""\s*:\s*\{",m=>m.Value+value+(json.Substring(m.Index+m.Length).TrimStart().StartsWith("}")?"":","));
        Check(!Regex.IsMatch(json,@"""file:|https?://[^/\s""]+@",RegexOptions.IgnoreCase),"Remove local file dependencies or embedded credentials from Packages/manifest.json before sharing.");
        return Encoding.UTF8.GetBytes(json);
    }
    class Entry {
        public string path;
        public long length;
        public List<string> chunks=new List<string>();
    }
    static byte[] Names(IEnumerable<string> ids)=>Encoding.ASCII.GetBytes(string.Join("\n",ids));
    async Task Send(Dictionary<string,byte[]> batch){
        if(batch.Count==0)return;
        var ids=batch.Keys.ToArray();
        var exists=await Post("have",Names(ids));
        Check(exists.Length==ids.Length);
        byte[] b=Wire.Pack(w=>{for(int i=0;i<ids.Length;i++)if(exists[i]==0){w.Blob(batch[ids[i]]);sent++;}});
        if(b.Length>0)await Post("write",b);
        batch.Clear();
    }
    internal async Task Upload(string root,string active,string unity){
        var entries=new List<Entry>();
        var batch=new Dictionary<string,byte[]>();
        var buffer=new byte[Block];
        long total=0;int size=0;
        foreach(var folder in new[]{"Assets","Packages","ProjectSettings"})
        foreach(var path in Files(root,folder)){
            cancel.ThrowIfCancellationRequested();
            string file=Path.Combine(root,path);
            if(path=="Packages/packages-lock.json"&&File.ReadAllText(file).Contains("file:"))continue;
            using(Stream stream=path=="Packages/manifest.json"?(Stream)new MemoryStream(Manifest(File.ReadAllBytes(file))):File.OpenRead(file)){
                var entry=new Entry{path=path,length=stream.Length};
                total+=entry.length;Check(total<=Limit&&entries.Count<150000,"Project exceeds 12 GiB or 150,000 files.");
                entries.Add(entry);
                while(stream.Position<stream.Length){
                    cancel.ThrowIfCancellationRequested();
                    int count=(int)Math.Min(stream.Length-stream.Position,Block);
                    for(int offset=0;offset<count;){
                        int n=stream.Read(buffer,offset,count-offset);Check(n>0);offset+=n;
                    }
                    byte[] bytes;
                    using(var m=new MemoryStream()){
                        using(var gzip=new GZipStream(m,CompressionLevel.Fastest,true))gzip.Write(buffer,0,count);
                        bytes=m.ToArray();
                    }
                    string id=Hash(bytes);entry.chunks.Add(id);batch[id]=bytes;size+=bytes.Length;
                    if(batch.Count>=512||size>=6*1024*1024){
                        progress("Sharing • "+entries.Count+" files • "+total/1048576+" MiB");
                        await Send(batch);size=0;
                    }
                }
            }
        }
        Check(entries.Any(e=>e.path==active)&&entries.Any(e=>e.path==active+".meta"),"Save the active scene under Assets first.");
        await Send(batch);
        var index=Wire.Pack(w=>{
            w.Str("KyProject1");w.Str(active);w.Str(unity);w.Write(entries.Count);
            foreach(var e in entries){w.Str(e.path);w.Write(e.length);foreach(var id in e.chunks)w.Str(id);}
        });
        Check(index.Length<=24*1024*1024,"Project index too large.");
        await Post("publish",index);
        progress("Project shared • "+entries.Count+" files • "+total/1048576+" MiB");
    }
    async Task Fetch(List<string> ids,string cache){
        if(ids.Count==0)return;
        using(var r=Wire.Read(await Post("read",Names(ids)))){
            foreach(var id in ids){
                var b=r.Blob();Check(Hash(b)==id);
                var dest=Path.Combine(cache,id);
                var tmp=dest+"."+Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp,b);
                if(File.Exists(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);
                received++;
            }
        }
        ids.Clear();
    }
    internal ProjectPatch patch;
    internal string resultRoot;
    internal async Task Download(string destination,string cache,string guid,string parent=null,string active=null,string owner=""){
        
        var entries=new List<Entry>();
        long total=0;
        using(var r=Wire.Read(await Post("manifest",new byte[0]))){
            Check(r.Str()=="KyProject1");scene=r.Str();version=r.Str();
            Check(Safe(scene)&&scene.StartsWith("Assets/")&&scene.EndsWith(".unity")&&version.Length<60);
            int n=r.ReadInt32();Check(n>0&&n<=150000);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<n;i++){
                var e=new Entry{path=r.Str(),length=r.ReadInt64()};
                Check(Safe(e.path)&&paths.Add(e.path)&&e.length>=0&&e.length<=Limit-total);
                total+=e.length;
                for(long offset=0;offset<e.length;offset+=Block){
                    string id=r.Str();Check(Regex.IsMatch(id,@"\A[0-9a-f]{64}\z"));e.chunks.Add(id);
                }
                entries.Add(e);
            }
            Check(paths.Contains(scene)&&paths.Contains(scene+".meta")&&paths.Contains("Packages/manifest.json")&&paths.Contains("ProjectSettings/ProjectVersion.txt"));
        }
        Check(!Directory.Exists(destination),"Select a new project folder.");
        resultRoot=destination;
        var all=entries.ToArray();
        if(parent!=null){
            string existing=ProjectPatch.Find(parent,active,scene,guid,owner);
            if(existing!=null){
                destination=Path.Combine(parent,".KyCollabStaging",Guid.NewGuid().ToString("N"));
                resultRoot=existing;patch=new ProjectPatch(existing,destination);
                progress("Checking saved copy…");
                entries=new List<Entry>();
                var scratch=new byte[Block];
                foreach(var item in all){
                    cancel.ThrowIfCancellationRequested();
                    if(patch.Known(item.path,Hash(Names(item.chunks)))){patch.Same(item.path);continue;}
                    string local=patch.Local(item.path);
                    bool same=File.Exists(local);
                    if(same){
                        using(var input=File.OpenRead(local)){
                            same=input.Length==item.length;
                            foreach(string expected in item.chunks){
                                if(input.Position==input.Length){same=false;break;}
                                int count=(int)Math.Min(Block,input.Length-input.Position);
                                int pos=0;while(pos<count){int read=input.Read(scratch,pos,count-pos);Check(read>0);pos+=read;}
                                using(var tmp=new MemoryStream()){
                                    using(var z=new GZipStream(tmp,CompressionLevel.Fastest,true))z.Write(scratch,0,count);
                                    var bytes=tmp.ToArray();
                                    if(Hash(bytes)!=expected){same=false;continue;}
                                    // Reuse unchanged ranges of large files even when the starter project's cache is gone.
                                    if(!same||item.chunks.Count>1){
                                        Directory.CreateDirectory(cache);
                                        var blockPath=Path.Combine(cache,expected);
                                        if(!File.Exists(blockPath))File.WriteAllBytes(blockPath,bytes);
                                    }
                                }
                            }
                        }
                    }
                    if(same)patch.Same(item.path);
                    else{patch.Inspect(item.path);entries.Add(item);}
                }
                total=entries.Sum(e=>e.length);
                progress("Updating "+entries.Count+" of "+all.Length+" files");
            }
        }
        Directory.CreateDirectory(cache);
        var batch=new List<string>();long size=0;
        long checkedBytes=0;
        var checkedIds=new HashSet<string>();
        foreach(var e in entries){long remaining=e.length;foreach(var id in e.chunks){
            cancel.ThrowIfCancellationRequested();
            checkedBytes+=Math.Min(remaining,Block);remaining-=Math.Min(remaining,Block);
            if(!checkedIds.Add(id))continue;
            var path=Path.Combine(cache,id);
            if(File.Exists(path)&&Hash(File.ReadAllBytes(path))==id)continue;
            batch.Add(id);size+=Math.Min(e.length,Block)+4096;
            if(size>=6*1024*1024||batch.Count>=512){
                progress("Downloading  "+Math.Min(99,100*checkedBytes/Math.Max(1,total))+"%  ·  "+total/1048576+" MB total");
                await Fetch(batch,cache);size=0;
            }
        }
        }
        progress("Verifying download…");await Fetch(batch,cache);
        if(entries.Count>0)Directory.CreateDirectory(destination);
        var buffer=new byte[65536];int done=0;
        foreach(var e in entries){
            cancel.ThrowIfCancellationRequested();
            string path=Path.Combine(destination,e.path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write)){
                foreach(var id in e.chunks){
                    var bytes=File.ReadAllBytes(Path.Combine(cache,id));Check(Hash(bytes)==id);
                    using(var input=new GZipStream(new MemoryStream(bytes),CompressionMode.Decompress)){
                        int n;while((n=input.Read(buffer,0,buffer.Length))>0){
                            Check(file.Position+n<=e.length);file.Write(buffer,0,n);
                        }
                    }
                }
                Check(file.Length==e.length);
            }
            if(++done%100==0)progress("Restoring "+done+" / "+entries.Count);
        }
        string sceneMeta=Path.Combine(destination,scene+".meta");
        if(!File.Exists(sceneMeta)&&patch!=null)sceneMeta=patch.Local(scene+".meta");
        Check(File.ReadAllLines(sceneMeta).Any(l=>l.Trim()=="guid: "+guid),"Scene GUID mismatch.");
        string manifest=Path.Combine(destination,"Packages/manifest.json");
        if(File.Exists(manifest))File.WriteAllBytes(manifest,Manifest(File.ReadAllBytes(manifest)));
        if(patch!=null){
            foreach(var e in entries)patch.Incoming(e.path);
            patch.Finish();
            progress(patch.Count==0?"Saved copy is up to date":patch.Count+" file changes · "+received+" new blocks");
            return;
        }
        if(parent!=null)ProjectPatch.Baseline(destination,all.ToDictionary(e=>e.path,e=>Hash(Names(e.chunks))),owner);
        progress("Ready • "+entries.Count+" files • Unity "+version);
    }
}
}
