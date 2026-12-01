using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// Compile alongside the Windows sources with /main:RecordingChecks.
static class RecordingChecks {
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static void Wait(Func<bool> done){
        var clock=Stopwatch.StartNew();
        while(!done()){Check(clock.ElapsedMilliseconds<6000,"Timed out");Thread.Sleep(2);}
    }
    static Audio Settings(){return new Audio{GainDb=6,Chain=Effect.Preset()};}
    static void Edit(Audio audio,int n,Effect[] original){
        if(n==20)audio.GainDb=18;
        if(n==35){original[0].Values=new[]{420};audio.Chain=(Effect[])original.Clone();}
        if(n==45)audio.Chain=new[]{original[2],original[0]};
        if(n==55)audio.Chain=new Effect[0];
        if(n==65)audio.Chain=original;
        if(n==80)audio.Chain=new[]{new Effect(EffectKind.Tone)};
    }
    static void CheckFile(string path,bool disconnect){
        var source=Settings();
        var reference=Settings();
        var recording=new WaveRecording(path,source);
        var sourceLayers=source.Chain;var referenceLayers=reference.Chain;int received=0;
        const int blocks=100;
        var expected=new byte[blocks*1920];
        using(var receiver=new PhoneInput(IPAddress.Loopback,0,
            frame=>{Edit(source,received++,sourceLayers);recording.Capture(frame,frame.Length);},()=>recording.Stop("Disconnected"))){
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,receiver.LocalPort);
                var stream=client.GetStream();
                var header=System.Text.Encoding.ASCII.GetBytes("MBR1");stream.Write(header,0,4);
                for(int n=0;n<blocks;n++){
                    var pcm=new short[960];
                    for(int i=0;i<pcm.Length;i++)pcm[i]=(short)(12000*Math.Sin((n*960+i)*0.037));
                    var data=new byte[1920];System.Buffer.BlockCopy(pcm,0,data,0,data.Length);
                    stream.Write(data,0,37);stream.Write(data,37,data.Length-37);
                    Edit(reference,n,referenceLayers);
                    reference.Process(pcm,pcm.Length);
                    System.Buffer.BlockCopy(pcm,0,expected,n*1920,1920);
                }
                Wait(()=>recording.Samples==blocks*960);
                int depth,drops;receiver.Snapshot(out depth,out drops);
                Check(drops==blocks-PhoneInput.Capacity,"Playout did not overflow as expected");
                if(!disconnect)recording.Stop();
            }
            recording.Wait();
        }
        Check(recording.Finished && (recording.Problem!=null)==disconnect,"Wrong completion state");
        string saved=disconnect ? recording.PartialPath : path;
        byte[] wav=File.ReadAllBytes(saved);
        Check(wav.Length==44+expected.Length && BitConverter.ToInt32(wav,40)==expected.Length,"WAV length");
        Check(BitConverter.ToInt32(wav,4)==wav.Length-8 && BitConverter.ToInt32(wav,24)==48000,"WAV header");
        for(int i=0;i<expected.Length;i++)Check(wav[i+44]==expected[i],"Recorded PCM differs at "+i);
        Check(!File.Exists(disconnect ? path : recording.PartialPath),"Incorrect final file name");
        Console.WriteLine("Verified 96,000 effected samples, 76 monitor frames dropped; "+(disconnect?"disconnect retained partial WAV":"normal stop finalized WAV"));
    }
    static void Main(){
        string prefix=Path.Combine(Path.GetTempPath(),"micbridge-test-"+Guid.NewGuid().ToString("N"));
        try{CheckFile(prefix+".wav",false);CheckFile(prefix+"-interrupt.wav",true);}
        finally{foreach(var f in new[]{prefix+".wav",prefix+".partial.wav",prefix+"-interrupt.wav",prefix+"-interrupt.partial.wav"})if(File.Exists(f))File.Delete(f);}
    }
}
