$ErrorActionPreference = "Stop"
$baseDir = Split-Path -Parent $MyInvocation.MyCommand.Path

$csFiles = @(
    (Join-Path $baseDir "PacketCrypto.cs"),
    (Join-Path $baseDir "ChromeConflictGuard.cs"),
    (Join-Path $baseDir "VirtualChromeEngine.cs"),
    (Join-Path $baseDir "Program.cs")
)

# Windows 10/11 내 최신 Roslyn csc.exe 탐색 (VS, BuildTools, .NET SDK 순)
$roslynCsc = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Microsoft Visual Studio", "$env:ProgramFiles\Microsoft Visual Studio", "$env:ProgramFiles\dotnet\sdk" -Filter "csc.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "Roslyn|bincore" } |
    Select-Object -First 1 -ExpandProperty FullName

$outDll = Join-Path $env:TEMP ("DesktopChromeAgent_" + [Guid]::NewGuid().ToString("N") + ".dll")

if ($roslynCsc) {
    $net48Ref = "${env:ProgramFiles(x86)}\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
    if (-not (Test-Path $net48Ref)) { $net48Ref = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319" }
    $wpfRef = Join-Path $net48Ref "WPF"
    if (-not (Test-Path $wpfRef)) { $wpfRef = $net48Ref }

    $argsList = @(
        "/target:library",
        "/out:$outDll",
        "/langversion:latest",
        "/r:$net48Ref\System.dll",
        "/r:$net48Ref\System.Core.dll",
        "/r:$net48Ref\System.Drawing.dll",
        "/r:$net48Ref\System.Management.dll",
        "/r:$net48Ref\System.Web.Extensions.dll",
        "/r:$net48Ref\System.Windows.Forms.dll",
        "/r:$wpfRef\UIAutomationClient.dll",
        "/r:$wpfRef\UIAutomationTypes.dll",
        "/r:$wpfRef\WindowsBase.dll"
    ) + $csFiles

    if ($roslynCsc -like "*.dll") { & dotnet $roslynCsc @argsList | Out-Null }
    else { & $roslynCsc @argsList | Out-Null }
} else {
    throw "최신 C# 컴파일러(Roslyn csc.exe)를 찾을 수 없습니다. Build Tools 또는 .NET SDK를 확인하세요."
}

$asm = [System.Reflection.Assembly]::LoadFrom($outDll)
$entry = $asm.GetType("DesktopChromeAgent.Program").GetMethod("Main", [System.Reflection.BindingFlags]"Static,NonPublic,Public")
$entry.Invoke($null, @(,[string[]]@()))
