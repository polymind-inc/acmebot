#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'All', 'Backend', 'Dashboard', 'Docs', 'Bicep')]
    [string] $Scope = 'Auto',
    [string] $Base = 'origin/master',
    [switch] $List
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$allScopes = 'Backend', 'Dashboard', 'Docs', 'Bicep'

function Get-ValidationScopes {
    if ($Scope -eq 'All') { return $allScopes }
    if ($Scope -ne 'Auto') { return $Scope }

    try {
        $ancestor = git merge-base HEAD $Base
        $paths = @(
            git diff --name-only --no-renames $ancestor HEAD --
            git diff --name-only --no-renames --cached HEAD --
            git diff --name-only --no-renames --
            git ls-files --others --exclude-standard
        )
    }
    catch {
        Write-Warning "Cannot determine changes against $Base. Running all checks. $_"
        return $allScopes
    }

    if (!$paths) { return $allScopes }
    foreach ($path in $paths) {
        switch -Wildcard ($path) {
            'src/Acmebot.App/ClientApp/*' { 'Dashboard'; break }
            'src/*' { 'Backend'; break }
            'tests/*' { 'Backend'; break }
            'samples/*' { 'Backend'; break }
            'docs/*' { 'Docs'; break }
            'deploy/*' { 'Bicep'; break }
            default { return $allScopes }
        }
    }
}

function Test-DeploymentTemplates {
    $output = New-TemporaryFile
    try {
        foreach ($template in 'deploy/azuredeploy', 'deploy/update/azuredeploy', 'deploy/migrate/azuredeploy') {
            az bicep build -f "$template.bicep" --outfile $output.FullName
            $expected = Get-Content -Raw -LiteralPath "$template.json"
            $actual = Get-Content -Raw -LiteralPath $output.FullName
            if ($actual.Replace("`r`n", "`n") -cne $expected.Replace("`r`n", "`n")) {
                throw "$template.json is stale. Regenerate it with az bicep build -f $template.bicep"
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $output.FullName
    }

    $resources = (Get-Content -Raw deploy/azuredeploy.json | ConvertFrom-Json).resources
    if ('functionApp' -notin $resources.storageEndpoint.dependsOn -or
        'storageEndpoint' -notin $resources.storageFirewall.dependsOn -or
        'storageFirewall' -notin $resources.functionAppDeploy.dependsOn) {
        throw 'Deploy VNet integration, Storage endpoint, storage firewall, and OneDeploy in that order.'
    }

    foreach ($case in Get-ChildItem -Path deploy/tests -Recurse -Filter *.bicepparam) {
        az bicep snapshot -f $case.FullName --mode Validate
    }
}

Push-Location "$PSScriptRoot/.."
try {
    $selected = Get-ValidationScopes
    foreach ($name in $allScopes) {
        if ($name -notin $selected) {
            Write-Host "Skip $name (outside $Scope selection)"
            continue
        }
        if ($List) { Write-Output $name; continue }

        Write-Host "Running $name"
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        switch ($name) {
            Backend {
                dotnet restore ./Acmebot.slnx
                dotnet format --verify-no-changes --verbosity detailed --no-restore ./Acmebot.slnx
                dotnet build -c Release --no-restore ./Acmebot.slnx
                dotnet test -c Release --no-build --no-restore ./Acmebot.slnx
            }
            Dashboard {
                npm --prefix ./src/Acmebot.App/ClientApp ci
                npm --prefix ./src/Acmebot.App/ClientApp run lint
                npm --prefix ./src/Acmebot.App/ClientApp test
                npm --prefix ./src/Acmebot.App/ClientApp run build
            }
            Docs {
                npm --prefix ./docs ci
                npm --prefix ./docs run build
            }
            Bicep { Test-DeploymentTemplates }
        }
        Write-Host "Passed $name in $($timer.Elapsed)"
    }
}
finally {
    Pop-Location
}
