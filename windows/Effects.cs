using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

enum EffectKind { HighPass, Expander, Compressor, Gain, Limiter, Robot, Pitch, Tone }

sealed class Parameter {
    public readonly string Name;
    public readonly int Min, Max, Initial;
    public Parameter(string name,int min,int max,int initial) {
        Name=name; Min=min; Max=max; Initial=initial;
    }
}

sealed class Effect {
    public static readonly string[] Names={"低切","底噪抑制","压缩","增益","限幅","机器人音","音高变换","音色塑形"};
    public static readonly Parameter[][] Parameters={
        new[]{new Parameter("截止频率 Hz",20,500,80)},
        new[]{new Parameter("阈值 dBFS",-80,-15,-48),new Parameter("最大衰减 dB",0,48,18),new Parameter("开启 ms",1,50,2),new Parameter("关闭 ms",10,1000,120)},
        new[]{new Parameter("阈值 dBFS",-48,0,-12),new Parameter("压缩比（比 1）",1,20,2),new Parameter("启动 ms",1,100,7),new Parameter("释放 ms",10,1000,100)},
        new[]{new Parameter("增益 dB",-36,30,0)},
        new[]{new Parameter("上限 dBFS",-24,0,-3),new Parameter("释放 ms",10,1000,80)},
        new[]{new Parameter("载波频率 Hz",20,240,72),new Parameter("金属感 %",0,100,75)},
        new[]{new Parameter("移调（半音）",-12,12,4),new Parameter("效果混合 %",0,100,100)},
        new[]{new Parameter("厚度 dB",-12,12,3),new Parameter("明亮度 dB",-12,12,0)}
    };
    public readonly EffectKind Kind;
    public volatile int[] Values;
    public bool Enabled=true;
    double low, detector, scale=1;
    double phase,bass,trebleLow;
    readonly PitchShifter shifter;
    public Effect(EffectKind kind) {
        if(kind==EffectKind.Pitch)shifter=new PitchShifter();
        Kind=kind; Values=Array.ConvertAll(Parameters[(int)kind],p=>p.Initial);
    }
    public override string ToString(){return (Enabled ? "" : "〔旁路〕")+Names[(int)Kind];}
    static double Amp(int db){return Math.Pow(10,db/20.0);}
    static double Rate(int ms){return 1-Math.Exp(-1.0/(48*ms));}
    public void Apply(double[] block,int count) {
        int[] p=Values;
        switch(Kind) {
        case EffectKind.HighPass:
            double alpha=1-Math.Exp(-2*Math.PI*p[0]/48000);
            for(int i=0;i<count;i++){low+=alpha*(block[i]-low);block[i]-=low;}
            break;
        case EffectKind.Gain:
            double target=Amp(p[0]);
            for(int i=0;i<count;i++){scale+=0.004*(target-scale);block[i]*=scale;}
            break;
        case EffectKind.Limiter:
            double ceiling=32768*Amp(p[0]), release=Rate(p[1]);
            for(int i=0;i<count;i++){
                scale=Math.Min(scale+(1-scale)*release,ceiling/Math.Max(1,Math.Abs(block[i])));
                block[i]*=scale;
            }
            break;
        case EffectKind.Robot:
            double step=p[0]/48000.0,mix=p[1]/100.0;
            for(int i=0;i<count;i++){
                block[i]*=1-mix+mix*Math.Cos(2*Math.PI*phase);
                phase+=step;if(phase>=1)phase-=1;
            }
            break;
        case EffectKind.Pitch:
            shifter.Apply(block,count,p[0],p[1]);
            break;
        case EffectKind.Tone:
            double bassGain=Amp(p[0])-1,trebleGain=Amp(p[1])-1;
            double bassRate=1-Math.Exp(-2*Math.PI*240/48000),trebleRate=1-Math.Exp(-2*Math.PI*3200/48000);
            for(int i=0;i<count;i++){
                double sample=block[i];
                bass+=bassRate*(sample-bass);
                trebleLow+=trebleRate*(sample-trebleLow);
                block[i]=sample+bassGain*bass+trebleGain*(sample-trebleLow);
            }
            break;
        default:
            bool expand=Kind==EffectKind.Expander;
            double threshold=32768*Amp(p[0]), minimum=expand ? Amp(-p[1]) : 0;
            double exponent=expand ? 0 : 1-1.0/p[1];
            double attack=Rate(p[2]), recovery=Rate(p[3]);
            for(int i=0;i<count;i++){
                detector=Math.Max(Math.Abs(block[i]),detector*0.99972);
                double desired=expand ? Math.Max(minimum,Math.Min(1,detector/threshold)) :
                    detector>threshold ? Math.Pow(threshold/detector,exponent) : 1;
                bool attacking=expand ? desired>scale : desired<scale;
                scale+=(desired-scale)*(attacking ? attack : recovery);
                block[i]*=scale;
            }
            break;
        }
    }
    public static Effect[] Preset(){return new[]{new Effect(EffectKind.HighPass),new Effect(EffectKind.Expander),new Effect(EffectKind.Compressor)};}
}

sealed class Rack : Panel {
    readonly List<Effect> effects=new List<Effect>(Effect.Preset());
    readonly ListBox list=new ListBox();
    readonly ComboBox kind=new ComboBox();
    readonly Panel editor=new Panel();
    readonly Button up=new Button(),down=new Button(),remove=new Button();
    public event Action Changed;
    public Effect[] Active(){return effects.FindAll(e=>e.Enabled).ToArray();}
    public Effect[] Layers(){return effects.ToArray();}
    public void Replace(Effect[] layers){effects.Clear();effects.AddRange(layers);RefreshList(layers.Length==0 ? -1 : 0);}
    void Put(Control c,int x,int y,int w,int h){c.SetBounds(x,y,w,h);Controls.Add(c);}
    void ButtonAt(Button b,string title,int x,int y,int w,Action action){
        b.Text=title; Put(b,x,y,w,30); b.Click+=delegate{action();};
    }
    public Rack(){
        Size=new Size(610,241);
        Put(new Label{Text="处理顺序 ↓"},0,0,295,24);
        Put(list,0,28,300,126); list.SelectedIndexChanged+=delegate{Edit();};
        kind.DropDownStyle=ComboBoxStyle.DropDownList; kind.Items.AddRange(Effect.Names); kind.SelectedIndex=0;
        Put(kind,0,161,125,30);
        ButtonAt(new Button(),"添加",132,159,65,delegate{
            int index=list.SelectedIndex<0 ? effects.Count : list.SelectedIndex+1;
            effects.Insert(index,new Effect((EffectKind)kind.SelectedIndex)); RefreshList(index);
        });
        ButtonAt(up,"上移",0,196,66,delegate{MoveBy(-1);});
        ButtonAt(down,"下移",72,196,66,delegate{MoveBy(1);});
        ButtonAt(remove,"移除",144,196,66,delegate{
            int i=list.SelectedIndex;effects.RemoveAt(i);RefreshList(Math.Min(i,effects.Count-1));
        });
        var parameters=new Label{Text="所选效果参数"};
        Put(parameters,324,0,200,24);
        Put(editor,324,28,285,190); RefreshList(0);
        parameters.Anchor=editor.Anchor=AnchorStyles.Top|AnchorStyles.Right;
        list.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top|AnchorStyles.Bottom;
        foreach(Control control in Controls)
            if(control is Button || control==kind)control.Anchor=AnchorStyles.Left|AnchorStyles.Bottom;
    }
    void MoveBy(int delta){
        int i=list.SelectedIndex,j=i+delta;var layer=effects[i];
        effects.RemoveAt(i);effects.Insert(j,layer);RefreshList(j);
    }
    void RefreshList(int selected){
        list.BeginUpdate();list.Items.Clear();list.Items.AddRange(effects.ToArray());list.SelectedIndex=selected;list.EndUpdate();
        Edit();if(Changed!=null) Changed();
    }
    void Edit(){
        while(editor.Controls.Count>0) editor.Controls[0].Dispose();
        int i=list.SelectedIndex;up.Enabled=i>0;down.Enabled=i>=0 && i+1<effects.Count;remove.Enabled=i>=0;
        if(i<0)return;
        Effect e=effects[i];
        var enable=new CheckBox{Text="启用此层",Checked=e.Enabled};enable.SetBounds(0,0,170,25);editor.Controls.Add(enable);
        enable.CheckedChanged+=delegate { e.Enabled=enable.Checked;RefreshList(i); };
        Parameter[] spec=Effect.Parameters[(int)e.Kind];
        for(int k=0;k<spec.Length;k++){
            int slot=k,y=30+34*k;var p=spec[k];var label=new Label{Text=p.Name};label.SetBounds(0,y+3,165,26);
            var value=new NumericUpDown{Minimum=p.Min,Maximum=p.Max,Value=e.Values[k],AccessibleName=p.Name};
            value.SetBounds(175,y,105,26);editor.Controls.Add(label);editor.Controls.Add(value);
            value.ValueChanged+=delegate{int[] next=(int[])e.Values.Clone();next[slot]=(int)value.Value;e.Values=next;if(Changed!=null)Changed();};
        }
    }
}
