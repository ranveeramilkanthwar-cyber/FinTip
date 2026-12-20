$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$paths = @(
    (Join-Path $repoRoot "FinTip\Models\GestureModels.cs"),
    (Join-Path $repoRoot "FinTip\Models\ProfileConfig.cs"),
    (Join-Path $repoRoot "FinTip\Input\NativeMethods.cs"),
    (Join-Path $repoRoot "FinTip\Input\ModifierAndAppMonitor.cs"),
    (Join-Path $repoRoot "FinTip\Input\GestureEngine.cs"),
    (Join-Path $repoRoot "FinTip\Services\ProfileStore.cs"),
    (Join-Path $repoRoot "FinTip\Services\ConfigCryptoService.cs"),
    (Join-Path $repoRoot "FinTip\Services\SystemControlService.cs"),
    (Join-Path $repoRoot "FinTip\Services\HapticFeedbackService.cs"),
    (Join-Path $repoRoot "Tests\FinTip.Tests.cs")
)

$refs = @(
    "System.dll",
    "System.Core.dll",
    "System.Runtime.Serialization.dll",
    "System.Security.dll",
    "System.Xml.dll"
)

Add-Type -Path $paths -ReferencedAssemblies $refs -IgnoreWarnings
$exitCode = [FinTip.Tests.TestRunner]::RunAll()
exit $exitCode
