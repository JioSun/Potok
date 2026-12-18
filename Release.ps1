$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$source = Get-Content -LiteralPath src\Updates.cs -Raw -Encoding UTF8
if ($source -notmatch 'const string Current="(\d+\.\d+\.\d+)"') { throw 'Missing version' }
$version = $Matches[1]
$manifest = [xml](Get-Content -LiteralPath src\app.manifest -Raw)
if ($manifest.assembly.assemblyIdentity.version -ne "$version.0") { throw 'Manifest version mismatch' }
& "$PSScriptRoot\src\Build.ps1"
Set-Location -LiteralPath $PSScriptRoot
$exe = Get-Item -LiteralPath src\Potok.exe
if ($exe.VersionInfo.FileVersion -ne "$version.0" -or [Reflection.AssemblyName]::GetAssemblyName($exe.FullName).Version.ToString() -ne "$version.0") {
    throw 'Binary version mismatch'
}
$out = New-Item -ItemType Directory -Force -Path "release\$version"
Copy-Item -LiteralPath $exe.FullName -Destination "$out\Potok.exe" -Force
git archive --format=zip --output="release/$version/Potok.zip" HEAD
if ($LASTEXITCODE) { throw 'Could not archive sources' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open("$out\Potok.zip",'Update')
try {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$out\Potok.exe","Potok.exe") | Out-Null
} finally { $zip.Dispose() }
@('Potok.exe','Potok.zip') | ForEach-Object {
    (Get-FileHash -LiteralPath "$out\$_" -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_
} | Set-Content -LiteralPath "$out\SHA256SUMS.txt" -Encoding ASCII
Set-Content -LiteralPath release\version.txt -Value $version -Encoding ASCII
Write-Output "Built Potok $version"
