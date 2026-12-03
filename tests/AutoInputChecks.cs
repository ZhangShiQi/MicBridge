using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

static class AutoInputChecks {
    static void Require(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void Wait(Func<bool> ready){
        var clock=Stopwatch.StartNew();
        while(!ready()){Require(clock.ElapsedMilliseconds<3000,"network frame timeout");Thread.Sleep(1);}
    }
    static int Main(){
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".wav");
        var audio=new Audio();
        var route=new AutoInput(audio);
        var recording=new WaveRecording(path,audio);
        var samples=new short[960];
        audio.Recording=recording;
        try{
            using(var p=new PhoneInput(IPAddress.Loopback,0,route.PhoneFrame,route.Disconnected,true)){
                Action local=()=>{
                    for(int i=0;i<samples.Length;i++)samples[i]=-1000;
                    route.Read(p,true,samples,960,"test mic");
                };
                local();
                Require(route.CurrentName=="test mic" && samples[0]==-1000,"missing fallback");
                using(var client=new TcpClient()){
                    client.Connect(IPAddress.Loopback,p.LocalPort);
                    var stream=client.GetStream();
                    var header=System.Text.Encoding.ASCII.GetBytes("MBR1");
                    stream.Write(header,0,4);Wait(()=>p.Peer!=null);
                    byte[] zero=new byte[1920];
                    stream.Write(zero,0,1920);stream.Write(zero,0,1920);
                    Wait(()=>Depth(p)==40);local();
                    Require(!route.UsingPhone,"premature switch");
                    stream.Write(zero,0,1920);Wait(()=>Depth(p)==60);local();
                    Require(route.UsingPhone && samples[0]==0,"quiet phone not selected");
                    Thread.Sleep(100);local();Require(route.UsingPhone,"short jitter caused a switch");
                    Thread.Sleep(PhoneInput.StallMs);local();
                    Require(!route.UsingPhone && samples[0]==-1000,"stalled phone blocked fallback");
                    var tone=new byte[1920];
                    for(int i=0;i<tone.Length;i+=2){tone[i]=0xd0;tone[i+1]=7;}
                    for(int i=0;i<5;i++)stream.Write(tone,0,tone.Length);
                    Wait(()=>Depth(p)==100);local();
                    Require(route.UsingPhone && samples[0]==2000,"recovery replayed stale frames");
                }
                Wait(()=>p.Peer==null);
                Wait(()=>{local();return !route.UsingPhone;});
                Require(samples[0]==-1000,"disconnect did not restore mic");
                Thread.Sleep(25);
                Require(route.Read(p,true,samples,0,null)==960 && route.CurrentName==null && samples.All(v=>v==0),"missing silence");
            }
            recording.Stop();recording.Wait();
            Require(recording.Problem==null,"recording failed");
            byte[] data=File.ReadAllBytes(path);
            var pcm=new short[(data.Length-44)/2];
            System.Buffer.BlockCopy(data,44,pcm,0,pcm.Length*2);
            Require(pcm.Contains((short)-1000) && pcm.Contains((short)2000),"WAV missing a source");
            Require(pcm.Count(v=>v==0)>24000,"missing outage in recording timeline");
            Require(!FallbackMicrophone.Eligible(new Wave.Device{Name="CABLE Output (VB-Audio Virtual C"}),"cable loop");
            Console.WriteLine("Fallback, quiet phone, short jitter, stall, recovery, disconnect, silence and continuous WAV passed.");
            return 0;
        }finally{recording.Stop();recording.Wait();if(File.Exists(path))File.Delete(path);}
    }
    static int Depth(PhoneInput p){int ms,drops;p.Snapshot(out ms,out drops);return ms;}
}
