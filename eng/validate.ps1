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
    $schemaUri = 'https://schema.management.azure.com/schemas/2021-09-09/uiFormDefinition.schema.json'
    $schema = (Invoke-WebRequest -Uri $schemaUri -TimeoutSec 30 -MaximumRetryCount 2).Content
    $output = New-TemporaryFile
    try {
        foreach ($directory in 'deploy', 'deploy/update', 'deploy/migrate') {
            $form = "$directory/uiFormDefinition.json"
            if (!(Test-Json -Json (Get-Content -Raw -LiteralPath $form) -Schema $schema)) {
                throw "$form does not match $schemaUri"
            }

            $template = "$directory/azuredeploy"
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

    # The portal displays nested subnet name expressions literally, even when the schema accepts them.
    $form = Get-Content -Raw deploy/uiFormDefinition.json | ConvertFrom-Json
    $pickers = $form.view.properties.steps.elements | Where-Object type -eq 'Microsoft.Network.VirtualNetworkCombo'
    foreach ($picker in $pickers) {
        foreach ($subnet in $picker.subnets.PSObject.Properties.Value) {
            if ($subnet.defaultValue.name -match '^\s*\[') {
                throw 'Use a literal subnet name in VirtualNetworkCombo.'
            }
        }
    }

    $deployment = Get-Content -Raw deploy/azuredeploy.json | ConvertFrom-Json
    $resources = $deployment.resources
    $networkResources = $resources.createNetwork.properties.template.resources
    if ($null -eq $networkResources.network.'@options'.onlyIfNotExists -or
        $null -eq $networkResources.subnet.'@options'.onlyIfNotExists -or
        'network' -notin $networkResources.subnet.dependsOn) {
        throw 'Create the network before the subnet and preserve both on redeployment.'
    }
    $subnetType = 'Microsoft.Network/virtualNetworks/subnets'
    $subnetModules = $resources.PSObject.Properties | Where-Object {
        $_.Value.type -eq 'Microsoft.Resources/deployments' -and
        $subnetType -in $_.Value.properties.template.resources.PSObject.Properties.Value.type
    }
    if ($resources.createNetwork.condition -ne "[and(variables('integrateSubnet'), not(empty(parameters('newSubnetAddressPrefix'))))]" -or
        $subnetType -in $resources.PSObject.Properties.Value.type -or
        @($subnetModules).Count -ne 1 -or $subnetModules.Name -ne 'createNetwork') {
        throw 'Only configure a subnet when creating it.'
    }
    if ('createNetwork' -notin $resources.storageAccount.dependsOn -or
        'storageAccount' -notin $resources.functionApp.dependsOn) {
        throw 'Configure the integration subnet before creating storage and the Function App.'
    }

    # OneDeploy must wait for every resource the standard template provisions.
    $pending = [System.Collections.Generic.Stack[string]]::new()
    $pending.Push('functionAppDeploy')
    $visited = [System.Collections.Generic.HashSet[string]]::new()
    while ($pending.Count -gt 0) {
        $name = $pending.Pop()
        if ($visited.Add($name)) {
            foreach ($dependency in $resources.$name.dependsOn) {
                $pending.Push($dependency)
            }
        }
    }
    foreach ($resource in $resources.PSObject.Properties) {
        if (!$resource.Value.existing -and !$visited.Contains($resource.Name)) {
            throw "OneDeploy must wait for $($resource.Name)."
        }
    }

    $acl = $deployment.variables.restrictedStorageAcls
    if ($resources.storageAccount.properties.networkAcls -ne "[if(variables('integrateSubnet'), variables('restrictedStorageAcls'), null())]" -or
        $acl.defaultAction -ne 'Deny' -or $acl.bypass -ne 'None' -or $acl.virtualNetworkRules.Count -ne 1 -or
        $acl.virtualNetworkRules[0].id -ne "[parameters('virtualNetworkSubnetId')]" -or
        $acl.virtualNetworkRules[0].action -ne 'Allow') {
        throw 'Restricted storage must allow only the integration subnet.'
    }
    foreach ($rule in 'ipRules', 'ipv6Rules', 'resourceAccessRules') {
        if ($acl.$rule -isnot [array] -or $acl.$rule.Count -ne 0) {
            throw "Restricted storage must explicitly clear $rule."
        }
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
