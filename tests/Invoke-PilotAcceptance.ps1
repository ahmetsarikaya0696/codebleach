#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Prepare','Verify','Rehearse')]
    [string]$Mode = 'Verify'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:VSTEST_TELEMETRY_OPTEDIN = "0"
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = "true"
$strict = $Mode -eq 'Verify'
function Assert-PilotIsolation {
    if ($strict -and (-not $IsWindows -or [Net.NetworkInformation.NetworkInterface]::GetIsNetworkAvailable())) {
        throw 'A disconnected Windows VM is required for acceptance.'
    }
}
function Invoke-PilotDotNet {
    Assert-PilotIsolation
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed ($LASTEXITCODE)" }
}
function Assert-PilotResults([string]$Path) {
    [xml]$trx = Get-Content -LiteralPath $Path -Raw
    $rows = @($trx.TestRun.Results.UnitTestResult)
    $required = @('InstalledToolCompletesLocalWindowsPilot','VaultNeverFallsBackToPlaintext',
        'RoundTripChecksBytesIncludingBomCrLfAndUnicode','ConflictsStopBeforeWriting',
        'CancellationAfterVerificationDoesNotPublish','BuildsWithOnlyTheRepackedDirectAndTransitivePackages',
        'UnsupportedPackageCannotLeaveAPartialTree','ExportPreservesPublicReferenceAndDoesNotCopyArchive',
        'DiamondExportsOneSharedArchiveAndKeepsItsNuGetOrgDependency','EveryProjectMustProveTheOriginOfItsRestoredVersion',
        'KeepsSafeAttributesAndRewritesOptionalStringDefaults','SolutionReviewRestoresOnlySourceEditsToSeparateWorktree',
        'SolutionExportReplacesSettingsBeforeMaskingAndHonorsReviewedStubs',
        'NestedLedgerPathsResolveToTheNativeEnumeratedFile','NestedReviewWithMixedSolutionSeparatorsSurvivesTheFinalAudit',
        'OnlyExplicitReviewStubsTheNestedSourceFlaggedByGitleaks','GitleaksFindingInProjectBlocksTheEntireReviewCopy',
        'FinalAuditRequiresConsistentScannerExitAndKnownCanonicalFiles','FinalAuditRejectsTamperingEvenWhenFileCountIsUnchanged',
        'LargeSnapshotRoundTripPreservesSourceAndConcurrentEdits','SnapshotAcceptsIgnoredFilesThatPreventProtectedGitExport',
        'SnapshotConflictsOnSameLineAndRejectsStaleApply','SnapshotPreservesMappedHostsOnOtherLines',
        'WrongUsbCopyIsRejectedEvenWhenAllSourceAndPackageNamesMatch',
        'SnapshotReviewIsPrivateAndLeavesReadOnlyOriginalUntouched',
        'ReturnedSecretsRejectBothPreviewAndApprovalWithoutExposingValues',
        'SnapshotRejectsDuplicatePlaceholdersWithDifferentEndings',
        'ValueRestoreThroughActualSnapshotPlanKeepsUnrelatedLocalEdits',
        'ReadinessCountsGeneratedAndLockedFilesWithoutExposingSource',
        'ReadinessModesMatchTheCombinedUsbRehearsal',
        'RegistrationPreservesConfigurationLookupsAndMaskedTypeReferences',
        'SnapshotAllowsOnlyProvenPackageChangesInScrubbedProjects',
        'RazorScansAndReplacesEscapedConstantEndpointSums',
        'RazorFrameworkOffsetsCannotExemptOtherMatches',
        'CrossFileAliasesAreCodeButIdenticalTextInLiteralsStillBlocks',
        'SolutionSemanticExportAndImportKeepCrossFileConstantsPrivate',
        'SemanticInventoryRebindsAfterStubbedTypeDeclarations',
        'RazorInjectionUsesCrossFileTypeProofWithoutExemptingMarkup',
        'TrustedJwtConstructorPreservesRuntimeTokenCreation',
        'BoundUriConstructorWithKindMasksTheWholeAddress',
        'ExistingEmptyStringsDoNotPreventOrdinalValueRestoration')
    foreach ($name in $required) {
        $hits = @($rows | Where-Object { $_.testName.EndsWith(".$name") })
        if ($hits.Count -ne 1) { throw "Missing or duplicate result for $name" }
        if (-not $strict -and -not $IsWindows -and $name -eq $required[0] -and $hits[0].outcome -eq 'NotExecuted') { continue }
        if ($hits[0].outcome -ne 'Passed') { throw "Required test did not pass ($name)" }
    }
    foreach ($row in $rows) {
        if ($row.outcome -eq 'Passed') { continue }
        if (-not $strict -and -not $IsWindows -and $row.testName.EndsWith(".$($required[0])") -and $row.outcome -eq 'NotExecuted') { continue }
        throw "Pilot test did not pass ($($row.testName))"
    }
}

Assert-PilotIsolation
$priorTool = $env:CODEBLEACH_TOOL
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Git checkout required' }
    $changes = git status --porcelain
    if ($LASTEXITCODE -or ($strict -and $changes)) { throw 'Use a clean checkout' }
    if ($Mode -eq 'Prepare') {
        Invoke-PilotDotNet restore CodeBleach.slnx '-m:1'
        Invoke-PilotDotNet restore tests/pilot/Pilot.slnx '-m:1'
        Invoke-PilotDotNet restore tests/PilotValidation '-m:1'
        Write-Host 'Cache prepared. Disconnect the VM before verification.'
        return
    }
    foreach ($exe in @($env:CODEBLEACH_GITLEAKS,$env:CODEBLEACH_BROWSER)) {
        if (-not $exe -or -not [IO.Path]::IsPathFullyQualified($exe) -or -not [IO.File]::Exists($exe)) {
            throw 'Provide absolute paths for CODEBLEACH_BROWSER and CODEBLEACH_GITLEAKS.'
        }
    }
    $lab = Join-Path ([IO.Path]::GetTempPath()) ("cb-proof-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $lab | Out-Null
    Write-Host "Local test results in $lab"
    $config = Join-Path $lab 'offline.config'
    '<configuration><packageSources><clear /></packageSources></configuration>' | Set-Content $config -Encoding utf8
    $version = '2.5.0-pilot.26'
    Invoke-PilotDotNet build CodeBleach.slnx --no-restore -c Release '-m:1'
    Invoke-PilotDotNet build tests/PilotValidation --no-restore -c Release '-m:1'
    Invoke-PilotDotNet pack src/CodeBleach --no-build -c Release -o "$lab/packages" "-p:PackageVersion=$version" '-m:1'
    Invoke-PilotDotNet tool install CodeBleach --version $version --tool-path "$lab/tool" --configfile $config --add-source "$lab/packages" --no-http-cache
    $tool = if ($IsWindows) { 'codebleach.exe' } else { 'codebleach' }
    $env:CODEBLEACH_TOOL = (Get-Item -LiteralPath "$lab/tool/$tool").FullName
    Invoke-PilotDotNet test tests/CodeBleach.IntegrationTests --no-build -c Release '-m:1' --filter 'FullyQualifiedName~Pilot|FullyQualifiedName~Solution|FullyQualifiedName~PackageMetadataTests' --results-directory $lab --logger 'trx;LogFileName=pilot.trx'
    Assert-PilotResults "$lab/pilot.trx"
    if ($IsWindows) {
        Assert-PilotIsolation
        & "$PSScriptRoot/Prova.ps1" -ToolPath $env:CODEBLEACH_TOOL
        if ($LASTEXITCODE) { throw 'Installed snapshot probe failed' }
    }
    $runner = 'tests/PilotValidation/bin/Release/net10.0/PilotValidation.dll'
    if ($strict) { Invoke-PilotDotNet $runner } else { Invoke-PilotDotNet $runner --rehearsal }
    Assert-PilotIsolation
    $finalHead = git rev-parse HEAD
    if ($LASTEXITCODE -or $finalHead -ne $commit) { throw 'HEAD changed during verification' }
    $finalChanges = git status --porcelain
    if ($LASTEXITCODE -or ($strict -and $finalChanges)) { throw 'Checkout changed during verification' }
    [ordered]@{
        mode = $Mode
        commit = $commit
        dirty = [bool]$finalChanges
        package = $version
        packageSha256 = (Get-FileHash -LiteralPath "$lab/packages/CodeBleach.$version.nupkg").Hash
        windowsAcceptance = $strict
        corporatePilot = 'pending'
        releaseApproved = $false
    } | ConvertTo-Json | Set-Content "$lab/evidence.json" -Encoding utf8
}
finally {
    $env:CODEBLEACH_TOOL = $priorTool
    Pop-Location
}
