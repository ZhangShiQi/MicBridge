using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Owns a fresh DSP chain and a single file. The input thread only copies and enqueues.
sealed class WaveRecording {
    sealed class ChainSettings {
        public readonly Effect[] Layers;
        public readonly int[][] Parameters;
        public ChainSettings(Effect[] layers){
            Layers=layers;Parameters=Array.ConvertAll(layers,e=>(int[])e.Values.Clone());
        }
    }
    struct RecordedBlock {
        public short[] Samples;
        public int Gain;
        public ChainSettings Settings;
    }
    readonly BlockingCollection<RecordedBlock> blocks=new BlockingCollection<RecordedBlock>(500);
    readonly Audio source;
    ChainSettings capturedSettings;
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Effect,Effect> recordingLayers=
        new System.Runtime.CompilerServices.ConditionalWeakTable<Effect,Effect>();
    readonly object gate=new object();
    readonly Audio effects;
    readonly Thread writer;
    readonly string destination;
    public readonly string PartialPath;
    public volatile string Problem;
    public volatile bool Finished;
    public int Peak;
    // One peak per 960 recorded samples, even for partial device buffers.
    readonly short[] history=new short[620];
    int historyEnd,historyCount,peakSamples,partialPeak;
    long historyBlocks;
    public long RecentPeaks(ref short[] copy,long previous){
        lock(history){
            if(previous==historyBlocks)return previous;
            if(copy.Length!=historyCount)copy=new short[historyCount];
            int first=(historyEnd-historyCount+history.Length)%history.Length;
            int part=Math.Min(historyCount,history.Length-first);
            Array.Copy(history,first,copy,0,part);
            Array.Copy(history,0,copy,part,historyCount-part);
            return historyBlocks;
        }
    }
    void UpdateHistory(short[] pcm){
        lock(history){
            foreach(short sample in pcm){
                partialPeak=Math.Max(partialPeak,Math.Abs((int)sample));
                if(++peakSamples!=960)continue;
                history[historyEnd]=(short)Math.Min(32767,partialPeak);
                historyEnd=(historyEnd+1)%history.Length;historyCount=Math.Min(history.Length,historyCount+1);
                historyBlocks++;peakSamples=partialPeak=0;
            }
        }
    }
    long samplesWritten;
    public long Samples {get{return Interlocked.Read(ref samplesWritten);}}
    readonly System.Diagnostics.Stopwatch elapsed=System.Diagnostics.Stopwatch.StartNew();
    internal long ElapsedMilliseconds {get{return elapsed.ElapsedMilliseconds;}}

    public WaveRecording(string path,Audio source){
        destination=path;
        PartialPath=Path.ChangeExtension(path,"partial.wav");
        this.source=source;effects=new Audio();
        var file=new FileStream(PartialPath,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        writer=new Thread(()=>Write(file)){Name="MicBridge WAV",IsBackground=true};
        try{writer.Start();}catch{file.Dispose();throw;}
    }
    public void Capture(Array frame,int bytes){
        if(bytes<=0)return;
        lock(gate){
            if(blocks.IsAddingCompleted)return;
            var owned=new short[bytes/2];
            System.Buffer.BlockCopy(frame,0,owned,0,bytes);
            // The panel publishes a new chain array on every layer/parameter edit.
            var layers=source.Chain;
            if(capturedSettings==null || layers!=capturedSettings.Layers)capturedSettings=new ChainSettings(layers);
            if(!blocks.TryAdd(new RecordedBlock{Samples=owned,Gain=source.GainDb,Settings=capturedSettings}))Stop("磁盘写入积压，已停止录音");
        }
    }
    public void Stop(string reason=null){
        lock(gate){
            if(blocks.IsAddingCompleted)return;
            Problem=reason;blocks.CompleteAdding();
        }
    }
    public void Wait(){writer.Join();}
    static void Header(BinaryWriter w,uint size){
        w.BaseStream.Position=0;
        w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(36u+size);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);
        w.Write((ushort)1);w.Write((ushort)1);w.Write(48000);w.Write(96000);
        w.Write((ushort)2);w.Write((ushort)16);
        w.Write(Encoding.ASCII.GetBytes("data"));w.Write(size);
    }
    void Write(FileStream file){
        try{
            using(var w=new BinaryWriter(file)){
                Header(w,0);
                var bytes=new byte[Buffer.Samples*2];
                try{
                    ChainSettings applied=null;
                    foreach(var block in blocks.GetConsumingEnumerable()){
                        var pcm=block.Samples;
                        effects.GainDb=block.Gain;
                        if(applied!=block.Settings){
                            applied=block.Settings;
                            var chain=new Effect[applied.Layers.Length];
                            for(int i=0;i<chain.Length;i++){
                                chain[i]=recordingLayers.GetValue(applied.Layers[i],layer=>new Effect(layer.Kind));
                                chain[i].Values=applied.Parameters[i];
                            }
                            effects.Chain=chain;
                        }
                        int length=pcm.Length*2;
                        if(Samples*2+length>uint.MaxValue-36)throw new IOException("达到 WAV 文件大小上限");
                        effects.Process(pcm,pcm.Length);
                        Interlocked.Exchange(ref Peak,Interlocked.Exchange(ref effects.Peak,0));
                        System.Buffer.BlockCopy(pcm,0,bytes,0,length);
                        w.Write(bytes,0,length);Interlocked.Add(ref samplesWritten,pcm.Length);
                        UpdateHistory(pcm);
                    }
                }finally{Header(w,(uint)(Samples*2));w.Flush();}
            }
            if(Problem==null && Samples==0)Problem="没有收到完整的音频帧";
            if(Problem==null)File.Move(PartialPath,destination);
        }catch(Exception e){
            Stop(e.Message);Problem=e.Message;
        }finally{Finished=true;}
    }
}
sealed class TransportButton : Button {
    readonly bool recorder;
    public bool Active;
    public TransportButton(bool record){
        recorder=record;Size=new Size(54,54);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        BackColor=Color.FromArgb(29,30,32);Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        float d=Math.Min(Width,Height)-4,x=(Width-d)/2,y=(Height-d)/2,cx=Width/2f,cy=Height/2f;
        using(var bg=new SolidBrush(!Enabled ? Color.FromArgb(63,64,66) : recorder ? Color.FromArgb(202,57,80) : Color.FromArgb(65,69,73)))
        using(var fg=new SolidBrush(Enabled ? Color.White : Color.DarkGray))
        using(var pen=new Pen(fg,2)){
            g.FillEllipse(bg,x,y,d,d);
            float r=d*0.18f;
            if(recorder && Active)g.FillRectangle(fg,cx-r,cy-r,2*r,2*r);
            else if(recorder){g.DrawEllipse(pen,cx-r,cy-r,r*2,r*2);g.FillEllipse(fg,cx-r+3,cy-r+3,r*2-6,r*2-6);}
            else if(Active){g.FillRectangle(fg,cx-r,cy-r,r*.65f,r*2);g.FillRectangle(fg,cx+r*.35f,cy-r,r*.65f,r*2);}
            else g.FillPolygon(fg,new[]{new PointF(cx-r*.7f,cy-r),new PointF(cx+r,cy),new PointF(cx-r*.7f,cy+r)});
            if(Focused && ShowFocusCues)g.DrawEllipse(pen,x+2,y+2,d-4,d-4);
        }
    }
}
sealed partial class RecorderForm : Form {
    readonly Func<Audio> source;
    readonly Func<string> inputName;
    readonly string folder;
    readonly Color surface=Color.FromArgb(38,40,43),bar=Color.FromArgb(29,30,32);
    readonly Label title=new Label(),clock=new Label(),message=new Label(),input=new Label();
    readonly TransportButton record=new TransportButton(true),play=new TransportButton(false);
    readonly ListBox files=new ListBox();
    readonly RecordingTimeline timeline=new RecordingTimeline();
    readonly ToolTip tips=new ToolTip();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=80};
    readonly string alias="micbridge"+Guid.NewGuid().ToString("N");
    CancellationTokenSource preview;
    bool playerOpen,playing,loaded;
    string selected,notice="";
    long displayedBlocks=-1;
    WaveRecording session;
    internal bool Recording {get{return session!=null;}}
    Audio owner;
    [DllImport("winmm.dll",CharSet=CharSet.Unicode)]
    static extern int mciSendString(string command,StringBuilder result,int size,IntPtr callback);
    [DllImport("winmm.dll",CharSet=CharSet.Unicode)]
    static extern bool mciGetErrorString(int code,StringBuilder text,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetShortPathName(string path,StringBuilder buffer,uint capacity);
    public RecorderForm(Func<Audio> source,Func<string> inputName,string folder=null){
        this.source=source;this.inputName=inputName;
        this.folder=folder??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),"MicBridge");
        Text="录音机";Font=new Font("Microsoft YaHei UI",9.5f);ForeColor=Color.WhiteSmoke;BackColor=surface;
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(916,415);MinimumSize=new Size(700,340);
        var top=new Panel{Dock=DockStyle.Top,Height=56,Padding=new Padding(12,8,18,8)};
        var library=new Button{Text="☰",Dock=DockStyle.Left,Width=40,FlatStyle=FlatStyle.Flat,ForeColor=ForeColor,BackColor=surface,AccessibleName="显示或隐藏录音列表"};
        library.FlatAppearance.BorderSize=0;tips.SetToolTip(library,"我的录音");
        title.Dock=DockStyle.Fill;title.TextAlign=ContentAlignment.MiddleLeft;title.Padding=new Padding(10,0,0,0);
        title.AutoEllipsis=true;title.Font=new Font(Font.FontFamily,14,FontStyle.Bold);
        top.Controls.Add(title);top.Controls.Add(library);SetupFileMenu(top);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=80,BackColor=bar,ColumnCount=5,RowCount=1,Padding=new Padding(15,6,15,6)};
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,62));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,228));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,62));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        input.Dock=clock.Dock=message.Dock=DockStyle.Fill;
        input.TextAlign=ContentAlignment.MiddleLeft;message.TextAlign=ContentAlignment.MiddleRight;
        input.AutoEllipsis=message.AutoEllipsis=true;input.ForeColor=message.ForeColor=Color.Silver;
        clock.TextAlign=ContentAlignment.MiddleCenter;clock.Font=new Font("Consolas",12,FontStyle.Bold);
        record.Anchor=play.Anchor=AnchorStyles.None;
        bottom.Controls.Add(input,0,0);bottom.Controls.Add(record,1,0);bottom.Controls.Add(clock,2,0);
        bottom.Controls.Add(play,3,0);bottom.Controls.Add(message,4,0);
        files.Dock=DockStyle.Left;files.Width=212;files.BackColor=bar;files.ForeColor=ForeColor;
        files.BorderStyle=BorderStyle.None;files.IntegralHeight=false;files.Visible=false;
        tips.SetToolTip(timeline,"滚轮缩放 · 拖动平移 · 单击定位 · 双击查看全段");
        files.AccessibleName="我的录音";timeline.Dock=DockStyle.Fill;
        Controls.Add(timeline);Controls.Add(files);Controls.Add(top);Controls.Add(bottom);
        library.Click+=delegate{files.Visible=!files.Visible;};
        files.SelectedIndexChanged+=delegate{if(!refreshing)SelectFile();};
        files.DoubleClick+=delegate{TogglePlay();};
        record.Click+=delegate{if(session==null)Begin();else{session.Stop();record.Enabled=false;notice="正在保存";}};
        play.Click+=delegate{TogglePlay();};timeline.Seek+=Seek;
        FormClosing+=delegate(object sender,FormClosingEventArgs e){if(copying)e.Cancel=true;};
        FormClosed+=delegate{
            timer.Stop();CancelPreview();ClosePlayer();
            if(session!=null){session.Stop();session.Wait();Detach();}
            timer.Dispose();tips.Dispose();fileMenu.Dispose();
        };
        RefreshFiles();Tick();timer.Tick+=delegate{Tick();};timer.Start();
    }
    void SetButton(TransportButton b,bool active,string name){
        if(b.Active!=active){b.Active=active;b.Invalidate();}
        if(b.AccessibleName!=name){b.AccessibleName=name;tips.SetToolTip(b,name);}
    }
    void CancelPreview(){if(preview!=null){preview.Cancel();preview.Dispose();preview=null;}}
    async void SelectFile(){
        CancelPreview();ClosePlayer();loaded=false;timeline.ResetView();
        selected=files.SelectedItem as string;
        timeline.Peaks=new short[0];timeline.PositionSeconds=timeline.StartSeconds=timeline.EndSeconds=0;
        timeline.Invalidate();
        if(selected==null || session!=null)return;
        var current=new CancellationTokenSource();preview=current;
        var token=current.Token;var path=Path.Combine(folder,selected);
        try{
            double seconds=0;
            var peaks=await Task.Run(()=>RecordingTimeline.ReadPeaks(path,token,out seconds),token);
            if(token.IsCancellationRequested)return;
            timeline.EndSeconds=seconds;timeline.Peaks=peaks;loaded=seconds>0;
            timeline.Invalidate();
        }catch(OperationCanceledException){}catch(Exception e){if(!token.IsCancellationRequested)notice=e.Message;}
    }
    string Command(string command){
        var text=new StringBuilder(256);int code=mciSendString(command,text,text.Capacity,IntPtr.Zero);
        if(code!=0){mciGetErrorString(code,text,text.Capacity);throw new IOException(text.ToString());}
        return text.ToString();
    }
    void ClosePlayer(){
        if(playerOpen)mciSendString("close "+alias,null,0,IntPtr.Zero);
        playerOpen=playing=false;
    }
    void TogglePlay(){
        if(!loaded || session!=null)return;
        try{
            if(playing){Command("pause "+alias);playing=false;return;}
            if(!playerOpen){
                string path=Path.GetFullPath(Path.Combine(folder,selected));
                var shortPath=new StringBuilder(path.Length+1);
                uint length=GetShortPathName(path,shortPath,(uint)shortPath.Capacity);
                if(length>0 && length<shortPath.Capacity)path=shortPath.ToString();
                Command("open \""+path+"\" type waveaudio alias "+alias);
                playerOpen=true;Command("set "+alias+" time format milliseconds");
            }
            if(timeline.PositionSeconds>=timeline.EndSeconds)timeline.PositionSeconds=0;
            Command("play "+alias+" from "+(int)(timeline.PositionSeconds*1000));playing=true;notice="";
        }catch(Exception e){ClosePlayer();notice=e.Message;}
    }
    void Seek(double seconds){
        if(!loaded || session!=null)return;
        timeline.PositionSeconds=seconds;
        if(playing){
            try{
                if(seconds>=timeline.EndSeconds)ClosePlayer();
                else Command("play "+alias+" from "+(int)(seconds*1000));
            }catch(Exception e){ClosePlayer();notice=e.Message;}
        }
        timeline.Invalidate();
    }
    void RefreshFiles(string prefer=null){
        refreshing=true;files.BeginUpdate();
        try{
            files.Items.Clear();
            if(Directory.Exists(folder))foreach(string path in Directory.GetFiles(folder,"*.wav").OrderByDescending(File.GetLastWriteTimeUtc))
                files.Items.Add(Path.GetFileName(path));
            if(files.Items.Count>0)files.SelectedIndex=Math.Max(0,prefer==null ? 0 : files.Items.IndexOf(prefer));
        }catch(Exception e){notice=e.Message;}finally{files.EndUpdate();refreshing=false;}
        SelectFile();
    }
    void Begin(){
        var a=source();if(a==null || !a.CanRecord)return;
        try{
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff")+".wav");
            var next=new WaveRecording(path,a);
            CancelPreview();ClosePlayer();loaded=false;timeline.ResetView();files.Enabled=false;
            session=next;owner=a;a.Recording=session;
            timeline.ResetView();displayedBlocks=-1;timeline.Live=true;timer.Interval=16;notice="录制中";record.Enabled=true;
            if(!a.CanRecord)session.Stop("输入已中断");
            Tick();
        }catch(Exception e){notice=e.Message;}
    }
    void Detach(){
        if(owner!=null)Interlocked.CompareExchange(ref owner.Recording,null,session);
        session=null;owner=null;files.Enabled=true;timeline.Live=false;timer.Interval=80;
    }
    void Tick(){
        if(session!=null && session.Finished){
            notice=session.Problem==null ? "已保存" : "录音未完成："+session.Problem;
            Detach();RefreshFiles();
        }
        if(session!=null){
            var peaks=timeline.Peaks;
            displayedBlocks=session.RecentPeaks(ref peaks,displayedBlocks);timeline.Peaks=peaks;
            timeline.AdvanceLive(displayedBlocks*0.02);
        }else if(playing){
            try{
                timeline.PlaybackPosition(int.Parse(Command("status "+alias+" position"))/1000.0);
                if(Command("status "+alias+" mode")=="stopped"){ClosePlayer();timeline.PositionSeconds=timeline.EndSeconds;}
            }catch(Exception e){ClosePlayer();notice=e.Message;}
            timeline.Invalidate();
        }
        var a=source();
        if(session==null)record.Enabled=!copying && a!=null && a.CanRecord;
        play.Enabled=session==null && loaded;
        SetButton(record,session!=null,session==null?"开始录音":"停止并保存");
        SetButton(play,playing,playing?"暂停":"播放");
        title.Text=session!=null?"正在录音":selected!=null?Path.GetFileNameWithoutExtension(selected):"我的录音";
        clock.Text=RecordingTimeline.Time(timeline.PositionSeconds)+(session!=null?"":" / "+RecordingTimeline.Time(timeline.EndSeconds));
        input.Text=inputName()??"未选择输入";message.Text=notice.Length>0?notice:record.Enabled?"准备就绪":"请先启动音频输入";
        if(tips.GetToolTip(message)!=message.Text)tips.SetToolTip(message,message.Text);
    }
}
