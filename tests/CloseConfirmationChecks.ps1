param([string]$Exe="$PSScriptRoot/../windows/bin/Release/MicBridge.exe")
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Core
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class CloseProbe {
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr window,int id);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr window,int msg,IntPtr w,IntPtr l);
    public static Thread Worker(object audio) {
        var stop=audio.GetType().GetField("Stop");
        var thread=new Thread(delegate(){while(!(bool)stop.GetValue(audio))Thread.Sleep(5);});
        thread.IsBackground=true;thread.Start();return thread;
    }
}
"@
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe).Path)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$form=[Activator]::CreateInstance($a.GetType('PanelForm'))
$form.Show()
$t=$a.GetType('Audio')
$engine=[Activator]::CreateInstance($t)
$t.GetField('inputReady',$flags).SetValue($engine,$true)
$worker=[CloseProbe]::Worker($engine)
$form.GetType().GetField('audio',$flags).SetValue($form,$engine)
$form.GetType().GetField('worker',$flags).SetValue($form,$worker)
$library=Join-Path $env:TEMP ([guid]::NewGuid().ToString())
$provider=[Linq.Expressions.Expression]::Lambda([Linq.Expressions.Expression]::Constant($engine.PSObject.BaseObject,$t)).Compile()
$r=$a.GetType('RecorderForm').GetConstructors()[0].Invoke(@($provider.PSObject.BaseObject,([Func[string]]{'test'}).PSObject.BaseObject,$library.PSObject.BaseObject))
$form.GetType().GetField('recorder',$flags).SetValue($form,$r)
$r.Show($form);$r.GetType().GetField('record',$flags).GetValue($r).PerformClick()
if(!$engine.Recording){throw 'Recording failed to start'}
$block=New-Object 'Int16[]' 960
$engine.Recording.Capture($block,1920)
$timer=New-Object Windows.Forms.Timer
$timer.Interval=50
$script:count=0
$timer.add_Tick({
    $popup=[CloseProbe]::GetLastActivePopup($form.Handle)
    if($popup -ne $form.Handle -and [CloseProbe]::GetDlgItem($popup,2) -ne [IntPtr]::Zero){
        $script:count++
        $timer.Stop()
        [void][CloseProbe]::SendMessage($popup,273,[IntPtr]$script:choice,[IntPtr]::Zero)
    }
})
$script:choice=2;$timer.Start();$form.Close()
if($count -ne 1 -or $form.IsDisposed -or !$worker.IsAlive -or $engine.Stop -or !$engine.Recording -or $r.IsDisposed){throw 'Cancel disturbed running session'}
$engine.Recording.Capture($block,1920)
$script:choice=1;$timer.Start();$form.Close()
if($count -ne 2 -or !$form.IsDisposed -or $worker.IsAlive){throw 'Confirmed exit failed'}
$file=Get-ChildItem $library -Filter *.wav
if($file.Length -ne (44+3840)){throw 'Recording lost samples across canceled close'}
$idle=[Activator]::CreateInstance($a.GetType('PanelForm'));$idle.Show();$idle.Close()
if(!$idle.IsDisposed){throw 'Idle close failed'}
$timer.Dispose()
'Cancel preserved processing and recording; confirm saved all samples and exited; idle closed directly.'
