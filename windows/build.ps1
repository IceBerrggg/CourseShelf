param([switch]$Test,[switch]$SideBySide)
$ErrorActionPreference="Stop"
Set-Location -LiteralPath $PSScriptRoot
New-Item -ItemType Directory -Path build -Force | Out-Null
if (!(Test-Path build\sdk.zip)) {
    Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.3351.48/microsoft.web.webview2.1.0.3351.48.nupkg" -OutFile build\sdk.zip
}
if ((Get-FileHash build\sdk.zip).Hash -ne "AD98E9D951361E62B6EDC137273EC1787242C5C28539C1A101F98A1E07D060F9") {throw "Unexpected WebView2 package hash"}
if (!(Test-Path build\sdk\lib\net462)) {Expand-Archive -LiteralPath build\sdk.zip -DestinationPath build\sdk -Force}
$dest="Windows"
if ($SideBySide) {$dest="Windows-8"}
$extra=@()
if ($Test) {
    $dest="build\test"
    $extra=@("/define:TEST","tests\Integration.cs","tests\LongPlayback.cs")
}
New-Item -ItemType Directory -Path $dest -Force | Out-Null
$lib="build\sdk\lib\net462\Microsoft.Web.WebView2"
Copy-Item -LiteralPath "$lib.Core.dll","$lib.WinForms.dll","build\sdk\runtimes\win-x64\native\WebView2Loader.dll" -Destination $dest
Copy-Item -LiteralPath build\sdk\LICENSE.txt -Destination "$dest\WebView2-LICENSE.txt"
Copy-Item -LiteralPath build\sdk\NOTICE.txt -Destination "$dest\WebView2-NOTICE.txt"
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /utf8output /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$dest\CourseShelf.exe" /win32icon:src\app.ico /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Web.dll "/r:$lib.Core.dll" "/r:$lib.WinForms.dll" /resource:src\home.html,home.html /resource:src\side.html,side.html /resource:src\scan.js,scan.js /resource:src\catalog.js,catalog.js src\App.cs src\Library.cs src\Course.cs src\Stages.cs src\Video.cs src\Recording.cs src\Hls.cs src\Parallel.cs src\Quality.cs /resource:src\playlist.js,playlist.js /resource:src\record.js,record.js /resource:src\stages.js,stages.js @extra
if ($LASTEXITCODE) {throw "Compilation failed"}
if (Test-Path README.md) {Copy-Item README.md -Destination "$dest\README.md"}
