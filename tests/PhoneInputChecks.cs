using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// Compile with windows/PhoneInput.cs to exercise the real receiver without opening an audio device.
static class Buffer { public const int Samples=960; }

static class PhoneInputChecks {
    static void Require(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void Wait(Func<bool> predicate){
        var timer=Stopwatch.StartNew();
        while(!predicate()){Require(timer.ElapsedMilliseconds<5000,"Timed out");Thread.Sleep(1);}
    }
    static int Depth(PhoneInput p){int ms,drops;p.Snapshot(out ms,out drops);return ms;}
    static int Drops(PhoneInput p){int ms,drops;p.Snapshot(out ms,out drops);return drops;}
    static TcpClient Open(PhoneInput p){
        var client=new TcpClient();client.Connect(IPAddress.Loopback,p.LocalPort);
        var stream=client.GetStream();
        var header=System.Text.Encoding.ASCII.GetBytes("MBR1");
        stream.Write(header,0,1);stream.Write(header,1,3);
        Wait(()=>p.Peer!=null);
        return client;
    }
    static void CheckRateMismatch(){
        var pcm=new short[960];
        var frame=new byte[1920];
        using(var phone=new PhoneInput(IPAddress.Loopback,0))
        using(var client=Open(phone)){
            client.NoDelay=true;
            var stream=client.GetStream();
            int credit=0,framesPlayed=0,compressed=0;
            for(int n=0;n<1000;n++){
                for(int i=0;i<pcm.Length;i++)
                    pcm[i]=(short)(12000*Math.Sin((n*960+i)*2*Math.PI/240));
                pcm[0]=(short)n;pcm[959]=(short)(-n);
                System.Buffer.BlockCopy(pcm,0,frame,0,frame.Length);
                int depth=Depth(phone),drops=Drops(phone);
                stream.Write(frame,0,frame.Length);
                Wait(()=>Depth(phone)>depth || Drops(phone)>drops);
                credit+=864; // output consumes 90% of incoming samples per simulated tick
                while(credit>=960 && Depth(phone)>0){
                    int length=phone.Read(pcm);
                    if(length==0)break;
                    Require(pcm[length-1]==-pcm[0],"Lost PCM frame boundary");
                    if(Drops(phone)==0)Require(pcm[0]==framesPlayed,"Missing source frame");
                    credit-=length;framesPlayed++;
                    if(length<960)compressed++;
                }
            }
            Console.WriteLine("Rate mismatch: dropped={0} frames, shortened={1}, queued={2} ms",Drops(phone),compressed,Depth(phone));
            Require(Drops(phone)==0 && compressed>0,"Persistent rate mismatch caused hard drops");
        }
    }
    static void Main(string[] args){
        CheckRateMismatch();
        if(args.Length>0 && args[0]=="--drift-only")return;
        var samples=new short[960];
        var frame=new byte[1920];
        using(var phone=new PhoneInput(IPAddress.Loopback,0)){
            using(var client=Open(phone)){
                var stream=client.GetStream();
                var burst=new byte[frame.Length*10];
                for(int batch=0;batch<12;batch++){
                    for(int i=0;i<10;i++)burst[i*frame.Length]=(byte)(batch*10+i);
                    stream.Write(burst,0,burst.Length);
                    Wait(()=>Depth(phone)>=200 || Drops(phone)>0);
                    if(Drops(phone)!=0)Console.Error.WriteLine("Dropped frames in 200 ms batch: "+Drops(phone));
                    Require(Drops(phone)==0,"200 ms batch lost audio");
                    for(int i=0;i<10;i++){
                        Require(phone.Read(samples)==960 && samples[0]==batch*10+i,"Discontinuous audio");
                        Thread.Sleep(20);
                    }
                }
            }
            Wait(()=>phone.Peer==null);
            using(var client=Open(phone)){
                var stream=client.GetStream();
                for(int i=0;i<frame.Length;i++)frame[i]=(byte)(i%251);
                stream.Write(frame,0,37);
                Require(phone.Read(samples)==0,"Premature partial frame");
                stream.Write(frame,37,frame.Length-37);
                Wait(()=>Depth(phone)==20);
                Require(phone.Read(samples,true)==0,"Start before initial prefill");
                stream.Write(frame,0,frame.Length);stream.Write(frame,0,frame.Length);
                Wait(()=>Depth(phone)==60);
                Require(phone.Read(samples)==960,"Fragmented frame");
                for(int i=0;i<960;i++)Require(samples[i]==BitConverter.ToInt16(frame,i*2),"PCM alignment");
                const int blocks=90000;
                for(int i=0;i<blocks;i++){
                    frame[0]=(byte)i;frame[1]=(byte)(i>>8);frame[2]=(byte)(i>>16);frame[3]=0;
                    stream.Write(frame,0,frame.Length);
                }
                Wait(()=>Depth(phone)==PhoneInput.Capacity*20 && Drops(phone)>0);
                // TCP can still have the tail of the burst in flight.
                bool foundLast=false;
                Wait(()=>{
                    while(phone.Read(samples)>0){
                        if(((ushort)samples[0]+(samples[1]<<16))==blocks-1)foundLast=true;
                    }
                    return foundLast;
                });
                Console.WriteLine("Received latest audio after 90,000 frames with stalled playout.");
            }
            Wait(()=>phone.Peer==null);
            Require(Depth(phone)==0 && Drops(phone)==0,"Session cleanup");
            using(var client=Open(phone)){
                var stream=client.GetStream();
                for(int i=0;i<PhoneInput.Capacity+4;i++){frame[0]=(byte)i;frame[1]=0;stream.Write(frame,0,frame.Length);}
                Wait(()=>Drops(phone)==4);
                for(int i=4;i<PhoneInput.Capacity+4;i++)Require(phone.Read(samples)==960 && samples[0]==i,"Overflow order");
                Require(phone.Read(samples,true)==0,"Output ran dry");
                stream.Write(frame,0,frame.Length);Wait(()=>Depth(phone)==20);
                Require(phone.Read(samples,true)==0,"Missing rebuffer after starvation");
                var timer=Stopwatch.StartNew();
                for(int i=0;i<550;i++){
                    stream.Write(frame,0,frame.Length);
                    while(timer.ElapsedMilliseconds<(i+1)*20)Thread.Sleep(1);
                    while(phone.Read(samples)>0){}
                }
                Require(Drops(phone)==0,"10-second stats did not expire or unexpected drops");
                Console.WriteLine("Reconnect, fragment alignment, overflow order and 10 s expiry passed.");
            }
        }
        var pending=new PhoneInput(IPAddress.Loopback,0);
        using(var client=Open(pending)){pending.Dispose();}
        Console.WriteLine("Stopped during blocked receive.");
    }
}
