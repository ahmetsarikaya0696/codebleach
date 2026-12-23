#requires -Version 5.1
param([string]$ToolPath = (Join-Path $PSScriptRoot 'tool\codebleach.exe'))
$ErrorActionPreference = 'Stop'
# Exit codes below also cover three intentional rejections in PowerShell 7.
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
$project = '<Project><PropertyGroup><Company>FixtureCompany</Company><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
[IO.File]::WriteAllText("$src\Web.csproj",$project)
[IO.File]::WriteAllText("$src\Page.razor",'<a href="host.test/Probe">Label</a><p>Use node.test:8123/Canary here</p>')
$addresses = 'class Nodes { string[] values = ["192.0.2.21","192.0.2.22"]; int count = 7; }'
[IO.File]::WriteAllText("$src\Nodes.cs",$addresses)
$flow = "#nullable enable`n#region Config`n" + 'using Microsoft.Extensions.Configuration; class Flow { void Run(IConfiguration cfg) { var password = cfg["CanaryKey"]!; int limit = 20; } }' + "`n#endregion`n"
[IO.File]::WriteAllText("$src\Flow.cs",$flow)
$original = "class Worker {`n string password = `"PrivateExample`"; int Value => 1; string Label = `"`";`n int Local => 2;`n}"
[IO.File]::WriteAllText("$src\Worker.cs",$original)
[IO.File]::WriteAllText("$src\Types.cs",'namespace Acme.App; public class Service {}')
[IO.File]::WriteAllText("$src\Registry.cs",'class Registry { Acme.App.Service field; }')
[IO.File]::WriteAllText("$src\Blocked.cs",'var token = "one" + "two";')
[IO.File]::WriteAllText("$src\Asset.xyz",'original asset')
& $cli solution $sln --snapshot --state $state --skip-local-nuget --auto-exclude --redact-source --stub-blocked -o $copy
if ($LASTEXITCODE) { throw 'Test ciktisi uretilemedi' }
if (Test-Path "$src\.git") { throw 'Git snapshot testi basarisiz' }
$locked = @(& $cli solution-import $src $state $copy --list-locked)
if ($LASTEXITCODE -or $locked -notcontains '"Blocked.cs"' -or $locked -contains '"Worker.cs"' -or $locked -contains '"Registry.cs"' -or $locked -contains '"Types.cs"') { throw 'Kilit denetimi basarisiz' }
$nodes = [IO.File]::ReadAllText("$copy\Nodes.cs")
if ($nodes.Contains('192.0.2.') -or [regex]::Matches($nodes,'\[::\]').Count -ne 2) { throw 'Koleksiyon maskelenmedi' }
$cleanFlow = [IO.File]::ReadAllText("$copy\Flow.cs")
if ($cleanFlow.Contains('CanaryKey') -or -not $cleanFlow.Contains('/*CB26_')) { throw 'Ifade izole edilmedi' }
$masked = [IO.File]::ReadAllText("$copy\Worker.cs")
if ($masked.Contains('PrivateExample') -or -not $masked.Contains('password = ""')) { throw 'Maskeleme basarisiz' }
$json = & $cli solution-import $src $state $copy --readiness --diagnostics
if ($LASTEXITCODE) { throw 'Gelistirme raporu alinamadi' }
$report = $json | ConvertFrom-Json
if ($report.format -ne 7 -or $report.diagnosticSummary.isolatedFiles -ne 1 -or $report.buildVerified -or -not $report.requiresDryRun -or
    $report.files.mode -notcontains 'package-reference-only' -or
    $report.files.mode -notcontains 'protected-expressions' -or
    $report.files.mode -notcontains 'protected-values' -or
    $report.files.mode -notcontains 'protected-lines') { throw 'Korumali duzenleme modlari eksik' }
$blockedEntry = $report.files | Where-Object { $_.maskedPath -eq 'Blocked.cs' }
if (-not $blockedEntry.detail.shape -or -not $blockedEntry.detail.phase) { throw 'Yerel teshis eksik' }
$cleanProject = [IO.File]::ReadAllText("$copy\Web.csproj")
if ($cleanProject.Contains('FixtureCompany')) { throw 'Proje temizlenmedi' }
$cleanPage = [IO.File]::ReadAllText("$copy\Page.razor")
if ($cleanPage.Contains('Canary') -or -not $cleanPage.Contains('REDACTED_ENDPOINT') -or $cleanPage.Contains('Probe') -or -not $cleanPage.Contains('redacted.invalid')) { throw 'Razor temizlenmedi' }
$marker = Join-Path $copy 'CodeBleach.Session.json'
$originalMarker = [IO.File]::ReadAllBytes($marker)
Write-Host 'Beklenen ret 1/3 - degistirilen oturum kimligi'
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
[IO.File]::WriteAllText("$usb\Flow.cs",$cleanFlow.Replace('limit = 20','limit = 30'))
[IO.File]::WriteAllText("$usb\Nodes.cs",$nodes.Replace('count = 7','count = 8'))
$package = '<ItemGroup><PackageReference Include="Widgets" Version="1.0.0" /></ItemGroup>'
[IO.File]::WriteAllText("$usb\Web.csproj",$cleanProject.Replace('</Project>', $package + '</Project>'))
[IO.File]::WriteAllText("$usb\New.cs",'class New {}')
Move-Item -LiteralPath $usb -Destination $copy
[IO.File]::WriteAllText("$src\Worker.cs",$original.Replace('Local => 2','Local => 7'))
$preview = @(& $cli solution-import $src $state $copy --dry-run --diagnostics)
if ($LASTEXITCODE -or $preview[-1] -notmatch '^[A-F0-9]{64}$') { throw 'Onizleme basarisiz' }
$digest = $preview[-1]
& $cli solution-import $src $state $copy --approve $digest $review --diagnostics
if ($LASTEXITCODE) { throw 'Geri donus basarisiz' }
if ([IO.File]::ReadAllText("$review\Flow.cs") -cne $flow.Replace('limit = 20','limit = 30')) { throw 'Ifade geri donmedi' }
if ([IO.File]::ReadAllText("$review\Nodes.cs") -cne $addresses.Replace('count = 7','count = 8')) { throw 'Koleksiyon geri donmedi' }
$expected = $original.Replace('Local => 2','Local => 7').Replace('Value => 1','Value => 9')
if ([IO.File]::ReadAllText("$review\Worker.cs") -cne $expected) { throw 'Birlestirme basarisiz' }
if ([IO.File]::ReadAllText("$src\Worker.cs") -cne $original.Replace('Local => 2','Local => 7')) { throw 'Kaynak degisti' }
$restoredProject = [IO.File]::ReadAllText("$review\Web.csproj")
if (-not $restoredProject.Contains('FixtureCompany') -or -not $restoredProject.Contains('Include="Widgets"') -or
    [IO.File]::ReadAllText("$src\Web.csproj") -cne $project) { throw 'Proje geri donusu basarisiz' }
foreach ($name in 'Blocked.cs','Asset.xyz','Page.razor','Types.cs','Registry.cs') {
    if ((Get-FileHash "$src\$name").Hash -ne (Get-FileHash "$review\$name").Hash) { throw 'Orijinal dosya farkli' }
}
if (-not (Test-Path "$review\New.cs")) { throw 'Yeni dosya eksik' }
Write-Host 'Beklenen ret 2/3 - maskelenmis satira mudahale'
$changedWorker = [IO.File]::ReadAllText("$copy\Worker.cs")
try {
    [IO.File]::WriteAllText("$copy\Worker.cs",$changedWorker.Replace('password = ""','password = null'))
    & $cli solution-import $src $state $copy --dry-run
    if ($LASTEXITCODE -ne 1) { throw 'Korumali satir degisikligi reddedilmedi' }
} finally {
    [IO.File]::WriteAllText("$copy\Worker.cs",$changedWorker)
}
Write-Host 'Beklenen ret 3/3 - ifade isareti degistirildi'
$changedFlow = [IO.File]::ReadAllText("$copy\Flow.cs")
try {
    [IO.File]::WriteAllText("$copy\Flow.cs",$changedFlow.Replace('CB26_', 'Moved_'))
    & $cli solution-import $src $state $copy --dry-run
    if ($LASTEXITCODE -ne 1) { throw 'Ifade degisikligi reddedilmedi' }
} finally {
    [IO.File]::WriteAllText("$copy\Flow.cs",$changedFlow)
}
$rechecked = @(& $cli solution-import $src $state $copy --dry-run)
if ($LASTEXITCODE -or $rechecked[-1] -cne $digest) { throw 'Tekrar dogrulama basarisiz' }
Write-Host 'Prova basarili. Git kullanilmadi. DPAPI, USB benzetimi, yeni dosya, yerel degisiklik ve cakisma kontrol edildi.'
