// Two overlapping variable-delay taps preserve the number of samples per audio block.
sealed class PitchShifter {
    const int Span=1920; // 40 ms at 48 kHz
    readonly double[] history=new double[2048];
    int write;
    double phase;
    double Tap(double position){
        double delay=1+position*Span;
        int whole=(int)delay;
        int first=(write-whole)&(history.Length-1);
        int second=(first-1)&(history.Length-1);
        return history[first]+(history[second]-history[first])*(delay-whole);
    }
    public void Apply(double[] samples,int count,int semitones,int percent){
        double increment=(1-System.Math.Pow(2,semitones/12.0))/Span;
        double mix=percent/100.0;
        for(int i=0;i<count;i++){
            double input=samples[i];
            history[write]=input;
            if(semitones!=0 && percent!=0){
                double other=phase<0.5 ? phase+0.5 : phase-0.5;
                double weight=0.5-0.5*System.Math.Cos(2*System.Math.PI*phase);
                double shifted=weight*Tap(phase)+(1-weight)*Tap(other);
                samples[i]=input+mix*(shifted-input);
            }
            write=(write+1)&(history.Length-1);
            phase+=increment;
            if(phase<0)phase+=1;
            if(phase>=1)phase-=1;
        }
    }
}
