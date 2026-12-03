using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Wave {
    const string Lib = "winmm.dll";
    [StructLayout(LayoutKind.Sequential, Pack=2)]
    internal struct Format {
        public ushort tag, channels;
        public uint rate, bytesPerSecond;
        public ushort align, bits, extra;
        public static Format Mono() { return new Format { tag=1, channels=1, rate=48000, bytesPerSecond=96000, align=2, bits=16 }; }
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Header {
        public IntPtr data;
        public uint length, recorded;
        public UIntPtr user;
        public uint flags, loops;
        public IntPtr next;
        public UIntPtr reserved;
    }
    [DllImport(Lib)] internal static extern uint waveInGetNumDevs();
    [DllImport(Lib)] internal static extern uint waveOutGetNumDevs();
    [DllImport(Lib)] static extern uint waveInGetDevCapsW(UIntPtr id, IntPtr caps, uint size);
    [DllImport(Lib)] static extern uint waveOutGetDevCapsW(UIntPtr id, IntPtr caps, uint size);
    internal sealed class Device {
        public int Id;
        public string Name;
        public int Occurrence=1;
        public string Key {get{return Occurrence==1 ? Name : Name+" ["+Occurrence+"]";}}
        public override string ToString(){return Key;}
        public bool IsCable {get{return Name.StartsWith("CABLE Input",StringComparison.OrdinalIgnoreCase) && Name.IndexOf("VB-Audio",StringComparison.OrdinalIgnoreCase)>=0;}}
    }
    internal static List<Device> Devices(bool input) {
        var devices=new List<Device>();
        int count=(int)(input ? waveInGetNumDevs() : waveOutGetNumDevs());
        int size=input ? 80 : 84;
        IntPtr caps=Marshal.AllocHGlobal(size);
        try {
            for(int i=0;i<count;i++) {
                UIntPtr id=(UIntPtr)(uint)i;
                uint error=input ? waveInGetDevCapsW(id,caps,(uint)size) : waveOutGetDevCapsW(id,caps,(uint)size);
                if(error!=0) continue;
                string device=Marshal.PtrToStringUni(IntPtr.Add(caps,8),32).TrimEnd('\0');
                devices.Add(new Device{Id=i,Name=device,Occurrence=1+devices.FindAll(d=>d.Name==device).Count});
            }
        } finally { Marshal.FreeHGlobal(caps); }
        return devices;
    }
    [DllImport(Lib)] internal static extern uint waveInOpen(out IntPtr h,uint id,ref Format f,IntPtr cb,IntPtr ctx,uint flags);
    [DllImport(Lib)] internal static extern uint waveOutOpen(out IntPtr h,uint id,ref Format f,IntPtr cb,IntPtr ctx,uint flags);
    [DllImport(Lib)] internal static extern uint waveInPrepareHeader(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveOutPrepareHeader(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveInUnprepareHeader(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveOutUnprepareHeader(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveInAddBuffer(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveOutWrite(IntPtr h,IntPtr p,int n);
    [DllImport(Lib)] internal static extern uint waveInStart(IntPtr h);
    [DllImport(Lib)] internal static extern uint waveInReset(IntPtr h);
    [DllImport(Lib)] internal static extern uint waveOutReset(IntPtr h);
    [DllImport(Lib)] internal static extern uint waveInClose(IntPtr h);
    [DllImport(Lib)] internal static extern uint waveOutClose(IntPtr h);
    internal static void Check(uint error,string action) {
        if(error!=0) throw new InvalidOperationException(action+"失败（Windows 音频错误 "+error+"）");
    }
}

sealed class Buffer : IDisposable {
    public const int Samples=960;
    static readonly int Size=Marshal.SizeOf(typeof(Wave.Header));
    static readonly int Flags=Marshal.OffsetOf(typeof(Wave.Header),"flags").ToInt32();
    readonly bool input;
    readonly IntPtr device;
    IntPtr header, data;
    bool prepared;
    public Buffer(IntPtr device,bool input) {
        this.device=device; this.input=input;
        try {
            data=Marshal.AllocHGlobal(Samples*2);
            header=Marshal.AllocHGlobal(Size);
            Marshal.StructureToPtr(new Wave.Header { data=data,length=Samples*2 },header,false);
            Wave.Check(input ? Wave.waveInPrepareHeader(device,header,Size) : Wave.waveOutPrepareHeader(device,header,Size),"准备缓冲区");
            prepared=true;
        } catch { Dispose(); throw; }
    }
    public bool Done { get { return (Marshal.ReadInt32(header,Flags)&1)!=0; } }
    public bool Queued { get { return (Marshal.ReadInt32(header,Flags)&16)!=0; } }
    public void Capture() { Wave.Check(Wave.waveInAddBuffer(device,header,Size),"采集"); }
    public int Read(short[] samples) {
        int count=Math.Min(Samples,Marshal.ReadInt32(header,IntPtr.Size+4)/2);
        Marshal.Copy(data,samples,0,count); return count;
    }
    public int PlaySamples { get; private set; }
    public void Play(short[] samples,int count) {
        Marshal.Copy(samples,0,data,count);
        Marshal.WriteInt32(header,IntPtr.Size,count*2);
        Wave.Check(Wave.waveOutWrite(device,header,Size),"输出");
        PlaySamples=count;
    }
    public void Dispose() {
        if(prepared) {
            uint error=input ? Wave.waveInUnprepareHeader(device,header,Size) : Wave.waveOutUnprepareHeader(device,header,Size);
            if(error!=0) return;
        }
        Marshal.FreeHGlobal(header); Marshal.FreeHGlobal(data);
    }
}

sealed class Audio {
    public volatile SpectrumBuffer Spectrum;
    short[] original;
    public volatile int GainDb;
    public volatile Effect[] Chain=new Effect[0];
    double[] scratch=new double[Buffer.Samples];
    public int Peak, Reduction;
    static void PublishMax(ref int meter,int value) {
        int previous=Volatile.Read(ref meter);
        while(previous<value) {
            int observed=Interlocked.CompareExchange(ref meter,value,previous);
            if(observed==previous) return;
            previous=observed;
        }
    }
    public volatile bool Stop;
    public volatile string Error;
    double envelope=1, gain=1;
    const double Ceiling=29204; // -1 dBFS sample peak
    public void Process(short[] samples,int count) {
        double target=Math.Pow(10,GainDb/20.0), minGain=1;
        var capture=Spectrum;
        if(capture!=null){
            if(original==null || count>original.Length)original=new short[Math.Max(count,Buffer.Samples)];
            Array.Copy(samples,original,count);
        }
        if(count>scratch.Length) Array.Resize(ref scratch,count);
        for(int i=0;i<count;i++) scratch[i]=samples[i];
        foreach(var effect in Chain) effect.Apply(scratch,count);
        int peak=0;
        for(int i=0;i<count;i++) {
            gain+=(target-gain)*0.004; // smooth slider changes over about 5 ms
            double x=scratch[i]*gain;
            double allowed=Math.Min(1,Ceiling/Math.Max(1,Math.Abs(x)));
            envelope=Math.Min(allowed,envelope+(1-envelope)*0.00025);
            samples[i]=(short)Math.Round(x*envelope);
            peak=Math.Max(peak,Math.Abs((int)samples[i]));
            minGain=Math.Min(minGain,envelope);
        }
        if(capture!=null)capture.Append(original,samples,count);
        PublishMax(ref Peak,peak);
        PublishMax(ref Reduction,(int)Math.Round(-20*Math.Log10(minGain)));
    }
    public volatile PhoneInput Phone;
    public WaveRecording Recording;
    volatile bool inputReady;
    public volatile AutoInput Automatic;
    public bool CanRecord {get{return inputReady && !Stop && (Automatic!=null || Phone==null || Phone.Peer!=null);}}
    void CaptureRecording(Array frame,int bytes){
        var recording=Volatile.Read(ref Recording);
        if(recording!=null)recording.Capture(frame,bytes);
    }
    void EndRecording(string reason){
        var recording=Volatile.Read(ref Recording);
        if(recording!=null)recording.Stop(reason);
    }
    IPAddress Peer {get{var phone=Phone;return phone==null ? null : phone.Peer;}}
    public int ProcessPeakUs;
    public volatile int OutputQueueMs;
    public volatile int LastFrameTick;
    readonly Stopwatch probeClock=Stopwatch.StartNew();
    IPAddress probePeer;
    bool probing;
    string rtt="—";
    public long? RttMs {get;private set;}
    // Called on the UI thread. ICMP has its own timeout and never blocks audio.
    public async void RefreshRtt(){
        IPAddress peer=Peer;
        bool changed=!Object.Equals(peer,probePeer);
        if(changed){probePeer=peer;rtt="—";RttMs=null;}
        if(peer==null || probing || (!changed && probeClock.ElapsedMilliseconds<2000))return;
        probing=true;probeClock.Restart();
        try {
            using(var ping=new Ping()){
                var reply=await ping.SendPingAsync(peer,750);
                if(Object.Equals(peer,Peer)){
                    RttMs=reply.Status==IPStatus.Success ? (long?)reply.RoundtripTime : null;
                    rtt=RttMs.HasValue ? RttMs.Value+" ms" : "无应答";
                }
            }
        } catch(PingException){if(Object.Equals(peer,Peer)){rtt="不可用";RttMs=null;}}
        finally{probing=false;}
    }
    public string Rtt { get{return rtt;} }
    public void Run(int mic,int outputId,bool wifi=false,string fallbackKey=null) {
        IntPtr source=IntPtr.Zero,sink=IntPtr.Zero;

        PhoneInput phone=null;
        FallbackMicrophone fallback=null;
        var inputs=new Buffer[5]; var outputs=new Buffer[5];
        try {
            var f=Wave.Format.Mono();
            Wave.Check(Wave.waveOutOpen(out sink,(uint)outputId,ref f,IntPtr.Zero,IntPtr.Zero,0),"打开输出设备");
            if(fallbackKey!=null){
                Automatic=new AutoInput(this);
                fallback=new FallbackMicrophone(fallbackKey);
                Phone=phone=new PhoneInput(IPAddress.Any,PhoneInput.Port,Automatic.PhoneFrame,Automatic.Disconnected,true);
            }else if(wifi)Phone=phone=new PhoneInput(IPAddress.Any,PhoneInput.Port,
                frame=>CaptureRecording(frame,frame.Length),()=>EndRecording("iPhone 连接已中断"));
            else Wave.Check(Wave.waveInOpen(out source,(uint)mic,ref f,IntPtr.Zero,IntPtr.Zero,0),"打开输入设备");
            for(int i=0;i<inputs.Length;i++) {
                if(!wifi){inputs[i]=new Buffer(source,true); inputs[i].Capture();}
                outputs[i]=new Buffer(sink,false);
            }
            if(!wifi)Wave.Check(Wave.waveInStart(source),"启动采集");
            inputReady=true;
            var samples=new short[Buffer.Samples]; int read=0,write=0;
            var idle=Stopwatch.StartNew();
            while(!Stop) {
                if(wifi && phone.Error!=null)throw new InvalidOperationException(phone.Error);
                bool outputBusy=outputs[write].Queued;
                if(outputBusy || (!wifi && !inputs[read].Done)) {
                    if(idle.ElapsedMilliseconds>5000) throw new InvalidOperationException("音频设备无响应，请检查连接并重新开始。");
                    Thread.Sleep(2); continue;
                }
                idle.Restart();
                int count;
                if(fallback!=null){
                    int local=fallback.Read(samples);
                    count=Automatic.Read(phone,!outputs[(write+outputs.Length-1)%outputs.Length].Queued,samples,local,fallback.Name);
                }else if(wifi)count=phone.Read(samples,!outputs[(write+outputs.Length-1)%outputs.Length].Queued);
                else {count=inputs[read].Read(samples);inputs[read].Capture();read=(read+1)%inputs.Length;}
                if(count==0){Thread.Sleep(2);continue;}
                if(!wifi)CaptureRecording(samples,count*2);
                long before=Stopwatch.GetTimestamp();
                Process(samples,count);
                PublishMax(ref ProcessPeakUs,(int)((Stopwatch.GetTimestamp()-before)*1000000L/Stopwatch.Frequency));
                int queued=0;
                foreach(var b in outputs)if(b.Queued)queued+=b.PlaySamples;
                OutputQueueMs=queued/48;
                outputs[write].Play(samples,count); write=(write+1)%outputs.Length;
                LastFrameTick=Environment.TickCount;

            }
        } catch(Exception e) { Error=e.Message; }
        finally {

            inputReady=false;EndRecording(Error ?? "输入处理已停止");
            if(phone!=null)phone.Dispose();
            if(fallback!=null)fallback.Dispose();
            if(source!=IntPtr.Zero) Wave.waveInReset(source);
            if(sink!=IntPtr.Zero) Wave.waveOutReset(sink);
            foreach(var b in inputs) if(b!=null) b.Dispose();
            foreach(var b in outputs) if(b!=null) b.Dispose();
            if(source!=IntPtr.Zero) Wave.waveInClose(source);
            if(sink!=IntPtr.Zero) Wave.waveOutClose(sink);
        }
    }
}

sealed class PanelForm : Form {
    EventWaitHandle showRequested;
    readonly NotifyIcon tray=new NotifyIcon();
    readonly ContextMenuStrip trayMenu=new ContextMenuStrip();
    Icon bridgeIcon;
    FormWindowState restoreState=FormWindowState.Normal;

    readonly Button update=new Button();
    bool checking,pendingUpdate;
    DateTime nextCheck=DateTime.UtcNow.AddSeconds(3);
    async void CheckUpdates(bool manual){
        if(checking || IsDisposed)return;
        if(pendingUpdate){
            if(!manual)return;
            if(recorder!=null && recorder.SavingCopy){MessageBox.Show(this,"正在保存录音副本，请稍后再更新。","重启更新");return;}
            if(worker!=null && worker.IsAlive){
                MessageBox.Show(this, audio.Stop ? "音频处理正在停止，请稍后再点重启更新。" : "音频仍在处理中。请点「停止」，再重启更新。","重启更新");return;
            }
            if(installingCable){MessageBox.Show(this,"VB-CABLE 正在安装，请等待安装完成。","重启更新");return;}
            if(dirty){
                var answer=MessageBox.Show(this,
                    "效果链有未保存的修改。是否先保存？\n\n是：保存后更新\n否：放弃修改并更新\n取消：返回工作台",
                    "重启更新",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
                if(answer==DialogResult.Cancel)return;
                if(answer==DialogResult.Yes){
                    SavePreset(loaded!=ChainPreset.Factory);
                    if(dirty)return;
                }
            }
            try{
                if(Updates.StartInstalled(false)){
                    // The user resolved any unsaved edits above and the new process started.
                    dirty=false;Close();return;
                }
                pendingUpdate=false;
            }            catch(Exception ex){MessageBox.Show(this,ex.Message,"启动新版失败");return;}
        }
        checking=true;update.Enabled=false;update.Text="正在检查…";
        nextCheck=DateTime.UtcNow.AddHours(6);
        try{
            string version=await System.Threading.Tasks.Task.Run((Func<string>)Updates.Check);
            if(IsDisposed)return;
            pendingUpdate=version!=null;
            if(pendingUpdate){
                status.Text="v"+version+" 已就绪，下次启动自动更新。";
                if(tray.Visible)tray.ShowBalloonTip(4000,"MicBridge 更新",status.Text,ToolTipIcon.Info);
            }else if(manual)MessageBox.Show(this,"当前已是最新正式版 v"+Updates.Current.ToString(3)+"。","MicBridge");
        }catch(Exception ex){
            nextCheck=DateTime.UtcNow.AddMinutes(30);
            if(manual && !IsDisposed)MessageBox.Show(this,ex.Message,"检查更新失败");
        }finally{
            checking=false;
            if(!IsDisposed){update.Enabled=true;update.Text=pendingUpdate ? "重启更新" : "检查更新";}
        }
    }
    void SetupTray(){
        bridgeIcon=Icon.ExtractAssociatedIcon(typeof(PanelForm).Assembly.Location);Icon=bridgeIcon;
        tray.Icon=bridgeIcon;tray.Text="MicBridge · 音频工作台";
        trayMenu.Items.Add("打开控制面板",null,delegate{RestorePanel();});
        trayMenu.Items.Add("检查或应用更新",null,delegate{RestorePanel();CheckUpdates(true);});
        trayMenu.Items.Add("退出 MicBridge",null,delegate{RestorePanel();Close();});
        tray.ContextMenuStrip=trayMenu;
        tray.MouseClick+=delegate(object sender,MouseEventArgs e){
            if(e.Button==MouseButtons.Left)RestorePanel();
        };
        Resize+=delegate{
            if(WindowState==FormWindowState.Minimized){
                tray.Visible=true;
                Hide();
            }else restoreState=WindowState;
        };
    }
    void RestorePanel(){
        var target=restoreState;
        Show();
        WindowState=target;
        Activate();
        tray.Visible=false;
    }
    protected override void Dispose(bool disposing){
        if(disposing){
            latencyTips.Dispose();
            tray.Visible=false;tray.Dispose();trayMenu.Dispose();
            if(bridgeIcon!=null){Icon=null;bridgeIcon.Dispose();bridgeIcon=null;}
        }
        base.Dispose(disposing);
    }
    readonly Label gainText=new Label(),level=new Label(),status=new Label();
    readonly Label latency=new Label();
    readonly FlowLayoutPanel latencyDetails=new FlowLayoutPanel{WrapContents=false};
    readonly ToolTip latencyTips=new ToolTip{AutoPopDelay=15000};
    readonly Label rttMetric=new Label(),rxMetric=new Label(),dropMetric=new Label(),dspMetric=new Label(),outMetric=new Label();
    void AddMetric(Label label,string name,int width,string tip){
        label.AutoSize=false;label.Size=new Size(width,latencyDetails.Height);
        label.TextAlign=ContentAlignment.TopLeft;label.Margin=new Padding(0,0,8,0);
        label.AccessibleName=name;label.Text=name+" —";
        latencyDetails.Controls.Add(label);latencyTips.SetToolTip(label,tip);
    }
    void ClearMetrics(){
        foreach(Label label in latencyDetails.Controls)label.Text=label.AccessibleName+" —";
    }
    readonly Button toggleLatency=new Button();
    bool detailsOpen;
    readonly Panel latencyBar=new Panel{Dock=DockStyle.Bottom,Height=32,BackColor=Color.White};
    readonly Panel viewport=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
    readonly Panel workspace=new Panel();
    readonly Panel header=new Panel(),io=new Panel(),chain=new Panel();
    bool arranging;
    readonly CheckBox voice=new CheckBox();
    readonly CheckBox listen=new CheckBox();

    readonly ComboBox sourceMode=new ComboBox(),outputDevice=new ComboBox();
    const string PhoneName="iPhone · Wi-Fi 直连";
    const string AutoName="自动（iPhone 优先）",SystemDefault="跟随 Windows 默认输入";
    readonly ComboBox fallbackDevice=new ComboBox();
    Label fallbackLabel;
    string wantedFallback="";
    string wantedInput="",wantedOutput="";
    Wave.Device SelectedInput {get{return sourceMode.SelectedItem as Wave.Device;}}
    Wave.Device SelectedOutput {get{return outputDevice.SelectedItem as Wave.Device;}}
    SpectrumPlot plot;
    readonly CheckBox showSpectrum=new CheckBox();
    readonly Rack rack=new Rack();
    readonly ComboBox presets=new ComboBox();
    readonly Button overwrite=new Button();
    readonly Label presetState=new Label();
    string loaded=ChainPreset.Factory;
    bool dirty,loading;
    readonly TrackBar slider=new TrackBar();
    readonly ProgressBar meter=new ProgressBar();
    readonly Button start=new Button(),refresh=new Button(),installCable=new Button();
    bool installingCable;
    async void InstallCable(){
        if(installingCable || cable>=0)return;
        installingCable=true;installCable.Enabled=false;status.Text="正在安装 VB-CABLE，请确认 Windows 管理员权限提示。";
        try{
            int code=await System.Threading.Tasks.Task.Run((Func<int>)CableInstaller.Install);
            if(IsDisposed)return;
            Scan();
            status.Text=cable>=0 ? "VB-CABLE 已就绪。" : "尚未检测到 VB-CABLE（安装程序返回 "+code+"）。请重启 Windows 后刷新设备。";
        }catch(System.ComponentModel.Win32Exception ex){
            if(!IsDisposed)status.Text=ex.NativeErrorCode==1223 ? "已取消驱动安装。" : ex.Message;
        }catch(Exception ex){if(!IsDisposed)status.Text="安装失败："+ex.Message;}
        finally{installingCable=false;if(!IsDisposed)installCable.Enabled=cable<0;}
    }
    RecorderForm recorder;
    Audio audio; Thread worker;
    int cable=-1;
    static void Put(Control parent,Control c,int x,int y,int w,int h){
        c.SetBounds(x,y,w,h);parent.Controls.Add(c);
    }
    static Label Heading(string text){return new Label{Text=text,Font=new Font("Microsoft YaHei UI",13,FontStyle.Bold),AutoEllipsis=true};}
    static void StyleButton(Button b,string text,bool primary){
        b.Text=text;b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=primary ? 0 : 1;
        b.FlatAppearance.BorderColor=Color.FromArgb(184,197,203);
        b.BackColor=primary ? Color.FromArgb(16,99,98) : Color.White;
        b.ForeColor=primary ? Color.White : Color.FromArgb(39,59,67);
    }
    void MarkDirty(){if(!loading){dirty=true;PresetStatus();}}
    void PresetStatus(){
        presetState.Text=loaded+(dirty ? "  ·  有未保存的修改" : "  ·  已加载");
        overwrite.Enabled=loaded!=ChainPreset.Factory && dirty;
    }
    void ListPresets(){
        presets.Items.Clear();presets.Items.Add(ChainPreset.Factory);
        presets.Items.AddRange(ChainPreset.Names());presets.SelectedItem=loaded;
    }
    void SavePreset(bool replace){
        string name=loaded;
        if(!replace){
            using(var dialog=new Form{Text="另存效果链预设",ClientSize=new Size(350,120),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font}){
                var input=new TextBox{MaxLength=48,AccessibleName="预设名称"};
                Put(dialog,new Label{Text="预设名称"},14,10,320,22);Put(dialog,input,14,34,322,28);
                var ok=new Button{Text="保存",DialogResult=DialogResult.OK};var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel};
                Put(dialog,ok,158,78,84,30);Put(dialog,cancel,252,78,84,30);dialog.AcceptButton=ok;dialog.CancelButton=cancel;
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                name=input.Text.Trim();
            }
        }
        try{
            new ChainPreset(rack.Layers(),voice.Checked).Save(name,replace);
            loaded=name;dirty=false;ListPresets();PresetStatus();Remember();
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"预设未保存");}
    }
    void LoadPreset(){
        string name=presets.SelectedItem as string;if(name==null)return;
        if(dirty && MessageBox.Show(this,"加载将替换当前尚未保存的效果链。继续吗？","加载预设",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        try{
            var preset=ChainPreset.Load(name);loading=true;
            rack.Replace(preset.Layers);voice.Checked=preset.Enabled;
            loaded=name;dirty=false;PresetStatus();
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"加载失败");}
        finally{loading=false;UpdateChain();}
        Remember();
    }
    readonly CheckBox autoStart=new CheckBox();
    bool hideOnLaunch,autoRun;
    DateTime retryAt;
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string SettingsKey=@"Software\MicBridge";
    static string StartupCommand {get{return "\""+Updates.Launcher+"\" --autostart";}}
    void Remember(){
        if(!autoStart.Checked || loading)return;
        using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey)){
            key.SetValue("Preset",loaded);
            key.SetValue("InputDevice",wantedInput);
            key.SetValue("FallbackDevice",wantedFallback);
            key.SetValue("OutputDevice",wantedOutput);
            key.SetValue("Gain",slider.Value);
        }
    }
    void ConfigureStartup(){
        try{
            bool enable=!autoStart.Checked;
            using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)){
                if(enable){
                    autoStart.Checked=true;Remember();
                    key.SetValue("MicBridge",StartupCommand);
                }else key.DeleteValue("MicBridge",false);
            }
            autoStart.Checked=enable;
        }catch(Exception ex){
            ReadStartup();MessageBox.Show(this,ex.Message,"无法设置登录自启动");
        }
    }
    void ReadStartup(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
            autoStart.Checked=key!=null && String.Equals(key.GetValue("MicBridge") as string,StartupCommand,StringComparison.OrdinalIgnoreCase);
    }
    void RestoreStartupSettings(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey)){
            if(key==null)return;
            string name=Convert.ToString(key.GetValue("Preset",ChainPreset.Factory));
            var preset=ChainPreset.Load(name);
            loading=true;
            try{
                loaded=name;rack.Replace(preset.Layers);voice.Checked=preset.Enabled;dirty=false;
                presets.SelectedItem=name;PresetStatus();
                wantedInput=Convert.ToString(key.GetValue("InputDevice",Convert.ToInt32(key.GetValue("Input",0))==1 ? PhoneName : ""));
                wantedOutput=Convert.ToString(key.GetValue("OutputDevice",""));
                wantedFallback=Convert.ToString(key.GetValue("FallbackDevice",""));
                Scan();
                slider.Value=Math.Max(slider.Minimum,Math.Min(slider.Maximum,Convert.ToInt32(key.GetValue("Gain",0))));
            }finally{loading=false;}
        }
    }
    protected override void SetVisibleCore(bool value){
        if(hideOnLaunch && value){
            hideOnLaunch=false;
            if(!IsHandleCreated)CreateHandle();
            tray.Visible=true;
            value=false;
        }
        base.SetVisibleCore(value);
    }
    public PanelForm():this(false){}
    public PanelForm(bool atLogin) {
        Text="MicBridge "+Updates.Current.ToString(3)+" · 音频工作台"; Font=new Font("Microsoft YaHei UI",9.5f);
        AutoScaleMode=AutoScaleMode.Dpi;AutoScroll=false;StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(996,539);BackColor=Color.FromArgb(237,242,242);ForeColor=Color.FromArgb(32,53,61);
        Controls.Add(viewport);
        Controls.Add(latencyBar);
        Put(viewport,workspace,0,0,ClientSize.Width,ClientSize.Height-latencyBar.Height);
        header.BackColor=Color.FromArgb(27,52,61);
        Put(workspace,header,0,0,996,66);
        var title=Heading("MicBridge  /  音频工作台");title.ForeColor=Color.White;Put(header,title,20,19,350,35);
        var openRecorder=new Button();StyleButton(openRecorder,"录音机",false);Put(header,openRecorder,535,15,96,35);
        openRecorder.Click+=delegate{
            if(recorder==null || recorder.IsDisposed){recorder=new RecorderForm(()=>audio,()=>audio!=null && audio.Automatic!=null ? audio.Automatic.CurrentName??"等待输入" : SelectedInput==null ? null : SelectedInput.Name);recorder.Icon=bridgeIcon;recorder.Show(this);}
            else {if(recorder.WindowState==FormWindowState.Minimized)recorder.WindowState=FormWindowState.Normal;recorder.Activate();}
        };
        autoStart.Text="登录时自动启动";autoStart.ForeColor=Color.White;
        autoStart.AutoCheck=false;Put(header,autoStart,650,17,170,31);
        autoStart.Click+=delegate{ConfigureStartup();};
        StyleButton(start,"开始处理",true);Put(header,start,832,13,142,39);
        io.BackColor=Color.White;Put(workspace,io,16,82,314,382);
        Put(io,Heading("设备与输出"),16,15,170,30);
        StyleButton(update,"检查更新",false);Put(io,update,199,14,90,30);update.Click+=delegate{CheckUpdates(true);};
        AddDevicePicker(io,sourceMode,"输入",51);
        AddDevicePicker(io,outputDevice,"输出",85);
        fallbackLabel=AddDevicePicker(io,fallbackDevice,"备选",119);
        StyleButton(refresh,"刷新设备",false);Put(io,refresh,16,126,102,29);
        StyleButton(installCable,"安装 VB-CABLE",false);Put(io,installCable,125,126,164,29);
        installCable.Click+=delegate{InstallCable();};
        listen.Text="侦听此设备（CABLE Output）";listen.AutoCheck=false;Put(io,listen,16,166,291,32);
        listen.Click+=delegate {
            try {listen.Checked=CableListen.Access(!CableListen.Access(null));}
            catch(Exception ex){status.Text="系统侦听设置失败："+ex.Message;ReadListen();}
        };
        Activated+=delegate{ReadListen();};
        Put(io,gainText,16,218,280,26);gainText.Font=new Font(Font,FontStyle.Bold);
        Put(io,slider,12,248,285,46);slider.Minimum=-24;slider.Maximum=30;slider.TickFrequency=6;
        slider.ValueChanged+=delegate { UpdateGain();Remember(); }; UpdateGain();
        Put(io,level,16,310,292,28);Put(io,meter,16,344,282,13);meter.Maximum=60;
        chain.BackColor=Color.White;Put(workspace,chain,344,82,634,382);
        Put(chain,Heading("效果链"),16,15,180,31);voice.Text="启用效果链";voice.Checked=true;Put(chain,voice,474,16,144,26);
        presets.DropDownStyle=ComboBoxStyle.DropDownList;presets.AccessibleName="效果链预设";Put(chain,presets,16,56,209,30);
        var load=new Button();StyleButton(load,"加载",false);Put(chain,load,233,54,72,30);load.Click+=delegate{LoadPreset();};
        var save=new Button();StyleButton(save,"另存为…",false);Put(chain,save,314,54,95,30);save.Click+=delegate{SavePreset(false);};
        StyleButton(overwrite,"覆盖当前预设",false);Put(chain,overwrite,418,54,144,30);overwrite.Click+=delegate{SavePreset(true);};
        Put(chain,presetState,16,93,600,25);presetState.ForeColor=Color.FromArgb(60,102,102);
        Put(chain,rack,16,130,610,241);
        rack.Changed+=delegate{if(!loading)UpdateChain();MarkDirty();};
        voice.CheckedChanged+=delegate{if(!loading)UpdateChain();MarkDirty();};
        showSpectrum.Text="显示实时频谱";
        Put(workspace,showSpectrum,16,475,144,28);
        showSpectrum.CheckedChanged+=delegate{SetSpectrumVisible();};
        Put(workspace,status,165,478,813,25);
        latency.Text="综合延迟估算  —";
        Put(latencyBar,latency,16,7,156,24);
        latencyTips.SetToolTip(latency,"综合估算包含接收缓冲、处理、输出排队及半个网络往返时间。缺少网络测量时只显示本机估算。采集、驱动与耳机出声耗时未计入。");
        StyleButton(toggleLatency,"▸",false);Put(latencyBar,toggleLatency,174,4,26,24);
        toggleLatency.AccessibleName="展开延迟详情";
        latencyTips.SetToolTip(toggleLatency,toggleLatency.AccessibleName);
        Put(latencyBar,latencyDetails,209,7,769,24);latencyDetails.Visible=false;
        AddMetric(rttMetric,"RTT",88,"电脑到 iPhone 的 ping 往返时间；综合估算取其一半。");
        AddMetric(rxMetric,"BUF",94,"接收缓冲：已到达电脑、尚待处理的音频时长。");
        AddMetric(dropMetric,"DROP",190,"最近 10 秒接收缓冲溢出时跳过的帧数和音频时长。每帧 20 ms。");
        AddMetric(dspMetric,"DSP",115,"最近一个界面刷新周期内，处理一帧音频的峰值耗时。");
        AddMetric(outMetric,"OUT",95,"输出排队：当前音频帧前面已交给 Windows 播放的音频时长估算。");
        var topRight=AnchorStyles.Top|AnchorStyles.Right;
        var stretch=AnchorStyles.Left|topRight;
        header.Anchor=stretch;
        openRecorder.Anchor=autoStart.Anchor=start.Anchor=voice.Anchor=topRight;
        chain.Anchor=status.Anchor=latencyDetails.Anchor=stretch;
        rack.Anchor=stretch|AnchorStyles.Bottom;
        level.Anchor=meter.Anchor=AnchorStyles.Left|AnchorStyles.Bottom;
        MinimumSize=SizeFromClientSize(new Size(996,539));
        ClientSizeChanged+=delegate{LayoutDiagnostics();};
        toggleLatency.Click+=delegate{
            detailsOpen=!detailsOpen;
            toggleLatency.Text=detailsOpen ? "◂" : "▸";
            toggleLatency.AccessibleName=detailsOpen ? "收起延迟详情" : "展开延迟详情";
            latencyTips.SetToolTip(toggleLatency,toggleLatency.AccessibleName);
            latencyDetails.Visible=detailsOpen;
        };
        try{ListPresets();}catch(Exception ex){MessageBox.Show(this,ex.Message,"读取预设列表失败");}
        PresetStatus();        refresh.Click+=delegate { Scan(); };
        start.Click+=delegate {
            if(worker!=null) { autoRun=false;audio.Stop=true; start.Enabled=false; return; }
            BeginProcessing();
        };
        var timer=new System.Windows.Forms.Timer { Interval=80 };
        int listenTicks=0;
        timer.Tick+=delegate {
            if(showRequested!=null && showRequested.WaitOne(0))RestorePanel();
            if(!pendingUpdate && !checking && DateTime.UtcNow>=nextCheck)CheckUpdates(false);
            if(++listenTicks>=25){listenTicks=0;ReadListen();}
            if(worker==null){
                if(autoRun && DateTime.UtcNow>=retryAt){
                    retryAt=DateTime.UtcNow.AddSeconds(5);BeginProcessing();
                    tray.Text=worker==null ? "MicBridge · 等待音频设备" : "MicBridge · 处理中";
                }
                return;
            }
            var phone=audio.Phone;
            var automatic=audio.Automatic;
            if(automatic!=null){
                string current=automatic.CurrentName;
                status.Text=current==null ? "等待输入 · 备选设备不可用，正在监听 iPhone" : "当前输入："+current+(automatic.UsingPhone ? " · Wi-Fi" : " · 等待 iPhone");
                if(!automatic.UsingPhone)phone=null;
            }else if(phone!=null)status.Text=(phone.Peer==null ? "等待 iPhone" : "iPhone 已连接")+" · TCP "+PhoneInput.Port;
            int dsp=Interlocked.Exchange(ref audio.ProcessPeakUs,0);
            audio.RefreshRtt();
            int buffered=0,drops=0;
            bool connected=phone!=null && phone.Peer!=null;
            if(connected)phone.Snapshot(out buffered,out drops);
            bool hasFrame=audio.LastFrameTick!=0 && unchecked((uint)(Environment.TickCount-audio.LastFrameTick))<500 && (phone==null || phone.Peer!=null) && (automatic==null || automatic.CurrentName!=null);
            double subtotal=buffered+dsp/1000.0+audio.OutputQueueMs;
            bool localOnly=phone!=null && !audio.RttMs.HasValue;
            double estimate=subtotal+(phone!=null ? audio.RttMs.GetValueOrDefault()/2.0 : 0);
            latency.Text=!hasFrame ? "综合延迟估算  —" : (localOnly ? "本机延迟估算  ≈ " : "综合延迟估算  ≈ ")+estimate.ToString("0")+" ms";
            if(detailsOpen){
                rttMetric.Text="RTT "+(connected ? audio.Rtt : "—");
                rxMetric.Text="BUF "+(connected ? buffered+" ms" : "—");
                dropMetric.Text="DROP "+(connected ? drops+" fr / "+(drops*20)+" ms" : "—");
                dspMetric.Text="DSP "+(hasFrame ? (dsp/1000.0).ToString("0.00")+" ms" : "—");
                outMetric.Text="OUT "+(hasFrame ? audio.OutputQueueMs+" ms" : "—");
            }
            if(Visible && audio.Spectrum!=null)plot.RefreshAudio(audio.Spectrum);
            int peak=System.Threading.Interlocked.Exchange(ref audio.Peak,0);
            int reduction=System.Threading.Interlocked.Exchange(ref audio.Reduction,0);
            double db=20*Math.Log10(Math.Max(1,peak)/32768.0);
            meter.Value=Math.Max(0,Math.Min(60,60+(int)Math.Round(db)));
            level.Text="输出峰值  "+(peak==0 ? "−∞" : db.ToString("0.0"))+" dBFS     限幅衰减  "+reduction+" dB";
            if(!worker.IsAlive) { worker=null; string error=audio.Error; audio=null; latency.Text="综合延迟估算  —"; ClearMetrics(); Scan(); if(error!=null) status.Text=error; }
        };
        FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if(recorder!=null && recorder.SavingCopy){
                e.Cancel=true;MessageBox.Show(this,"正在保存录音副本，请稍后退出。","录音机");return;
            }
            if(e.CloseReason==CloseReason.UserClosing){
                bool running=worker!=null && worker.IsAlive;
                bool recording=recorder!=null && recorder.Recording;
                if(running || recording || dirty){
                    string warning=(running ? "退出将停止当前的音频处理。\n" : "")
                        +(recording ? "当前录音将停止并保存。\n" : "")
                        +(dirty ? "效果链尚未保存的修改将丢失。\n" : "");
                    if(MessageBox.Show(this,warning+"\n确定退出 MicBridge 吗？","退出 MicBridge",
                        MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK){
                        e.Cancel=true;return;
                    }
                }
            }
            if(recorder!=null && !recorder.IsDisposed)recorder.Close();
            timer.Stop(); if(audio!=null) { audio.Stop=true; worker.Join(1500); } };
        SetupTray();
        Scan();
        ReadStartup();
        if(autoStart.Checked || atLogin){
            try{RestoreStartupSettings();autoRun=atLogin;hideOnLaunch=atLogin;}
            catch(Exception ex){status.Text="无法恢复上次预设："+ex.Message+"。请选择预设后开始处理。";}
        }
        timer.Start();
    }
    protected override void OnLoad(EventArgs e){
        base.OnLoad(e);
        LayoutDiagnostics();
    }
    void BeginProcessing(){
        if(installingCable)return;
        Scan();
        if(!start.Enabled)return;
        int mic=SelectedInput.Id,outputId=SelectedOutput.Id;
        string fallbackKey=SelectedInput.Name==AutoName ? wantedFallback : null;
        bool wifi=SelectedInput.Name==PhoneName || fallbackKey!=null;
        fallbackDevice.Enabled=false;
        sourceMode.Enabled=false;outputDevice.Enabled=false;installCable.Enabled=false;
        audio=new Audio { GainDb=slider.Value, Chain=CurrentChain(), Spectrum=showSpectrum.Checked ? new SpectrumBuffer() : null };
        worker=new Thread(()=>audio.Run(mic,outputId,wifi,fallbackKey)); worker.IsBackground=true; worker.Start();
        refresh.Enabled=false; start.Text="停止";
        status.Text=SelectedOutput.IsCable ? "处理中 · 在通话软件中选择 CABLE Output" : "处理中 · 输出到 "+SelectedOutput.Name;
    }
    void SetSpectrumVisible(){
        bool visible=showSpectrum.Checked;
        if(visible && plot==null){
            plot=new SpectrumPlot();
            Put(workspace,plot,showSpectrum.Left,showSpectrum.Bottom+5,status.Right-showSpectrum.Left,178);
            plot.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
        }
        if(audio!=null)audio.Spectrum=visible ? new SpectrumBuffer() : null;
        if(plot!=null){
            plot.ClearPlot();
            plot.Visible=visible;
        }
        int spectrumHeight=(int)Math.Round(183*header.Height/66.0);
        if(WindowState==FormWindowState.Normal){
            if(visible){
                var area=Screen.FromControl(this).WorkingArea;
                spectrumGrowth=Math.Max(0,Math.Min(spectrumHeight,area.Height-Height));
                if(spectrumGrowth>0){
                    int top=Math.Max(area.Top,Math.Min(Top,area.Bottom-Height-spectrumGrowth));
                    SetBounds(Left,top,Width,Height+spectrumGrowth);
                }
            }else{
                Height=Math.Max(MinimumSize.Height,Height-spectrumGrowth);
            }
        }else if(visible)spectrumGrowth=spectrumHeight;
        LayoutDiagnostics();
    }
    int spectrumGrowth;
    void LayoutDiagnostics(){
        if(arranging || WindowState==FormWindowState.Minimized)return;
        arranging=true;
        try{
            double scale=header.Height/66.0;
            Func<int,int> px=v=>(int)Math.Round(v*scale);
            bool spectrum=plot!=null && showSpectrum.Checked;
            int needed=px(539+(spectrum ? 183 : 0));
            int cardExtra=Math.Max(0,ClientSize.Height-px(539)-(spectrum ? spectrumGrowth : 0));
            if(WindowState==FormWindowState.Maximized && spectrum)
                cardExtra=Math.Max(0,ClientSize.Height-needed)/3;
            // Anchor children to a bounded workspace. The scrollable viewport contains
            // only this top-left-aligned panel, never right-anchored children.
            int height=Math.Max(ClientSize.Height,needed+cardExtra);
            int width=ClientSize.Width-(height>ClientSize.Height ? SystemInformation.VerticalScrollBarWidth : 0);
            workspace.Size=new Size(Math.Max(1,width),height-latencyBar.Height);
            chain.Height=io.Height=px(382)+cardExtra;
            showSpectrum.Top=io.Bottom+px(11);
            status.Top=showSpectrum.Top+px(3);
            if(spectrum){
                plot.Top=showSpectrum.Bottom+px(5);
                plot.Height=Math.Max(px(178),workspace.Height-plot.Top-px(4));
            }
        }finally{arranging=false;}
    }
    Effect[] CurrentChain(){return voice.Checked ? rack.Active() : new Effect[0];}
    void UpdateChain(){if(audio!=null) audio.Chain=CurrentChain();}
    void ReadListen(){
        try {listen.Checked=CableListen.Access(null);listen.Enabled=true;}
        catch {listen.Checked=false;listen.Enabled=false;}
    }
    void UpdateGain() { gainText.Text="主输出增益   "+slider.Value.ToString("+0;-0;0")+" dB"; if(audio!=null) audio.GainDb=slider.Value; }
    void Scan() {
        if(plot!=null)plot.ClearPlot();
        ReadListen();
        var inputs=Wave.Devices(true);
        var outputs=Wave.Devices(false);
        var wo=inputs.Find(d=>d.Name.IndexOf("WO Mic",StringComparison.OrdinalIgnoreCase)>=0);
        var vb=outputs.Find(d=>d.IsCable);
        cable=vb==null ? -1 : vb.Id;
        var backups=inputs.FindAll(FallbackMicrophone.Eligible);
        var systemDefault=new Wave.Device{Id=-1,Name=SystemDefault};
        backups.Insert(0,systemDefault);
        if(wantedFallback!="" && !backups.Exists(d=>d.Key==wantedFallback))
            backups.Add(new Wave.Device{Id=-3,Name=wantedFallback});
        FillPicker(fallbackDevice,backups,wantedFallback,systemDefault);
        fallbackDevice.Enabled=true;
        inputs.Add(new Wave.Device{Id=-3,Name=AutoName});
        inputs.Add(new Wave.Device{Id=-2,Name=PhoneName});
        FillPicker(sourceMode,inputs,wantedInput,wo);
        FillPicker(outputDevice,outputs,wantedOutput,vb);
        installCable.Enabled=cable<0 && !installingCable;
        installCable.Text=cable>=0 ? "VB-CABLE 已就绪" : "安装 VB-CABLE";
        sourceMode.Enabled=true;outputDevice.Enabled=true;
        start.Text="开始处理";refresh.Enabled=true;
        UpdateRoute();
        level.Text="输出峰值  −∞ dBFS     限幅上限  −1 dBFS"; meter.Value=0;
    }
    Label AddDevicePicker(Control panel,ComboBox picker,string label,int y){
        var caption=new Label{Text=label,TextAlign=ContentAlignment.MiddleLeft};
        Put(panel,caption,16,y,41,26);
        picker.DropDownStyle=ComboBoxStyle.DropDownList;
        picker.AccessibleName=label+"设备";picker.DropDownWidth=350;
        Put(panel,picker,59,y,230,28);
        picker.SelectionChangeCommitted+=delegate{
            var device=(Wave.Device)picker.SelectedItem;
            if(picker==sourceMode)wantedInput=device.Key;
            else if(picker==fallbackDevice)wantedFallback=device.Id==-1 ? "" : device.Key;
            else wantedOutput=device.Key;
            UpdateRoute();Remember();
        };
        return caption;
    }
    static void FillPicker(ComboBox picker,List<Wave.Device> devices,string wanted,Wave.Device preferred){
        picker.BeginUpdate();
        try{
            picker.Items.Clear();
            picker.Items.AddRange(devices.ToArray());
            picker.SelectedItem=wanted.Length==0 ? preferred : devices.Find(d=>d.Key==wanted);
        }finally{picker.EndUpdate();}
    }
    void UpdateRoute(){
        bool automatic=SelectedInput!=null && SelectedInput.Name==AutoName;
        fallbackLabel.Visible=fallbackDevice.Visible=automatic;
        double scale=header.Height/66.0;
        refresh.Top=installCable.Top=(int)Math.Round((automatic ? 151 : 126)*scale);
        listen.Top=(int)Math.Round((automatic ? 182 : 166)*scale);
        start.Enabled=SelectedInput!=null && SelectedOutput!=null;
        if(SelectedInput==null)status.Text="请选择输入设备，或连接设备后刷新。";
        else if(SelectedOutput==null)status.Text="请选择输出设备，或安装 VB-CABLE 后刷新。";
        else if(automatic || SelectedInput.Name==PhoneName)status.Text="电脑 IPv4  "+PhoneInput.Addresses()+" · 开始处理后在 iPhone 上连接。";
        else if(SelectedInput.Name.IndexOf("WO Mic",StringComparison.OrdinalIgnoreCase)>=0)status.Text="请先用 WO Mic 客户端连接 iPhone。";
        else status.Text="设备已就绪。";
    }
    [STAThread] public static int Main(string[] args) {
        if(args.Length>0 && args[0]=="--check") {
            if(!VoiceEffectChecks.Pass())return 5;
            var a=new Audio { GainDb=12 }; short[] x=new short[4800];
            for(int i=0;i<x.Length;i++) x[i]=(short)(i%2==0 ? 30000 : -30000);
            a.Process(x,x.Length);
            foreach(short v in x) if(Math.Abs((int)v)>29204) return 1;
            if(a.Reduction<10 || a.Peak!=29204) return 2;
            for(int i=0;i<x.Length;i++) x[i]=1000;
            for(int j=0;j<2;j++) { for(int i=0;i<x.Length;i++) x[i]=1000; a.Process(x,x.Length); }
            if(x[x.Length-1]<3600 || x[x.Length-1]>3990) return 3;
            foreach(int amplitude in new int[] { 20, 2000, 24000 }) {
                var voiceTest=new Audio { Chain=Effect.Preset() };
                for(int block=0;block<10;block++) {
                    for(int i=0;i<x.Length;i++) x[i]=(short)(amplitude*Math.Sin(2*Math.PI*i/48));
                    voiceTest.Process(x,x.Length);
                }
                int measured=0;
                foreach(short v in x) measured=Math.Max(measured,Math.Abs((int)v));
                Console.WriteLine("1 kHz: {0} -> {1}",amplitude,measured);
                if(amplitude==20 && measured>5 || amplitude==2000 && Math.Abs(measured-2000)>100 ||
                   amplitude==24000 && (measured>17000 || measured<12500)) return 4;
            }
            foreach(var d in Wave.Devices(true))Console.WriteLine("输入  "+d.Name);
            foreach(var d in Wave.Devices(false))Console.WriteLine("输出  "+d.Name);
            return 0;
        }
        bool login=Array.IndexOf(args,"--autostart")>=0;
        if(Updates.InUpdateDirectory){
            try{Updates.PromoteAndLaunch(login);return 0;}
            catch(Exception e){MessageBox.Show("无法更新原安装目录。请关闭其他 MicBridge 实例，确认目录可写后重新启动。\n"+e.Message,"MicBridge 更新失败");return 1;}
        }
        // Scope the workbench to this user and Windows session, across installation paths.
        string instance=@"Local\MicBridge.Workbench."+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        using(var show=new EventWaitHandle(false,EventResetMode.AutoReset,instance+".Show"))
        using(var mutex=new Mutex(false,instance)){
            bool owner;
            try{owner=mutex.WaitOne(0);}catch(AbandonedMutexException){owner=true;}
            if(!owner){
                if(!login)show.Set();
                return 0;
            }
            try{
                try{
                    if(Updates.StartInstalled(login))return 0;
                    Updates.CleanInstalledPackages();
                }catch(Exception e){Debug.WriteLine(e.Message);}
                Application.EnableVisualStyles();
                var panel=new PanelForm(login);
                panel.showRequested=show;
                Application.Run(panel);
                return 0;
            }finally{mutex.ReleaseMutex();}
        }
    }
}
