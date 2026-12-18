param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$flags = @('/nologo','/optimize+','/platform:x64','/codepage:65001','/resource:Main.xaml,Main.xaml','/r:System.Xaml.dll','/r:System.Web.dll','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
foreach ($lib in 'PresentationFramework','PresentationCore','WindowsBase') {
    $flags += "/r:$framework\WPF\$lib.dll"
}
$sources = @('App.cs','Account.cs','Engine.cs','Components.cs','Landscape.cs','Glass.cs','Updates.cs','Batch.cs','Logs.cs')
if ($Test) {
    $flags += @('/define:TEST','/target:exe','/main:Potok.Check','/out:Check.exe','Check.cs')
} else {
    $flags += @('/target:winexe','/out:Potok.exe','/win32icon:Potok.ico','/win32manifest:app.manifest')
}
& $compiler @flags @sources
if ($LASTEXITCODE -ne 0) {throw 'Build failed'}
if ($Test) {
    & .\Check.exe
    if ($LASTEXITCODE -ne 0) {throw 'Check failed'}
}
