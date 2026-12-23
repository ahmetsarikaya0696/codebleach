#requires -Version 5.1
param([string]$ToolPath = (Join-Path $PSScriptRoot 'tool\codebleach.exe'))
$ErrorActionPreference = 'Stop'
# Exit codes below also cover two intentional rejections in PowerShell 7.
$PSNativeCommandUseErrorActionPreference = $false
$cli = $ToolPath
if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) { throw 'Once KURULUM.txt icindeki dotnet tool install komutunu calistirin.' }
$lab = Join-Path $env:LOCALAPPDATA ('CodeBleachSnapshotTest-' + [guid]::NewGuid().ToString('N'))
$src = Join-Path $lab 'src'
$state = Join-Path $lab 'state'
$copy = Join-Path $lab 'copy'
$usb = Join-Path $lab 'usb'
$review = Join-Path $lab 'review'
New-Item -ItemType Directory -Path $src -Force | Out-Null
Write-Host "Test klasoru $lab"
$sln = Join-Path $src 'Acme.slnx'
[IO.File]::WriteAllText($sln, '<Solution><Project Path="Web.csproj"/></Solution>')
[IO.File]::WriteAllText("$src\Web.csproj",'<Project/>')
$original = "class Worker {`n string password = `"PrivateExample`";`n int Value => 1;`n int Local => 2;`n}"
[IO.File]::WriteAllText("$src\Worker.cs",$original)
[IO.File]::WriteAllText("$src\Blocked.cs",'var token = "one" + "two";')
[IO.File]::WriteAllText("$src\Asset.xyz",'original asset')
& $cli solution $sln --snapshot --state $state --skip-local-nuget --auto-exclude --redact-source --stub-blocked -o $copy
if ($LASTEXITCODE) { throw 'Test ciktisi uretilemedi' }
if (Test-Path "$src\.git") { throw 'Git snapshot testi basarisiz' }
$locked = @(& $cli solution-import $src $state $copy --list-locked)
if ($LASTEXITCODE -or $locked -notcontains '"Blocked.cs"' -or $locked -contains '"Worker.cs"') { throw 'Kilit denetimi basarisiz' }
$masked = [IO.File]::ReadAllText("$copy\Worker.cs")
if ($masked.Contains('PrivateExample') -or -not $masked.Contains('password = ""')) { throw 'Maskeleme basarisiz' }
$marker = Join-Path $copy 'CodeBleach.Session.json'
$originalMarker = [IO.File]::ReadAllBytes($marker)
Write-Host 'Beklenen ret 1/2 - degistirilen oturum kimligi'
try {
    [IO.File]::WriteAllText($marker,'{}')
    & $cli solution-import $src $state $copy --dry-run
    if ($LASTEXITCODE -ne 1) { throw 'Yabanci oturum reddedilmedi' }
} finally {
    [IO.File]::WriteAllBytes($marker,$originalMarker)
}
# Different directory simulates transfer; return to exactly the original output path.
Move-Item -LiteralPath $copy -Destination $usb
[IO.File]::WriteAllText("$usb\Worker.cs",$masked.Replace('Value => 1','Value => 9'))
[IO.File]::WriteAllText("$usb\New.cs",'class New {}')
Move-Item -LiteralPath $usb -Destination $copy
[IO.File]::WriteAllText("$src\Worker.cs",$original.Replace('Local => 2','Local => 7'))
$preview = @(& $cli solution-import $src $state $copy --dry-run --diagnostics)
if ($LASTEXITCODE -or $preview[-1] -notmatch '^[A-F0-9]{64}$') { throw 'Onizleme basarisiz' }
$digest = $preview[-1]
& $cli solution-import $src $state $copy --approve $digest $review --diagnostics
if ($LASTEXITCODE) { throw 'Geri donus basarisiz' }
$expected = $original.Replace('Local => 2','Local => 7').Replace('Value => 1','Value => 9')
if ([IO.File]::ReadAllText("$review\Worker.cs") -cne $expected) { throw 'Birlestirme basarisiz' }
if ([IO.File]::ReadAllText("$src\Worker.cs") -cne $original.Replace('Local => 2','Local => 7')) { throw 'Kaynak degisti' }
foreach ($name in 'Blocked.cs','Asset.xyz') {
    if ((Get-FileHash "$src\$name").Hash -ne (Get-FileHash "$review\$name").Hash) { throw 'Orijinal dosya farkli' }
}
if (-not (Test-Path "$review\New.cs")) { throw 'Yeni dosya eksik' }
Write-Host 'Beklenen ret 2/2 - maskelenmis satira mudahale'
$changedWorker = [IO.File]::ReadAllText("$copy\Worker.cs")
try {
    [IO.File]::WriteAllText("$copy\Worker.cs",$changedWorker.Replace('password = ""','password = null'))
    & $cli solution-import $src $state $copy --dry-run
    if ($LASTEXITCODE -ne 1) { throw 'Korumali satir degisikligi reddedilmedi' }
} finally {
    [IO.File]::WriteAllText("$copy\Worker.cs",$changedWorker)
}
$rechecked = @(& $cli solution-import $src $state $copy --dry-run)
if ($LASTEXITCODE -or $rechecked[-1] -cne $digest) { throw 'Tekrar dogrulama basarisiz' }
Write-Host 'Prova basarili. Git kullanilmadi. DPAPI, USB benzetimi, yeni dosya, yerel degisiklik ve cakisma kontrol edildi.'
