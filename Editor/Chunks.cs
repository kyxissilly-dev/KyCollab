using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
namespace KyCollab {
internal static partial class Room {
    const int AssetInline=8*1024*1024, AssetMaximum=48*1024*1024;
    const int AssetSlice=2*1024*1024, SliceHeader=44;
    const long AssetRoomBudget=80L*1024*1024;
    const string ChunkPrefix="!chunk/";
    static readonly byte[] ManifestMagic=Encoding.ASCII.GetBytes("KYC5MNF\0"), SliceMagic=Encoding.ASCII.GetBytes("KYC5CHK\0");
    static readonly Dictionary<string,string> chunkPaths=new Dictionary<string,string>();
    static readonly Dictionary<string,byte[]> assembling=new Dictionary<string,byte[]>(), deliveredAssets=new Dictionary<string,byte[]>();
    static readonly Dictionary<string,int> outboundAssets=new Dictionary<string,int>();
    static readonly HashSet<string> slicing=new HashSet<string>();
    static int assetTicket;
    static string AssetHash(byte[] bytes){using(var sha=SHA256.Create())return Hex(sha.ComputeHash(bytes));}
    static string Hex(byte[] bytes)=>BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
    static string AssetPathHash(string path)=>AssetHash(Encoding.UTF8.GetBytes(path));
    static string SliceKey(string hash,int index)=>"a/"+ChunkPrefix+hash+"/"+index;
    static bool Magic(byte[] bytes,byte[] magic){
        if(bytes.Length<magic.Length)return false;
        for(int i=0;i<magic.Length;i++)if(bytes[i]!=magic[i])return false;
        return true;
    }
    static void ClearChunks(){
        assetTicket++;slicing.Clear();chunkPaths.Clear();assembling.Clear();deliveredAssets.Clear();outboundAssets.Clear();
    }
    static void PublishAsset(string path,byte[] bytes,bool force=false){
        if(!AllowedFile(path))return;
        if(bytes.Length>AssetMaximum){warning="Asset exceeds the 48 MiB live limit. Refresh the shared project: "+path;return;}
        int ticket=++assetTicket,g=generation;outboundAssets[path]=ticket;
        if(bytes.Length<=AssetInline){slicing.Remove(path);CommitAsset(path,bytes,null,force);return;}
        slicing.Add(path);
        Background(()=>{
            byte[] digest;
            using(var sha=SHA256.Create())digest=sha.ComputeHash(bytes);
            int count=(bytes.Length+AssetSlice-1)/AssetSlice;
            var slices=new byte[count][];
            for(int i=0;i<count;i++){
                int length=Math.Min(AssetSlice,bytes.Length-i*AssetSlice);
                var slice=new byte[SliceHeader+length];
                Buffer.BlockCopy(SliceMagic,0,slice,0,8);Buffer.BlockCopy(digest,0,slice,8,32);
                Buffer.BlockCopy(BitConverter.GetBytes(i),0,slice,40,4);
                Buffer.BlockCopy(bytes,i*AssetSlice,slice,SliceHeader,length);slices[i]=slice;
            }
            var manifest=Wire.Pack(w=>{w.Write(ManifestMagic);w.Write(digest);w.Write(bytes.Length);w.Write(count);});
            work.Enqueue(()=>{
                if(g!=generation||!outboundAssets.TryGetValue(path,out int latest)||latest!=ticket)return;
                slicing.Remove(path);CommitAsset(path,manifest,slices,force);
            });
        });
    }
    static void CommitAsset(string path,byte[] content,byte[][] slices,bool force){
        string hash=AssetPathHash(path),prefix="a/"+ChunkPrefix+hash+"/",key="a/"+path;
        var edits=new Dictionary<string,byte[]>();
        // Fixed slots replace earlier transfers without accumulating their payloads in relay state.
        foreach(var item in values)if(item.Key.StartsWith(prefix,StringComparison.Ordinal)&&item.Value.Length!=0)edits[item.Key]=empty;
        if(slices!=null)for(int i=0;i<slices.Length;i++)edits[SliceKey(hash,i)]=slices[i];
        edits[key]=content;
        long size=0;
        foreach(var item in values){
            size+=Encoding.UTF8.GetByteCount(item.Key)+128L;
            size+=edits.TryGetValue(item.Key,out var replacement)?replacement.Length:item.Value.Length;
        }
        foreach(var item in edits)if(!values.ContainsKey(item.Key))size+=item.Value.Length+Encoding.UTF8.GetByteCount(item.Key)+128L;
        if(size>AssetRoomBudget){warning="Live asset storage is full. Refresh the shared project and start a fresh room: "+path;return;}
        // Free old slots first, then publish all slices before the manifest selects the new transfer.
        foreach(var item in edits)if(item.Value.Length==0)Put(item.Key,item.Value);
        if(slices!=null)for(int i=0;i<slices.Length;i++)Put(SliceKey(hash,i),slices[i]);
        // Explicit resends must produce a new revision even if the relay already has these bytes.
        // For a chunked file reannounce the manifest. Its verified slices are already in room state.
        if(force)values[key]=pending[key]=content;
        else Put(key,content);
        lastFile=(force?"Resending ":"Queued ")+path;
    }
    static bool ConsumeChunk(string path,byte[] bytes){
        if(path.StartsWith(ChunkPrefix,StringComparison.Ordinal)){
            if(!assets)return true;
            string rest=path.Substring(ChunkPrefix.Length);int slash=rest.IndexOf('/');
            if(slash!=64||!int.TryParse(rest.Substring(slash+1),out int index)||index<0||index>=AssetMaximum/AssetSlice)return true;
            string hash=rest.Substring(0,slash);
            if(chunkPaths.TryGetValue(hash,out string original)&&values.TryGetValue("a/"+original,out var manifest))TryAssemble(original,hash,manifest);
            return true;
        }
        if(!Magic(bytes,ManifestMagic)){
            if(AllowedFile(path)){
                chunkPaths.Remove(AssetPathHash(path));assembling.Remove(path);deliveredAssets.Remove(path);
            }
            return false;
        }
        if(!assets||!AllowedFile(path))return true;
        string id=AssetPathHash(path);chunkPaths[id]=path;TryAssemble(path,id,bytes);return true;
    }
    static void TryAssemble(string path,string hash,byte[] manifest){
        if(manifest.Length!=48||!Magic(manifest,ManifestMagic))return;
        if(deliveredAssets.TryGetValue(path,out var delivered)&&ReferenceEquals(delivered,manifest)||
            assembling.TryGetValue(path,out var busyManifest)&&ReferenceEquals(busyManifest,manifest))return;
        int length=BitConverter.ToInt32(manifest,40),count=BitConverter.ToInt32(manifest,44);
        if(length<=AssetInline||length>AssetMaximum||count!=(length+AssetSlice-1)/AssetSlice)return;
        var slices=new byte[count][];
        for(int i=0;i<count;i++){
            if(!values.TryGetValue(SliceKey(hash,i),out var slice)||slice.Length!=SliceHeader+Math.Min(AssetSlice,length-i*AssetSlice)||
                !Magic(slice,SliceMagic)||BitConverter.ToInt32(slice,40)!=i)return;
            for(int j=0;j<32;j++)if(slice[8+j]!=manifest[8+j])return;
            slices[i]=slice;
        }
        assembling[path]=manifest;int g=generation;
        Background(()=>{
            var combined=new byte[length];
            for(int i=0;i<count;i++)Buffer.BlockCopy(slices[i],SliceHeader,combined,i*AssetSlice,slices[i].Length-SliceHeader);
            bool valid=true;
            using(var sha=SHA256.Create()){
                var digest=sha.ComputeHash(combined);for(int j=0;j<32;j++)valid&=digest[j]==manifest[8+j];
            }
            work.Enqueue(()=>{
                if(g!=generation)return;
                if(assembling.TryGetValue(path,out var queuedManifest)&&ReferenceEquals(queuedManifest,manifest))assembling.Remove(path);
                if(!values.TryGetValue("a/"+path,out var current)||!ReferenceEquals(current,manifest))return;
                if(!valid){warning="Asset checksum failed. Ask its owner to save it again: "+path;return;}
                if(!assets)return;
                deliveredAssets[path]=manifest;ReceiveFile(path,combined);
            });
        });
    }
}
}
