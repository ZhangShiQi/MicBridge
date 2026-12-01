param([string]$Exe = "$PSScriptRoot/../windows/bin/Release/MicBridge.exe", [string]$StartupImage)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::EnableVisualStyles()
$type = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe).Path).GetType('PanelForm')
$form = [Activator]::CreateInstance($type)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
function Field($name) { $type.GetField($name,$flags).GetValue($form) }
function Frame($control) { $form.RectangleToClient($control.RectangleToScreen($control.ClientRectangle)) }
try {
    $form.ShowInTaskbar = $false
    $form.Opacity = 0
    $form.Show()
    [Windows.Forms.Application]::DoEvents()
    $recorderButton = (Field header).Controls | Where-Object Text -eq '录音机'
    $recorderButton.PerformClick()
    $recorder = Field recorder
    if (!$recorder.Visible -or $recorder.Text -ne '录音机') { throw 'Recorder window did not open' }
    if ($StartupImage) {
        $bitmap = [Drawing.Bitmap]::new($recorder.Width,$recorder.Height)
        try {
            $recorder.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$recorder.Width,$recorder.Height))
            $bitmap.Save([IO.Path]::ChangeExtension($StartupImage,'recorder.png'))
        } finally { $bitmap.Dispose() }
    }
    $recorder.Close()
    if ($StartupImage) {
        $bitmap = [Drawing.Bitmap]::new($form.Width,$form.Height)
        try {
            $form.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height))
            $bitmap.Save($StartupImage)
        } finally { $bitmap.Dispose() }
    }
    $viewport = Field viewport
    if ($viewport.HorizontalScroll.Visible -or $viewport.VerticalScroll.Visible) { throw 'Unexpected scrollbar on first show' }
    foreach ($name in 'showSpectrum','status') {
        if (!(Frame $viewport).Contains((Frame (Field $name)))) { throw "Clipped on first show: $name" }
    }
    $rack = Field rack
    $editor = $rack.GetType().GetField('editor',$flags).GetValue($rack)
    $chain = Field chain
    $spectrum = Field showSpectrum
    $details = Field toggleLatency
    foreach ($baseHeight in 539,620) {
        $form.ClientSize = [Drawing.Size]::new(996,$baseHeight)
        $closedSize = $form.Size
        $cards = $chain.Bounds
        $io = (Field io).Bounds
        for ($cycle=0; $cycle -lt 4; $cycle++) {
            $available = [Windows.Forms.Screen]::FromControl($form).WorkingArea.Height - $form.Height
            $spectrum.Checked = $true
            if ($available -gt 0 -and $form.Height -le $closedSize.Height) { throw 'Spectrum did not extend the window' }
            if ($chain.Height -ne $cards.Height -or (Field io).Height -ne $io.Height) { throw 'Spectrum stretched the upper panels' }
            if ($StartupImage -and $cycle -eq 0 -and $baseHeight -eq 539) {
                $bitmap = [Drawing.Bitmap]::new($form.Width,$form.Height)
                try {
                    $form.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height))
                    $bitmap.Save([IO.Path]::ChangeExtension($StartupImage,'expanded.png'))
                } finally { $bitmap.Dispose() }
            }
            $spectrum.Checked = $false
            if ($form.Size -ne $closedSize -or $chain.Bounds -ne $cards -or (Field io).Bounds -ne $io) { throw 'Spectrum toggle did not restore original layout' }
        }
    }
    foreach ($width in 996,1170) {
        foreach ($show in $false,$true) {
            $spectrum.Checked = $show
            foreach ($expanded in $false,$true) {
                if ((Field detailsOpen) -ne $expanded) { $details.PerformClick() }
                $strip = Field latencyDetails
                if ($strip.Visible -ne $expanded) { throw 'Detail visibility' }
                if ($expanded) {
                    if ($strip.Left -lt $details.Right -or $strip.Top -ne (Field latency).Top) { throw 'Details not inline' }
                    if ($strip.Controls.Count -ne 5) { throw 'Unexpected metric count' }
                    foreach ($metric in $strip.Controls) {
                        if (!(Field latencyTips).GetToolTip($metric)) { throw 'Missing metric tooltip' }
                    }
                    $before = @($strip.Controls | ForEach-Object { $_.Bounds })
                    $readings = 'RTT 749 ms','BUF 320 ms','DROP 500 fr / 10000 ms','DSP 120.11 ms','OUT 80 ms'
                    for ($j=0; $j -lt $readings.Count; $j++) { $strip.Controls[$j].Text = $readings[$j] }
                    $strip.PerformLayout()
                    for ($j=0; $j -lt $readings.Count; $j++) {
                        $metric = $strip.Controls[$j]
                        if ($metric.Bounds -ne $before[$j]) { throw "Metric moved: $($metric.Text)" }
                        if ([Windows.Forms.TextRenderer]::MeasureText($metric.Text,$metric.Font).Width -gt $metric.Width) { throw "Metric clipped: $($metric.Text)" }
                        $metric.Text = $metric.AccessibleName + ' —'
                    }
                }
                $baseline = $null
                for ($i=0; $i -lt 24; $i++) {
                    foreach ($height in 539,620,870) {
                        $form.ClientSize = [Drawing.Size]::new($width,$height)
                        $form.PerformLayout()
                        $bounds = Frame $editor
                        if ($bounds.Right -gt $form.ClientSize.Width -or $bounds.Right -gt (Frame $chain).Right) {
                            throw "Editor clipped at ${width}x${height}, cycle $i : $bounds"
                        }
                        $barBounds = Frame (Field latencyBar)
                        if ($barBounds.Bottom -ne $form.ClientSize.Height -or (Frame (Field viewport)).Bottom -gt $barBounds.Top) { throw "Footer position" }
                        if ($height -eq 870) {
                            if ($baseline -and $bounds -ne $baseline) { throw "Bounds drifted: $baseline => $bounds" }
                            $baseline = $bounds
                            if ($show -and (Frame (Field plot)).Bottom -gt $barBounds.Top) { throw 'Spectrum overlap' }
                        }
                    }
                }
            }
        }
    }
    'Passed 576 vertical resize steps with two widths and all four detail/spectrum states.'
} finally { $form.Dispose() }
