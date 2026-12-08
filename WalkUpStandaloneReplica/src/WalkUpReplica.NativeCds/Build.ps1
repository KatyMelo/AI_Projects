param(
    [string]$SdkAssemblyRoot = (Join-Path $env:windir 'Microsoft.NET\assembly\GAC_32'),
    [string]$SharedAssemblyRoot = (Join-Path $env:windir 'Microsoft.NET\assembly\GAC_MSIL'),
    [switch]$Test
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$core = Join-Path $SdkAssemblyRoot 'Agilent.OpenLAB.Acquisition.AutomationCore\v4.0_2.8.0.0__968ccb09b2a5fe74\Agilent.OpenLAB.Acquisition.AutomationCore.dll'
$instrument = Join-Path $SdkAssemblyRoot 'Agilent.OpenLAB.Acquisition.AutomationInstrument\v4.0_2.8.0.0__968ccb09b2a5fe74\Agilent.OpenLAB.Acquisition.AutomationInstrument.dll'
$shared = Join-Path $SharedAssemblyRoot 'Agilent.OpenLab.SharedServices\v4.0_3.7.1.0__968ccb09b2a5fe74\Agilent.OpenLab.SharedServices.dll'
foreach ($file in @($compiler, $core, $instrument, $shared)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file not found: $file" }
}

$output = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$source = Join-Path $PSScriptRoot 'CdsSingleRunSubmitter.cs'
$sessionSource = Join-Path $PSScriptRoot 'CdsInstrumentSession.cs'
$identitySource = Join-Path $PSScriptRoot 'CdsIdentitySession.cs'
$hostSource = Join-Path $PSScriptRoot 'CdsBridgeHost.cs'
$messagesSource = Join-Path $PSScriptRoot 'CdsBridgeMessages.cs'
$webExtensions = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\System.Web.Extensions.dll'
$library = Join-Path $output 'WalkUpReplica.NativeCds.dll'
& $compiler /nologo /target:library /platform:x86 "/out:$library" "/reference:$core" "/reference:$instrument" "/reference:$shared" $source $sessionSource $identitySource $messagesSource
if ($LASTEXITCODE -ne 0) { throw "Native CDS library compilation failed: $LASTEXITCODE" }
$hostExe = Join-Path $output 'WalkUpReplica.NativeCds.Host.exe'
& $compiler /nologo /target:exe /platform:x86 /main:WalkUpReplica.NativeCds.HostProgram "/out:$hostExe" "/reference:$core" "/reference:$instrument" "/reference:$shared" "/reference:$webExtensions" $source $sessionSource $identitySource $hostSource $messagesSource
if ($LASTEXITCODE -ne 0) { throw "Native CDS host compilation failed: $LASTEXITCODE" }
if ($Test) {
    $testSource = Join-Path $PSScriptRoot '..\..\tests\WalkUpReplica.NativeCds.Tests\Program.cs'
    $testExe = Join-Path $output 'WalkUpReplica.NativeCds.Tests.exe'
    & $compiler /nologo /target:exe /platform:x86 /main:Program "/out:$testExe" "/reference:$core" "/reference:$instrument" "/reference:$shared" "/reference:$webExtensions" $source $sessionSource $identitySource $hostSource $messagesSource $testSource
    if ($LASTEXITCODE -ne 0) { throw "Native CDS tests compilation failed: $LASTEXITCODE" }
    $fakeHost = Join-Path $output 'WalkUpReplica.NativeCds.FakeHost.exe'
    & $compiler /nologo /target:exe /platform:x86 /main:FakeHostProgram "/out:$fakeHost" "/reference:$core" "/reference:$instrument" "/reference:$shared" "/reference:$webExtensions" $source $sessionSource $identitySource $hostSource $messagesSource $testSource
    if ($LASTEXITCODE -ne 0) { throw "Fake CDS host compilation failed: $LASTEXITCODE" }
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "Native CDS tests failed: $LASTEXITCODE" }
}
