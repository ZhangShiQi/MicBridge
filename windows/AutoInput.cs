using System;
using System.Diagnostics;
using System.Threading;

// Read local input on the audio worker, including while the phone is active. This
// keeps the capture ring current and prevents replaying old microphone samples.
sealed class FallbackMicrophone : IDisposable {
    readonly string key;
    readonly Buffer[] buffers=new Buffer[5];
    readonly Stopwatch clock=Stopwatch.StartNew();
    long nextScan,lastData;
    Wave.Device opened;
    IntPtr handle;
    int head;
    public string Name {get{return opened==null ? null : opened.Key;}}
    public FallbackMicrophone(string key){this.key=key;}
    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    static extern uint waveInMessage(IntPtr device,uint message,out uint preferred,out uint flags);
    internal static bool Eligible(Wave.Device d){
        return !d.Name.StartsWith("CABLE Output",StringComparison.OrdinalIgnoreCase)
            && !(d.Name.StartsWith("CABLE-",StringComparison.OrdinalIgnoreCase) && d.Name.IndexOf("Output",StringComparison.OrdinalIgnoreCase)>=0);
    }
    void Refresh(){
        var devices=Wave.Devices(true);
        Wave.Device selected;
        if(String.IsNullOrEmpty(key)){
            uint id,flags;
            selected=waveInMessage(new IntPtr(-1),0x2015,out id,out flags)==0 ? devices.Find(d=>d.Id==id) : null;
        }else selected=devices.Find(d=>d.Key==key);
        if(selected!=null && !Eligible(selected))selected=null;
        if(opened!=null && selected!=null && opened.Id==selected.Id && opened.Key==selected.Key)return;
        Dispose();
        if(selected==null)return;
        var format=Wave.Format.Mono();
        Wave.Check(Wave.waveInOpen(out handle,(uint)selected.Id,ref format,IntPtr.Zero,IntPtr.Zero,0),"打开备选输入");
        for(int i=0;i<buffers.Length;i++){buffers[i]=new Buffer(handle,true);buffers[i].Capture();}
        Wave.Check(Wave.waveInStart(handle),"启动备选输入");
        opened=selected;lastData=clock.ElapsedMilliseconds;
    }
    public int Read(short[] samples){
        long now=clock.ElapsedMilliseconds;
        try{
            if(now>=nextScan){nextScan=now+1000;Refresh();}
            if(opened!=null && buffers[head].Done){
                int count=buffers[head].Read(samples);buffers[head].Capture();head=(head+1)%buffers.Length;
                if(count>0)lastData=now;
                return count;
            }
            if(opened!=null && now-lastData>300)Dispose();
        }catch(InvalidOperationException){Dispose();}
        return 0;
    }
    public void Dispose(){
        if(handle!=IntPtr.Zero)Wave.waveInReset(handle);
        for(int i=0;i<buffers.Length;i++){if(buffers[i]!=null){buffers[i].Dispose();buffers[i]=null;}}
        if(handle!=IntPtr.Zero)Wave.waveInClose(handle);
        handle=IntPtr.Zero;opened=null;head=0;
    }
}

sealed class AutoInput {
    readonly object gate=new object();
    readonly short[] silence=new short[Buffer.Samples];
    readonly Audio audio;
    readonly Stopwatch clock=Stopwatch.StartNew();
    int streak;
    bool phoneActive;
    long lastPhone,nextSilence;
    WaveRecording recorded;
    long recordStart,recordSamples;
    bool previousPhone;
    internal volatile string CurrentName;
    internal volatile bool UsingPhone;
    public AutoInput(Audio audio){this.audio=audio;}
    // Phone recording taps the unmodified network frames before monitor jitter correction.
    void Record(Array frame,int bytes,bool phone){
        var session=Volatile.Read(ref audio.Recording);
        if(session==null){recorded=null;return;}
        long now=clock.ElapsedMilliseconds;
        if(recorded!=session){recorded=session;recordStart=now-session.ElapsedMilliseconds;recordSamples=0;}
        if(recordSamples==0 || previousPhone!=phone || frame==silence){
            long missing=(now-recordStart)*48-recordSamples;
            while(missing>=Buffer.Samples && !session.Finished){session.Capture(silence,Buffer.Samples*2);recordSamples+=Buffer.Samples;missing-=Buffer.Samples;}
            if(previousPhone!=phone){recordStart=now;recordSamples=0;}
        }
        session.Capture(frame,bytes);recordSamples+=bytes/2;previousPhone=phone;
    }
    public void PhoneFrame(byte[] frame){
        lock(gate){
            long now=clock.ElapsedMilliseconds;
            if(now-lastPhone>=PhoneInput.StallMs){streak=0;phoneActive=false;}
            lastPhone=now;
            if(streak<3)streak++;
            if(streak>=3){phoneActive=true;Record(frame,frame.Length,true);}
        }
    }
    public void Disconnected(){lock(gate){streak=0;phoneActive=false;}}
    public int Read(PhoneInput phone,bool drained,short[] samples,int localCount,string localName){
        lock(gate){
            long now=clock.ElapsedMilliseconds;
            if(now-lastPhone>=PhoneInput.StallMs){phoneActive=false;streak=0;}
            UsingPhone=phoneActive;
            if(phoneActive){
                CurrentName="iPhone";nextSilence=now;
                return phone.Read(samples,drained);
            }
            if(localCount>0){
                CurrentName=localName;nextSilence=now+20;Record(samples,localCount*2,false);return localCount;
            }
            if(localName!=null)return 0;
            CurrentName=null;
            if(now<nextSilence)return 0;
            nextSilence=now+20;
            Array.Clear(samples,0,samples.Length);
            Record(silence,silence.Length*2,false);return samples.Length;
        }
    }
}
