$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$paths = @(
    (Join-Path $repoRoot "BrinkPad\Models\GestureModels.cs"),
    (Join-Path $repoRoot "BrinkPad\Models\ProfileConfig.cs"),
    (Join-Path $repoRoot "BrinkPad\Input\NativeMethods.cs"),
    (Join-Path $repoRoot "BrinkPad\Input\ModifierAndAppMonitor.cs"),
    (Join-Path $repoRoot "BrinkPad\Input\GestureEngine.cs"),
    (Join-Path $repoRoot "BrinkPad\Services\ProfileStore.cs"),
    (Join-Path $repoRoot "BrinkPad\Services\ConfigCryptoService.cs"),
    (Join-Path $repoRoot "BrinkPad\Services\SystemControlService.cs"),
    (Join-Path $repoRoot "BrinkPad\Services\HapticFeedbackService.cs"),
    (Join-Path $repoRoot "Tests\BrinkPad.Tests.cs")
)

$refs = @(
    "System.dll",
    "System.Core.dll",
    "System.Runtime.Serialization.dll",
    "System.Security.dll",
    "System.Xml.dll"
)

Add-Type -Path $paths -ReferencedAssemblies $refs -IgnoreWarnings
$exitCode = [BrinkPad.Tests.TestRunner]::RunAll()
exit $exitCode
