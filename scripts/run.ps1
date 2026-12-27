# Publishes the app to publish\ and starts it. Close a running copy first; Windows locks its files.
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\publish'
dotnet publish (Join-Path $PSScriptRoot '..\src\SystemLoad') -c Release -v q --nologo --disable-build-servers -o $out
if ($LASTEXITCODE) { throw 'Publish failed' }
# Explorer starts it as an ordinary desktop app, independent of the calling terminal.
explorer.exe (Resolve-Path (Join-Path $out 'SystemLoad.exe'))
exit 0
