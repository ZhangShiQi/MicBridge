using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// 100 ms buckets keep ten seconds of diagnostics in fixed memory.
sealed class RecentAudioEvents {
    const int Slots=100;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly long[] ticks=new long[Slots];
    readonly int[] counts=new int[Slots], maxima=new int[Slots];
    public void Add(int count,int maximum){
        lock(ticks){
            long tick=clock.ElapsedMilliseconds/100;
            int i=(int)(tick%Slots);
            if(ticks[i]!=tick){ticks[i]=tick;counts[i]=0;maxima[i]=0;}
            counts[i]+=count;maxima[i]=Math.Max(maxima[i],maximum);
        }
    }
    public void Read(out int count,out int maximum){
        lock(ticks){
            long oldest=clock.ElapsedMilliseconds/100-Slots;
            count=0;maximum=0;
            for(int i=0;i<Slots;i++)if(ticks[i]>oldest){
                count+=counts[i];maximum=Math.Max(maximum,maxima[i]);
            }
        }
    }
    public void Clear(){lock(ticks){Array.Clear(counts,0,Slots);Array.Clear(maxima,0,Slots);}}
}

sealed class PhoneInput : IDisposable {
    internal const int Port=48620;
    internal const int StallMs=600;
    const int FrameBytes=Buffer.Samples*2;
    readonly TcpListener listener;
    readonly Thread receiver;
    readonly Action<byte[]> recordFrame;
    readonly Action disconnected;
    readonly bool resetStale;
    readonly object gate=new object();
    // Capacity absorbs bursts; it is not the target playback delay.
    internal const int Capacity=24;
    const int StartFrames=3;
    readonly byte[][] frames=Enumerable.Range(0,Capacity).Select(i=>new byte[FrameBytes]).ToArray();
    readonly RecentAudioEvents drops=new RecentAudioEvents();
    int head,count;
    double filteredDepth,shortenBudget;
    bool priming=true;
    TcpClient active;
    volatile bool stopping;
    public volatile IPAddress Peer;
    public volatile string Error;
    public PhoneInput():this(IPAddress.Any,Port){}
    internal PhoneInput(IPAddress bind,int port,Action<byte[]> recordFrame=null,Action disconnected=null,bool resetStale=false){
        this.resetStale=resetStale;
        this.recordFrame=recordFrame;this.disconnected=disconnected;
        listener=new TcpListener(bind,port);
        listener.Start(1);
        receiver=new Thread(ReceiveLoop){IsBackground=true,Name="MicBridge network audio"};
        try{receiver.Start();}catch{listener.Stop();throw;}
    }
    internal int LocalPort {get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
    internal static string Addresses(){
        try{return String.Join(" / ",Dns.GetHostAddresses(Dns.GetHostName())
            .Where(a=>a.AddressFamily==AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Select(a=>a.ToString()));}
        catch(SocketException){return "";}
    }
    static bool Fill(Socket socket,byte[] data){
        int offset=0;
        while(offset<data.Length){
            int n=socket.Receive(data,offset,data.Length-offset,SocketFlags.None);
            if(n==0)return false;
            offset+=n;
        }
        return true;
    }
    void ReceiveLoop(){
        try{
            while(!stopping){
                using(var client=listener.AcceptTcpClient()){
                    lock(gate){if(stopping)return;active=client;}
                    try{
                        client.ReceiveTimeout=4000;
                        Socket socket=client.Client;
                        var header=new byte[4];
                        if(!Fill(socket,header) || System.Text.Encoding.ASCII.GetString(header)!="MBR1")continue;
                        var frame=new byte[FrameBytes];
                        Peer=((IPEndPoint)socket.RemoteEndPoint).Address;
                        int previous=Environment.TickCount;
                        while(!stopping && Fill(socket,frame)){
                            int now=Environment.TickCount;
                            if(resetStale && unchecked((uint)(now-previous))>=StallMs){
                                lock(gate){head=count=0;filteredDepth=shortenBudget=0;priming=true;}
                            }
                            previous=now;
                            if(recordFrame!=null)recordFrame(frame);
                            lock(gate){
                                if(count==frames.Length){
                                    head=(head+1)%frames.Length;count--;drops.Add(1,0);
                                }
                                int tail=(head+count)%frames.Length;
                                var spare=frames[tail];frames[tail]=frame;frame=spare;
                                count++;
                            }
                        }
                    }catch(SocketException){/* Peer closed or timed out; accept its next connection. */}
                    finally{lock(gate){Peer=null;active=null;head=count=0;filteredDepth=shortenBudget=0;priming=true;drops.Clear();}if(disconnected!=null)disconnected();}
                }
            }
        }catch(Exception e){if(!stopping)Error=e.Message;}
    }
    public void Snapshot(out int bufferedMs,out int droppedFrames){
        lock(gate){int unused;drops.Read(out droppedFrames,out unused);bufferedMs=count*20;}
    }
    public int Read(short[] samples,bool outputDrained=false){
        int budget;
        lock(gate){
            if(count==0){
                if(outputDrained){priming=true;filteredDepth=shortenBudget=0;}
                return 0;
            }
            if(priming && count<StartFrames)return 0;
            priming=false;
            System.Buffer.BlockCopy(frames[head],0,samples,0,FrameBytes);
            head=(head+1)%frames.Length;count--;
            // Filter burst peaks. Only compress when both the trend and the current
            // queue are high; leave normal traffic sample-identical.
            filteredDepth+=(count-filteredDepth)*0.04;
            double excess=Math.Min(count,filteredDepth)-6;
            if(excess<=0)shortenBudget=0;
            else shortenBudget=Math.Min(768,shortenBudget+Math.Min(144,excess*18));
            budget=(int)shortenBudget;
        }
        if(budget<384)return Buffer.Samples;
        int removed=Shorten(samples,budget);
        lock(gate){shortenBudget=Math.Max(0,shortenBudget-removed);}
        return Buffer.Samples-removed;
    }
    // Crossfade between similar waveform segments instead of dropping a whole
    // 20 ms frame. Keep the original ends for continuity across frame boundaries.
    static int Shorten(short[] samples,int budget){
        const int start=96, overlap=144;
        int best=128;
        double minimum=double.MaxValue;
        int limit=Math.Min(budget,Buffer.Samples-start-overlap-1);
        for(int shift=128;shift<=limit;shift+=2){
            double error=0;
            for(int i=0;i<overlap;i+=4){
                double delta=samples[start+i]-samples[start+shift+i];
                error+=delta*delta;
            }
            if(error<=minimum){minimum=error;best=shift;}
        }
        for(int i=0;i<overlap;i++){
            int at=start+i;
            samples[at]=(short)((samples[at]*(overlap-1-i)+samples[at+best]*i)/(overlap-1));
        }
        int tail=start+overlap;
        Array.Copy(samples,tail+best,samples,tail,Buffer.Samples-tail-best);
        return best;
    }
    public void Dispose(){
        lock(gate){stopping=true;if(active!=null)active.Close();}
        listener.Stop();
        receiver.Join();
    }
}
