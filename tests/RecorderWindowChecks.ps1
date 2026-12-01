param([string]$Exe,[string]$OutputDir)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Core
[Windows.Forms.Application]::EnableVisualStyles()
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe).Path)
$t=$a.GetType('Audio')
$engine=[Activator]::CreateInstance($t)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$t.GetField('inputReady',$flags).SetValue($engine,$true)
$provider=[Linq.Expressions.Expression]::Lambda([Linq.Expressions.Expression]::Constant($engine.PSObject.BaseObject,$t)).Compile()
$dir=New-Item -ItemType Directory -Force -Path $OutputDir
$library=Join-Path $dir.FullName ([guid]::NewGuid().ToString())
$deviceName=[Func[string]]{'iPhone Wi-Fi'}
$form=$a.GetType('RecorderForm').GetConstructors()[0].Invoke(@($provider.PSObject.BaseObject,$deviceName.PSObject.BaseObject,$library.PSObject.BaseObject))
function field($name){$form.GetType().GetField($name,$flags).GetValue($form)}
function waitFor($predicate){$timer=[Diagnostics.Stopwatch]::StartNew();while(-not (& $predicate)){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 12;if($timer.ElapsedMilliseconds -gt 5000){throw 'UI timeout'}}}
function snap($name){
    $img=[Drawing.Bitmap]::new($form.Width,$form.Height)
    try{$form.DrawToBitmap($img,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height));$img.Save((Join-Path $dir.FullName $name))}finally{$img.Dispose()}
}
try{
    $form.ShowInTaskbar=$false;$form.Opacity=0;$form.Show()
    (field record).PerformClick()
    if(!$engine.Recording){throw 'Record did not start'}
    for($i=0;$i -lt 750;$i++){
        $pcm=[int16[]]::new(960)
        for($j=0;$j -lt 960;$j++){$pcm[$j]=[int16](23000*[Math]::Sin($j*0.072)*[Math]::Exp(-($i%28)/7.0))}
        $engine.Recording.Capture($pcm,1920)
        if ($i -eq 119 -or $i -eq 254) {
            $goal=($i+1)*960
            waitFor { $engine.Recording.Samples -eq $goal }
            $form.GetType().GetMethod('Tick',$flags).Invoke($form,@())
            $w=field timeline
            $image=[Drawing.Bitmap]::new($w.Width,$w.Height)
            try {
                $w.DrawToBitmap($image,$w.ClientRectangle)
                $segment=$image.Clone([Drawing.Rectangle]::new(28,55,90,$w.Height-90),$image.PixelFormat)
                $ms=[IO.MemoryStream]::new()
                try {$segment.Save($ms,[Drawing.Imaging.ImageFormat]::Png);$pixels=[Convert]::ToBase64String($ms.ToArray())} finally {$segment.Dispose();$ms.Dispose()}
                if($i -eq 119){$first=$pixels}elseif($first -ne $pixels){throw 'Recorded history changed as new samples arrived'}
            }finally{$image.Dispose()}
        }
    }
    waitFor { $engine.Recording.Samples -eq 720000 }
    $form.GetType().GetMethod('Tick',$flags).Invoke($form,@())
    if((field timeline).Peaks.Length -ne 620){throw 'Live peaks'}
    (field record).PerformClick()
    waitFor { (field play).Enabled }
    if((field timeline).EndSeconds -ne 15){throw 'WAV duration'}
    $wave=field timeline
    function mouse($method,$button,$x,$clicks,$delta){
        $argsForEvent=[Windows.Forms.MouseEventArgs]::new($button,$clicks,$x,60,$delta)
        $wave.GetType().GetMethod($method,$flags).Invoke($wave,@($argsForEvent))
    }
    $x=[int](22+($wave.Width-44)*0.67)
    $frac=($x-22.0)/($wave.Width-44)
    $anchor=$frac*$wave.EndSeconds
    mouse 'OnMouseWheel' None $x 0 240
    $span=$wave.GetType().GetProperty('Span',$flags).GetValue($wave)
    if($span -ge $wave.EndSeconds -or [Math]::Abs(($wave.StartSeconds+$frac*$span)-$anchor) -gt 0.001){throw 'Wheel anchor drift'}
    mouse 'OnMouseDown' Left $x 1 0
    mouse 'OnMouseUp' Left $x 1 0
    if([Math]::Abs($wave.PositionSeconds-$anchor) -gt 0.001){throw 'Wrong zoomed seek'}
    $before=$wave.StartSeconds
    mouse 'OnMouseDown' Left $x 1 0
    mouse 'OnMouseMove' Left ($x+80) 1 0
    mouse 'OnMouseUp' Left ($x+80) 1 0
    if($wave.StartSeconds -ge $before -or [Math]::Abs($wave.PositionSeconds-$anchor) -gt 0.001){throw 'Drag pan changed seek'}
    $form.GetType().GetMethod('Tick',$flags).Invoke($form,@())
    snap 'recorder-zoom.png'
    mouse 'OnMouseDown' Left $x 2 0
    if($wave.StartSeconds -ne 0 -or $wave.GetType().GetProperty('Span',$flags).GetValue($wave) -ne 15){throw 'Reset view'}
    $form.GetType().GetMethod('Seek',$flags).Invoke($form,@([double]1.5))
    if((field timeline).PositionSeconds -ne 1.5){throw 'Seek'}
    (field play).PerformClick()
    if(!(field playing)){throw ("Play failed: "+(field notice))}
    waitFor { (field timeline).PositionSeconds -gt 1.55 }
    (field play).PerformClick()
    if(field playing){throw 'Pause failed'}
    snap 'recorder-preview.png'
    $form.ClientSize=[Drawing.Size]::new(700,340)
    $menu=$form.Controls | ForEach-Object {$_.Controls} | Where-Object AccessibleName -eq '显示或隐藏录音列表'
    $menu.PerformClick()
    if(!(field files).Visible -or (field timeline).Width -lt 300){throw 'Library or layout'}
    if((field clock).PreferredWidth -gt (field clock).Width){throw "Clock clips: $((field clock).Text)"}
    $rename=$form.GetType().GetMethod('RenameSelectedTo',$flags)
    $copy=$form.GetType().GetMethod('SaveCopy',[Reflection.BindingFlags]'Static,NonPublic')
    $old=Join-Path $library (field selected)
    $hash=(Get-FileHash $old).Hash
    (field play).PerformClick()
    $rename.Invoke($form,@('吉他 01'))
    waitFor { (field play).Enabled }
    $new=Join-Path $library '吉他 01.wav'
    if((Test-Path $old) -or (field selected) -ne '吉他 01.wav' -or (Get-FileHash $new).Hash -ne $hash){throw 'Rename while playing'}
    $export=Join-Path $library '副本.wav'
    $copy.Invoke($null,@([string]$new,[string]$export,$false))
    if((Get-FileHash $export).Hash -ne $hash){throw 'Copy differs'}
    $refused=$false
    try{$rename.Invoke($form,@('副本'))}catch{$refused=$true}
    if(!$refused -or (Get-FileHash $new).Hash -ne $hash){throw 'Rename collision'}
    $refused=$false
    try{$copy.Invoke($null,@([string]$new,[string]$new,$true))}catch{$refused=$true}
    if(!$refused){throw 'Self overwrite'}
    [IO.File]::WriteAllText($export,'test fixture')
    $copy.Invoke($null,@([string]$new,[string]$export,$true))
    if((Get-FileHash $export).Hash -ne $hash){throw 'Overwrite copy differs'}
    $context=field fileMenu
    $context.Show((field files),[Drawing.Point]::new(4,4))
    [Windows.Forms.Application]::DoEvents()
    if($context.Items.Count -ne 5 -or !$context.Items[4].Enabled){throw 'Recording file menu'}
    $context.Close()
    'Packaged recorder: live peaks, save, preview, duration, seek, native playback/pause, library and resize passed.'
}finally{$form.Close();$form.Dispose()}
