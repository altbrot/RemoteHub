param(
    [string]$Url,
    [string]$Out,
    [int]$Width = 1280,
    [int]$Height = 900,
    [string]$WaitFor = ".device-card",
    [string]$Action = "",
    [string]$Profile
)
# Headless Edge über das DevTools-Protokoll (nur 127.0.0.1): Seite laden, auf ein Element warten,
# optional JavaScript ausführen, Screenshot speichern. Läuft unter Windows, Aufruf aus WSL:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(wslpath -w scripts/dev/screenshot.ps1)" \
#     -Url http://localhost:5077/geraete -Out 'C:\temp\geraete.png' -Profile 'C:\temp\edge-profil'
# Optional: -Width 390 -Height 844 (Handy), -WaitFor '<CSS-Selektor>', -Action '<JavaScript>'
$ErrorActionPreference = "Stop"
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$port = 9335
$proc = Start-Process $edge -PassThru -ArgumentList @(
    "--headless=new", "--disable-gpu", "--no-first-run", "--remote-debugging-port=$port",
    "--remote-debugging-address=127.0.0.1", "--user-data-dir=$Profile", "--window-size=$Width,$Height", "about:blank")
try {
    $targets = $null
    for ($i = 0; $i -lt 50 -and -not $targets; $i++) {
        try { $targets = Invoke-RestMethod "http://127.0.0.1:$port/json/list" } catch { Start-Sleep -Milliseconds 200 }
    }
    $page = $targets | Where-Object { $_.type -eq "page" } | Select-Object -First 1
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
    $script:id = 0

    function Send($method, $params) {
        $script:id++
        $msg = @{ id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
        $ws.SendAsync([ArraySegment[byte]]$bytes, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait()
        while ($true) {
            $buffer = New-Object byte[] 65536
            $ms = New-Object IO.MemoryStream
            do {
                $r = $ws.ReceiveAsync([ArraySegment[byte]]$buffer, [Threading.CancellationToken]::None).Result
                $ms.Write($buffer, 0, $r.Count)
            } while (-not $r.EndOfMessage)
            $json = [Text.Encoding]::UTF8.GetString($ms.ToArray()) | ConvertFrom-Json
            if ($json.id -eq $script:id) { return $json }
        }
    }

    function Eval($expression) {
        (Send "Runtime.evaluate" @{ expression = $expression; returnByValue = $true; awaitPromise = $true }).result.result.value
    }

    Send "Emulation.setDeviceMetricsOverride" @{ width = $Width; height = $Height; deviceScaleFactor = 1; mobile = ($Width -lt 600) } | Out-Null
    Send "Page.navigate" @{ url = $Url } | Out-Null
    $found = $false
    for ($i = 0; $i -lt 150 -and -not $found; $i++) {
        $found = [bool](Eval "!!document.querySelector('$WaitFor')")
        if (-not $found) { Start-Sleep -Milliseconds 200 }
    }
    Start-Sleep -Milliseconds 500
    if ($Action) {
        "Aktion: " + (Eval $Action)
        Start-Sleep -Milliseconds 1500
    }
    $shot = Send "Page.captureScreenshot" @{ format = "png" }
    [IO.File]::WriteAllBytes($Out, [Convert]::FromBase64String($shot.result.data))
    "gefunden=$found"
}
finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}
