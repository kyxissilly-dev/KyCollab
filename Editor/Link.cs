using System;
using System.IO;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Net.WebSockets;
using System.Text;
using UnityEngine;

namespace KyCollab {
internal static class Wire {
    internal static byte[] Pack(Action<BinaryWriter> emit) {
        using(var m=new MemoryStream())using(var w=new BinaryWriter(m)){emit(w);return m.ToArray();}
    }
    internal static BinaryReader Read(byte[] b)=>new BinaryReader(new MemoryStream(b,false));
    internal static void Blob(this BinaryWriter w,byte[] b){w.Write(b.Length);w.Write(b);}
    internal static void Str(this BinaryWriter w,string s)=>w.Blob(Encoding.UTF8.GetBytes(s??""));
    internal static byte[] Blob(this BinaryReader r){
        int n=r.ReadInt32();if(n<0||n>r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException();
        return r.ReadBytes(n);
    }
    internal static string Str(this BinaryReader r)=>Encoding.UTF8.GetString(r.Blob());
    internal static void Vec(this BinaryWriter w,Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
    internal static Vector3 Vec(this BinaryReader r)=>new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
    internal static void Rot(this BinaryWriter w,Quaternion q){w.Write(q.x);w.Write(q.y);w.Write(q.z);w.Write(q.w);}
    internal static Quaternion Rot(this BinaryReader r)=>new Quaternion(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
}
internal sealed class Link {
    readonly ClientWebSocket socket=new ClientWebSocket();
    readonly CancellationTokenSource cancel=new CancellationTokenSource();
    readonly ConcurrentQueue<byte[]> output=new ConcurrentQueue<byte[]>();
    readonly SemaphoreSlim signal=new SemaphoreSlim(0);
    readonly ConcurrentQueue<byte[]> input=new ConcurrentQueue<byte[]>();
    internal volatile string error;
    int queuedIn,queuedOut;
    internal bool Congested=>Volatile.Read(ref queuedOut)>=4*1024*1024;
    internal bool Buffered=>!input.IsEmpty;
    internal bool TryRead(out byte[] b){
        if(!input.TryDequeue(out b))return false;
        Interlocked.Add(ref queuedIn,-b.Length-64);return true;
    }
    internal void Send(byte[] b){
        if(cancel.IsCancellationRequested)return;
        Interlocked.Add(ref queuedOut,b.Length+64);output.Enqueue(b);signal.Release();
    }
    internal void Close(){cancel.Cancel();try{socket.Abort();}catch(ObjectDisposedException){}}
    internal Link(byte[] hello) {
        Send(hello);
        Task.Run(async()=>{
            try {
                cancel.CancelAfter(20000);
                await socket.ConnectAsync(new Uri("wss://kycollab.kyxissilly.dev/v1"),cancel.Token);
                cancel.CancelAfter(Timeout.Infinite);
                await await Task.WhenAny(Sender(),Receiver());
                error="Connection closed";
            }catch(Exception e){error=e.GetBaseException().Message;}
            finally{cancel.Cancel();socket.Dispose();}
        });
    }
    async Task Sender(){
        while(true){
            await signal.WaitAsync(cancel.Token);
            if(!output.TryDequeue(out byte[] b))continue;
            await socket.SendAsync(new ArraySegment<byte>(b),WebSocketMessageType.Binary,true,cancel.Token);
            Interlocked.Add(ref queuedOut,-b.Length-64);
        }
    }
    async Task Receiver(){
        var buf=new byte[65536];
        while(true)using(var m=new MemoryStream()){
            WebSocketReceiveResult result;
            do{
                result=await socket.ReceiveAsync(new ArraySegment<byte>(buf),cancel.Token);
                if(result.MessageType!=WebSocketMessageType.Binary)return;
                m.Write(buf,0,result.Count);
                if(m.Length>12*1024*1024)throw new InvalidDataException();
            }while(!result.EndOfMessage);
            // Slow consumers (compilation, play mode) apply backpressure to the socket.
            while(Volatile.Read(ref queuedIn)>=16*1024*1024)await Task.Delay(10,cancel.Token);
            Interlocked.Add(ref queuedIn,(int)m.Length+64);
            input.Enqueue(m.ToArray());
        }
    }
}
}
