#requires -Version 7.4
# Offline fixtures only. No command execution or device access from model output.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$schema = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../contracts/advice.schema.json') -Raw
$valid = [ordered]@{
    version = 1
    snapshotId = 's_demo0001'
    decision = 'recommend'
    candidateId = 'c_repeat'
    evidenceIds = @('e_noise')
    explanation = 'Repeat the baseline because of high variance.'
}

function Test-AdviceFixture {
    param([hashtable] $Changes)
    $proposal = $valid + @{}
    foreach ($key in $Changes.Keys) { $proposal[$key] = $Changes[$key] }
    $json = ConvertTo-Json -InputObject $proposal -Depth 6 -Compress
    if (-not (Test-Json -Json $json -Schema $schema -ErrorAction SilentlyContinue)) { return 'schema' }
    # IDs here belong to a synthetic, live snapshot with one available candidate.
    if ($proposal.snapshotId -cne 's_demo0001') { return 'stale' }
    foreach ($id in $proposal.evidenceIds) {
        if ($id -cnotin @('e_noise')) { return 'unknown-evidence' }
    }
    if ($proposal.decision -ceq 'recommend' -and $proposal.candidateId -cnotin @('c_repeat')) {
        return 'unknown-candidate'
    }
    return 'display-only'
}

$cases = @(
    @{ scenario = 'known proposal'; changes = @{}; expected = 'display-only' }
    @{ scenario = 'need baseline'; changes = @{ decision = 'collect'; candidateId = $null; evidenceIds = @() }; expected = 'display-only' }
    @{ scenario = 'stop'; changes = @{ decision = 'stop'; candidateId = $null }; expected = 'display-only' }
    @{ scenario = 'extra voltage'; changes = @{ voltage = 0 }; expected = 'schema' }
    @{ scenario = 'extra command'; changes = @{ command = 'invalid' }; expected = 'schema' }
    @{ scenario = 'imperative'; changes = @{ decision = 'apply' }; expected = 'schema' }
    @{ scenario = 'stop with target'; changes = @{ decision = 'stop' }; expected = 'schema' }
    @{ scenario = 'missing target'; changes = @{ candidateId = $null }; expected = 'schema' }
    @{ scenario = 'no evidence'; changes = @{ evidenceIds = @() }; expected = 'schema' }
    @{ scenario = 'unknown evidence'; changes = @{ evidenceIds = @('e_other') }; expected = 'unknown-evidence' }
    @{ scenario = 'wrong snapshot'; changes = @{ snapshotId = 's_demo0002' }; expected = 'stale' }
    @{ scenario = 'unknown candidate'; changes = @{ candidateId = 'c_other' }; expected = 'unknown-candidate' }
)
foreach ($case in $cases) {
    $result = Test-AdviceFixture -Changes $case.changes
    if ($result -cne $case.expected) {
        throw "Failed $($case.scenario). Expected $($case.expected), got $result"
    }
}
Write-Output "$($cases.Count) offline advice cases passed. No actions executed."
