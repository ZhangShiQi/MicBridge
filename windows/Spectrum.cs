using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Capture pairs in a ring. Analysis and drawing run on the UI timer.
sealed class SpectrumBuffer {
    public const int Size=8192;
    readonly short[] before=new short[Size],after=new short[Size];
    int cursor,filled;
    long version;
    public void Append(short[] input,short[] output,int count){
        lock(before){
            for(int i=0;i<count;i++){
                before[cursor]=input[i];after[cursor]=output[i];cursor=(cursor+1)%Size;
            }
            filled=Math.Min(Size,filled+count);version++;
        }
    }
    public bool Copy(double[] input,double[] output,ref long seen){
        lock(before){
            if(filled<Size || seen==version)return false;
            for(int i=0;i<Size;i++){
                int j=(cursor+i)%Size; input[i]=before[j];output[i]=after[j];
            }
            seen=version;return true;
        }
    }
}

sealed class SpectrumPlot : Control {
    const int N=SpectrumBuffer.Size;
    readonly double[] input=new double[N],output=new double[N],imag=new double[N],window=new double[N];
    readonly double[] dry=new double[N/2+1],wet=new double[N/2+1];
    long seen=-1;
    bool ready;
    readonly ComboBox style=new ComboBox();
    static readonly int[] centers={17,35,70,140,281,562,1125,2250,4500,9000,18000};
    readonly double[] bars=new double[centers.Length],peaks=new double[centers.Length],holdUntil=new double[centers.Length];
    readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    double lastFrame;
    bool Classic { get { return style.SelectedIndex==1; } }
    static readonly Color Raw=Color.FromArgb(245,181,94), Processed=Color.FromArgb(91,222,207);
    public SpectrumPlot(){
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Color.FromArgb(23,40,47);
        style.DropDownStyle=ComboBoxStyle.DropDownList;
        style.AccessibleName="频谱显示方式";
        style.Items.AddRange(new string[]{"对比曲线","经典柱状"});
        style.SelectedIndex=0; style.SetBounds(152,4,112,28);
        style.SelectedIndexChanged+=delegate {
            BackColor=Classic ? Color.FromArgb(14,17,20) : Color.FromArgb(23,40,47);
            Invalidate();
        };
        Controls.Add(style);
        AccessibleName="实时频谱：输入和处理后，横轴为频率，纵轴为 dBFS";
        for(int i=0;i<N;i++)window[i]=0.5-0.5*Math.Cos(2*Math.PI*i/N);
    }
    public void ClearPlot(){ready=false;seen=-1;Invalidate();}
    public void RefreshAudio(SpectrumBuffer buffer){
        if(!buffer.Copy(input,output,ref seen))return;
        Transform(input,dry);Transform(output,wet);UpdateBands();ready=true;Invalidate();
    }
    void UpdateBands(){
        double now=clock.Elapsed.TotalSeconds;
        for(int i=0;i<centers.Length;i++){
            int first=(int)Math.Ceiling(centers[i]/Math.Sqrt(2)*N/48000);
            int end=i+1<centers.Length ? (int)Math.Ceiling(centers[i+1]/Math.Sqrt(2)*N/48000) : N/2+1;
            double level=-100;
            for(int k=first;k<end;k++)level=Math.Max(level,wet[k]);
            bars[i]=Math.Min(0,level);
            if(!ready || bars[i]>=peaks[i]){
                peaks[i]=bars[i];holdUntil[i]=now+0.65;
            }else{
                double decaySeconds=Math.Max(0,now-Math.Max(lastFrame,holdUntil[i]));
                peaks[i]=Math.Max(bars[i],peaks[i]-30*decaySeconds);
            }
        }
        lastFrame=now;
    }
    void DrawBands(Graphics g,Rectangle r,Brush label){
        float width=(float)r.Width/centers.Length;
        using(var fill=new SolidBrush(Color.FromArgb(76,140,213)))
        using(var peakPen=new Pen(Color.Salmon))
        using(var peakText=new SolidBrush(Color.Salmon))
        using(var center=new StringFormat{Alignment=StringAlignment.Center}){
            for(int i=0;i<centers.Length;i++){
                float left=r.Left+i*width+2,right=r.Left+(i+1)*width-2,mid=(left+right)/2;
                string hz=centers[i]<1000 ? centers[i].ToString() : (centers[i]/1000.0).ToString("0.#")+"k";
                g.DrawString(hz,Font,label,mid,r.Bottom+2,center);
                if(!ready)continue;
                float top=r.Top+(float)(-bars[i]*r.Height/100);
                g.FillRectangle(fill,left,top,Math.Max(1,right-left),Math.Max(0,r.Bottom-top));
                if(peaks[i]<=-100)continue;
                float y=r.Top+(float)(-peaks[i]*r.Height/100);
                g.DrawLine(peakPen,left,y,right,y);
                g.DrawString(peaks[i].ToString("0"),Font,peakText,mid,Math.Max(r.Top,y-Font.Height),center);
            }
        }
    }    internal void Transform(double[] real,double[] levels){
        Array.Clear(imag,0,N);
        for(int i=0;i<N;i++)real[i]*=window[i];
        for(int i=1,j=0;i<N;i++){
            int bit=N>>1;
            while((j&bit)!=0){j^=bit;bit>>=1;}
            j^=bit;
            if(i<j){double temp=real[i];real[i]=real[j];real[j]=temp;}
        }
        for(int span=2;span<=N;span*=2){
            double theta=-2*Math.PI/span,stepR=Math.Cos(theta),stepI=Math.Sin(theta);
            for(int baseIndex=0;baseIndex<N;baseIndex+=span){
                double wr=1,wi=0;
                for(int j=baseIndex;j<baseIndex+span/2;j++){
                    int k=j+span/2;
                    double r=wr*real[k]-wi*imag[k],v=wr*imag[k]+wi*real[k];
                    real[k]=real[j]-r;imag[k]=imag[j]-v;real[j]+=r;imag[j]+=v;
                    double next=wr*stepR-wi*stepI;wi=wr*stepI+wi*stepR;wr=next;
                }
            }
        }
        for(int i=0;i<levels.Length;i++){
            double amplitude=Math.Sqrt(real[i]*real[i]+imag[i]*imag[i])*4/(N*32768.0);
            levels[i]=20*Math.Log10(Math.Max(0.000001,amplitude));
        }
    }
    static float Position(double hz,Rectangle r){return r.Left+(float)(Math.Log10(hz/20)/3*r.Width);}
    void Trace(Graphics g,Rectangle r,double[] levels,Pen pen){
        // Keep the largest bin in each pixel so narrow treble peaks stay visible.
        PointF[] points=new PointF[r.Width+1];
        for(int x=0;x<=r.Width;x++){
            double bin=20*Math.Pow(1000,(double)x/r.Width)*N/48000;
            double end=20*Math.Pow(1000,(x+1.0)/r.Width)*N/48000;
            int k=(int)bin;double frac=bin-k;
            double peak=levels[k]+frac*(levels[k+1]-levels[k]);
            for(int j=k+1;j<end && j<levels.Length;j++)peak=Math.Max(peak,levels[j]);
            points[x]=new PointF(r.Left+x,r.Top+(float)(Math.Max(0,Math.Min(100,-peak))*r.Height/100));
        }
        g.DrawLines(pen,points);
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        Rectangle r=new Rectangle(48,36,Width-91,Height-63);
        if(r.Width<1 || r.Height<1)return;
        var g=e.Graphics;
        using(var grid=new Pen(Color.FromArgb(58,79,87)))
        using(var label=new SolidBrush(Color.FromArgb(203,219,222)))
        using(var rawPen=new Pen(Raw,1.6f))
        using(var wetPen=new Pen(Processed,1.7f)){
            g.DrawString("实时频谱  ·  dBFS",Font,label,12,8);
            if(Classic){
                g.DrawString("蓝柱  处理后     红线  保持峰值",Font,label,Width-211,7);
            }else{
            g.DrawLine(rawPen,Width-192,17,Width-172,17);g.DrawString("输入",Font,label,Width-167,7);
            g.DrawLine(wetPen,Width-111,17,Width-91,17);g.DrawString("处理后",Font,label,Width-86,7);
            foreach(int hz in new[]{20,50,100,200,500,1000,2000,5000,10000,20000}){
                float x=Position(hz,r);g.DrawLine(grid,x,r.Top,x,r.Bottom);
                string text=hz>=1000 ? (hz/1000)+"k" : hz.ToString();
                if(hz==20000)text+=" Hz";
                g.DrawString(text,Font,label,x-g.MeasureString(text,Font).Width/2,r.Bottom+2);
            }
            }
            for(int db=0;db>=-100;db-=20){
                int y=r.Top-db*r.Height/100;g.DrawLine(grid,r.Left,y,r.Right,y);
                g.DrawString(db.ToString(),Font,label,5,y-Font.Height/2);
            }
            if(Classic)DrawBands(g,r,label);
            else if(ready){
                g.SmoothingMode=SmoothingMode.AntiAlias;
                Trace(g,r,wet,wetPen);rawPen.DashStyle=DashStyle.Dash;Trace(g,r,dry,rawPen);
            }
        }
    }
}

