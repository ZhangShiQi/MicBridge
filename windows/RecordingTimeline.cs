using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

sealed class RecordingTimeline : Control {
    public short[] Peaks=new short[0];
    public double StartSeconds,EndSeconds,PositionSeconds;
    public bool Live;
    public event Action<double> Seek;
    public RecordingTimeline(){
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Color.FromArgb(38,40,43);
        TabStop=true;SetStyle(ControlStyles.Selectable|ControlStyles.StandardDoubleClick,true);
        AccessibleName="录音波形与时间轴";
    }
    double zoomSpan,liveHead;
    long lastPaintTick;
    int pressX;
    double pressStart;
    bool pressed,dragged;
    short[] cached;
    readonly System.Collections.Generic.List<short[]> levels=new System.Collections.Generic.List<short[]>();
    double Span {get{return Live ? 12 : zoomSpan>0 ? zoomSpan : Math.Max(0.001,EndSeconds);}}
    double Fraction(int x){return Math.Max(0,Math.Min(1,(x-22.0)/Math.Max(1,Width-44)));}
    double ClampStart(double value){return Math.Max(0,Math.Min(Math.Max(0,EndSeconds-Span),value));}
    public void ResetView(){
        StartSeconds=zoomSpan=liveHead=0;lastPaintTick=0;cached=null;levels.Clear();
        pressed=dragged=false;Capture=false;Invalidate();
    }
    public void AdvanceLive(double captured){
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        double dt=lastPaintTick==0 ? 0.016 : (now-lastPaintTick)/(double)System.Diagnostics.Stopwatch.Frequency;
        lastPaintTick=now;EndSeconds=captured;
        // A small visual lead-in absorbs batched callbacks. Never draw beyond recorded samples.
        double target=Math.Max(0,captured-0.04);
        if(target-liveHead>0.5)liveHead=target;
        else liveHead=Math.Min(captured,liveHead+Math.Max(0,Math.Min(1.5,1+(target-liveHead)*6))*dt);
        PositionSeconds=liveHead;StartSeconds=Math.Max(0,liveHead-12);Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e){
        base.OnMouseWheel(e);
        if(Live || EndSeconds<=0 || e.Delta==0)return;
        double f=Fraction(e.X),anchor=StartSeconds+Span*f;
        double minimum=Math.Min(EndSeconds,Math.Max(0.25,EndSeconds/Math.Max(1,Peaks.Length)*32));
        zoomSpan=Math.Max(minimum,Math.Min(EndSeconds,Span*Math.Pow(1.4,-e.Delta/120.0)));
        StartSeconds=ClampStart(anchor-f*zoomSpan);Invalidate();
        var handled=e as HandledMouseEventArgs;if(handled!=null)handled.Handled=true;
    }
    protected override void OnMouseEnter(EventArgs e){
        base.OnMouseEnter(e);
        if(!Live && EndSeconds>0 && CanFocus)Focus();
    }
    public void PlaybackPosition(double seconds){
        if(zoomSpan>0 && PositionSeconds>=StartSeconds && PositionSeconds<=StartSeconds+Span && seconds>StartSeconds+Span)
            StartSeconds=ClampStart(seconds-Span*0.1);
        PositionSeconds=seconds;
    }
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);
        if(Live || EndSeconds<=0 || e.Button!=MouseButtons.Left)return;
        Focus();
        if(e.Clicks==2){ResetView();return;}
        pressed=true;dragged=false;pressX=e.X;pressStart=StartSeconds;Capture=true;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);
        if(!pressed || Live)return;
        if(Math.Abs(e.X-pressX)>=SystemInformation.DragSize.Width/2)dragged=true;
        if(dragged){
            StartSeconds=ClampStart(pressStart+(pressX-e.X)*Span/Math.Max(1,Width-44));
            Invalidate();
        }
    }
    protected override void OnMouseUp(MouseEventArgs e){
        base.OnMouseUp(e);
        if(!pressed || e.Button!=MouseButtons.Left)return;
        bool click=!dragged;pressed=false;Capture=false;
        if(click && Seek!=null)Seek(StartSeconds+Fraction(e.X)*Span);
    }
    protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture)pressed=false;}
    internal static string Time(double seconds){
        var t=TimeSpan.FromSeconds(Math.Max(0,seconds));
        return ((int)t.TotalMinutes).ToString("00")+":"+t.Seconds.ToString("00")+"."+t.Milliseconds.ToString("000").Substring(0,2);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int left=22,w=Math.Max(1,Width-left*2),mid=(Height+34)/2;
        double span=Span;
        double ideal=span/Math.Max(2,w/105);
        double unit=Math.Pow(10,Math.Floor(Math.Log10(ideal)));
        double step=ideal<=unit ? unit : ideal<=2*unit ? 2*unit : ideal<=5*unit ? 5*unit : 10*unit;
        using(var line=new Pen(Color.FromArgb(75,79,83)))
        using(var ink=new SolidBrush(Color.Silver))
        using(var fill=new SolidBrush(Live ? Color.FromArgb(240,128,141) : Color.FromArgb(167,188,191))){
            for(double t=Math.Ceiling(StartSeconds/step)*step;t<=StartSeconds+span+step*0.00001;t+=step){
                float x=left+(float)((t-StartSeconds)/span*w);
                string label=Time(t);
                float tx=Math.Max(3,Math.Min(Width-g.MeasureString(label,Font).Width-3,x-19));
                g.DrawString(label,Font,ink,tx,6);g.DrawLine(line,x,29,x,35);
            }
            g.DrawLine(line,left,mid,left+w,mid);
            int n=Peaks.Length;
            if(n>0 && EndSeconds>0){
                double bin=Live ? 0.02 : EndSeconds/n;
                int group=1;
                while(group*bin*w/span<2 && group<n)group*=2;
                long origin=Live ? (long)Math.Round(EndSeconds/0.02)-n : 0;
                long first=Math.Max(origin,(long)Math.Floor(StartSeconds/bin));
                first-=first%group;
                long end=Math.Min(origin+n,(long)Math.Ceiling((StartSeconds+span)/bin));
                short[] values=Peaks;
                if(!Live){
                    if(cached!=Peaks){cached=Peaks;levels.Clear();levels.Add(Peaks);}
                    for(int scale=1,level=1;scale<group;scale*=2,level++){
                        if(levels.Count==level){
                            var next=new short[(values.Length+1)/2];
                            for(int i=0;i<next.Length;i++)next[i]=Math.Max(values[i*2],values[Math.Min(values.Length-1,i*2+1)]);
                            levels.Add(next);
                        }
                        values=levels[level];
                    }
                }
                // Join the peak envelope into a solid area. Narrow moving gaps between
                // separate strokes produce a periodic brightness beat on a pixel grid.
                var outline=new PointF[2*(int)((end-first+group-1)/group)+2];
                int points=0;
                for(long i=first;i<end;i+=group){
                    double time=(i+group*0.5)*bin;
                    if(time<StartSeconds || time>StartSeconds+span || (Live && time>liveHead))continue;
                    int peak=0;
                    if(Live){
                        for(long j=Math.Max(i,origin);j<Math.Min(i+group,origin+n);j++)peak=Math.Max(peak,(int)values[j-origin]);
                    }else peak=values[i/group];
                    float h=Math.Max(1,(Height-76)*0.46f*peak/32767);
                    float x=left+(float)((time-StartSeconds)*w/span);
                    outline[points++]=new PointF(x,mid-h);
                }
                if(points>0){
                    if(points==1){outline[1]=new PointF(outline[0].X+1,outline[0].Y);points++;}
                    for(int j=0;j<points;j++){
                        var upper=outline[points-1-j];outline[points+j]=new PointF(upper.X,2*mid-upper.Y);
                    }
                    if(outline.Length!=2*points)Array.Resize(ref outline,2*points);
                    g.FillPolygon(fill,outline);
                }
            }
            if(PositionSeconds<StartSeconds || PositionSeconds>StartSeconds+span)return;
            int cursor=left+(int)Math.Round(w*(PositionSeconds-StartSeconds)/span);
            using(var pen=new Pen(Color.WhiteSmoke,2))g.DrawLine(pen,cursor,43,cursor,Height-16);
            g.FillPolygon(Brushes.WhiteSmoke,new[]{new Point(cursor-4,36),new Point(cursor+4,36),new Point(cursor+4,41),new Point(cursor,46),new Point(cursor-4,41)});
        }
    }
    // Read the fixed PCM format emitted by WaveRecording. Work stays off the UI thread.
    internal static short[] ReadPeaks(string path,CancellationToken token,out double duration){
        using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))){
            var stream=reader.BaseStream;
            if(stream.Length<44 || reader.ReadUInt32()!=0x46464952)throw new InvalidDataException("无法读取 WAV 文件");
            stream.Position=20;
            if(reader.ReadUInt16()!=1 || reader.ReadUInt16()!=1 || reader.ReadInt32()!=48000)throw new InvalidDataException("仅支持 MicBridge 单声道 PCM 录音");
            stream.Position=34;
            if(reader.ReadUInt16()!=16 || reader.ReadUInt32()!=0x61746164)throw new InvalidDataException("WAV 数据格式不兼容");
            long samples=Math.Min((long)reader.ReadUInt32(),stream.Length-44)/2;
            duration=samples/48000.0;
            var peaks=new short[(int)Math.Min(2000000,(samples+47)/48)];
            var pcm=new byte[65536];long offset=0;
            while(offset<samples){
                token.ThrowIfCancellationRequested();
                int bytes=(int)Math.Min(pcm.Length,(samples-offset)*2);
                int filled=0;while(filled<bytes){int read=stream.Read(pcm,filled,bytes-filled);if(read==0)throw new EndOfStreamException();filled+=read;}
                for(int i=0;i<bytes;i+=2){
                    int index=(int)(offset++*peaks.Length/samples);
                    int value=Math.Abs((int)(short)(pcm[i]|pcm[i+1]<<8));
                    if(value>peaks[index])peaks[index]=(short)Math.Min(value,32767);
                }
            }
            return peaks;
        }
    }
}
