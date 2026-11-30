using System;

internal static class VoiceEffectChecks {
    static double[] Tone(EffectKind kind,int[] settings,int hz){
        var layer=new Effect(kind){Values=settings};
        var result=new double[48000];
        var block=new double[960];
        for(int pos=0;pos<result.Length;pos+=block.Length){
            for(int i=0;i<block.Length;i++)block[i]=1000*Math.Sin(2*Math.PI*hz*(pos+i)/48000);
            layer.Apply(block,block.Length);
            Array.Copy(block,0,result,pos,block.Length);
        }
        return result;
    }
    static double Magnitude(double[] tone,int hz){
        double real=0,imag=0;
        for(int i=24000;i<tone.Length;i++){
            double angle=2*Math.PI*i*hz/48000;
            real+=tone[i]*Math.Cos(angle);imag+=tone[i]*Math.Sin(angle);
        }
        return Math.Sqrt(real*real+imag*imag)/12000;
    }
    public static bool Pass(){
        foreach(int shift in new[]{-12,0,12}){
            var tone=Tone(EffectKind.Pitch,new[]{shift,100},200);
            int target=shift<0 ? 100 : shift>0 ? 400 : 200;
            if(Math.Abs(Magnitude(tone,target)-1000)>5)return false;
        }
        var robot=Tone(EffectKind.Robot,new[]{72,100},200);
        if(Math.Abs(Magnitude(robot,128)-500)>2 || Math.Abs(Magnitude(robot,272)-500)>2)return false;
        return Magnitude(Tone(EffectKind.Tone,new[]{6,0},60),60)>1800 &&
               Magnitude(Tone(EffectKind.Tone,new[]{0,6},10000),10000)>1600;
    }
}
