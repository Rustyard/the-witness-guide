$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /resource:catalog.json,IslandCatalog /resource:Trainer-LICENSE.txt,TrainerLicense /resource:Archipelago-LICENSE.txt,APLicense /out:WitnessGuide.exe Game.cs Guide.cs Overlay.cs PanelGraph.cs
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
} finally {
    Pop-Location
}
