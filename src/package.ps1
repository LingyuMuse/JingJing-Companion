param([switch]$Offline)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$tfm = "net8.0-windows10.0.22621.0"
$manifest = Get-Content "$PSScriptRoot/plugin.json" -Raw | ConvertFrom-Json
$dist = Join-Path $root "dist"
$stage = Join-Path $dist ("companion-build-" + [Guid]::NewGuid().ToString("N"))
$plugin = Join-Path $stage $manifest.id
$panel = Join-Path $plugin "panel"
$archive = Join-Path $dist ("JingJing-Companion-" + $manifest.version + "-win-x64.zip")

function Invoke-CompanionDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $args" }
}

$restore = @()
if ($Offline) {
    $env:DOTNET_CLI_HOME = Join-Path $root ".build-state/dotnet-home"
    $env:NUGET_PACKAGES = Join-Path $root ".build-state/nuget-packages"
    $restore = @("--source", $env:NUGET_PACKAGES, "-p:NuGetAudit=false")
}
$tests = Join-Path $PSScriptRoot "../tests/Checks.csproj"
$project = Join-Path $PSScriptRoot "Plugin/Companion.Plugin.csproj"
Invoke-CompanionDotnet restore $project @restore
Invoke-CompanionDotnet restore $tests @restore
Invoke-CompanionDotnet build $project -c Release --no-restore
Invoke-CompanionDotnet build $tests -c Release --no-restore
New-Item -ItemType Directory -Path $panel -Force | Out-Null
$compiler = Join-Path $env:WINDIR "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
$speech = Get-ChildItem "$env:WINDIR/Microsoft.NET/assembly/GAC_MSIL/System.Speech/*/System.Speech.dll" | Select-Object -First 1
if (!$speech) { throw "Windows .NET Framework System.Speech is required for offline recognition." }
& $compiler /nologo /platform:x64 /target:exe "/reference:$($speech.FullName)" "/out:$panel\Companion.LocalSpeech.exe" (Join-Path $PSScriptRoot "LocalSpeech.cs")
if ($LASTEXITCODE -ne 0) { throw "Offline recognizer build failed" }
Copy-Item -LiteralPath "$PSScriptRoot/plugin.json","$PSScriptRoot/README.md" -Destination $plugin
Copy-Item -LiteralPath "$PSScriptRoot/Native" -Destination $plugin -Recurse
foreach ($suffix in 'dll','deps.json') {
    Copy-Item -LiteralPath "$PSScriptRoot/Plugin/bin/Release/$tfm/Companion.Plugin.$suffix" -Destination $plugin
}
foreach ($name in 'Companion.Panel.exe','Companion.Panel.dll','Companion.Panel.deps.json',
                   'Companion.Panel.runtimeconfig.json','WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll') {
    Copy-Item -LiteralPath "$PSScriptRoot/Panel/bin/Release/$tfm/$name" -Destination $panel
}
Invoke-CompanionDotnet run --project $tests --no-build -c Release -- "$panel/Companion.Panel.exe"
Compress-Archive -LiteralPath $plugin -DestinationPath $archive -Force
Get-FileHash -LiteralPath $archive -Algorithm SHA256 | Format-List

