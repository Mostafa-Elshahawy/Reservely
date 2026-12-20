#Requires -Version 7.2
[CmdletBinding()]
param(
    [uri]$Management = $env:MESSAGING_TEST_MANAGEMENT,
    [string]$Vhost = ($env:MESSAGING_TEST_VHOST ?? '/reservely')
)

$ErrorActionPreference = 'Stop'
if (!$Management -or !$Vhost -or !$env:RABBITMQ_DEFAULT_USER -or !$env:RABBITMQ_DEFAULT_PASS) {
    throw 'Set the management endpoint, vhost and provisioning credentials.'
}
if ($Management.Scheme -ne 'https' -and
    ($Management.Scheme -ne 'http' -or $Management.Host -notin @('localhost','127.0.0.1','rabbitmq'))) {
    throw 'Management requires HTTPS outside development and CI.'
}
if ($Management.UserInfo -or $Management.Query -or $Management.Fragment -or $Management.AbsolutePath -ne '/') {
    throw 'Provide only a management origin.'
}

$auth = [Text.Encoding]::UTF8.GetBytes("${env:RABBITMQ_DEFAULT_USER}:$env:RABBITMQ_DEFAULT_PASS")
$headers = @{ Authorization = "Basic $([Convert]::ToBase64String($auth))" }
$encoded = [uri]::EscapeDataString($Vhost)
$manifest = Get-Content -LiteralPath "$PSScriptRoot/definitions.json" -Raw | ConvertFrom-Json

function Get-BrokerResource([string]$Path) {
    Invoke-RestMethod -Uri "$($Management.AbsoluteUri)api/$Path" -Headers $headers -TimeoutSec 10 -MaximumRedirection 0
}

function Assert-BrokerFields($Actual, $Expected, [string]$Label) {
    $fields = @($Expected.PSObject.Properties | ForEach-Object Name)
    if ($null -eq $Actual -or @($Actual.PSObject.Properties | ForEach-Object Name).Count -ne $fields.Count) {
        throw "Unexpected fields on $Label."
    }
    foreach ($key in $fields) {
        if ($Actual.$key -cne $Expected.$key) { throw "Incorrect $key on $Label." }
    }
}

function Assert-BrokerTopology {
    $exchanges = Get-BrokerResource "exchanges/$encoded"
    foreach ($exchange in $manifest.exchanges) {
        $actual = @($exchanges | Where-Object name -CEQ $exchange.name)
        if ($actual.Count -ne 1 -or $actual[0].type -cne 'direct' -or !$actual[0].durable -or
            $actual[0].auto_delete -or $actual[0].internal -or $actual[0].policy) {
            throw "Incorrect exchange $($exchange.name)."
        }
        Assert-BrokerFields $actual[0].arguments $exchange.arguments $exchange.name
    }

    $bindings = @(Get-BrokerResource "bindings/$encoded" | ForEach-Object { $_ } | Where-Object source)
    if ($bindings.Count -ne $manifest.bindings.Count) { throw 'Unexpected binding count.' }
    foreach ($binding in $manifest.bindings) {
        $matchesForKey = @($bindings | Where-Object {
            $_.source -ceq $binding.source -and $_.routing_key -ceq $binding.routing_key -and
            $_.destination_type -ceq 'queue' -and $_.destination -ceq $binding.destination
        })
        if ($matchesForKey.Count -ne 1) { throw "Incorrect binding for $($binding.routing_key)." }
        Assert-BrokerFields $matchesForKey[0].arguments $binding.arguments $binding.routing_key
    }

    $queues = Get-BrokerResource "queues/$encoded"
    if ($queues.Count -ne $manifest.queues.Count) { throw 'Unexpected queue count.' }
    foreach ($queue in $manifest.queues) {
        $name = $queue.name
        $actual = Get-BrokerResource "queues/$encoded/$name"
        if ($actual.type -cne 'quorum' -or !$actual.durable -or $actual.auto_delete -or
            $actual.exclusive -or $actual.operator_policy -or $actual.state -cne 'running') {
            throw "Incorrect quorum queue $name."
        }
        Assert-BrokerFields $actual.arguments $queue.arguments $name
        $policy = $manifest.policies | Where-Object { $name -cmatch $_.pattern }
        if (!$policy -or $actual.policy -cne $policy.name) { throw "Missing policy on $name." }
        Assert-BrokerFields $actual.effective_policy_definition $policy.definition "$name policy"
    }
    $readers = @{}
    if ($env:SEARCH_AMQP_PASSWORD -or $env:SEARCH_QUARANTINE_PASSWORD) {
        $readers.search_reader = '^search\.flights\.v1$'
        $readers.search_quarantine = '^search\.flights\.v1\.dead$'
    }
    if ($env:NOTIFICATION_AMQP_PASSWORD) {
        $readers.notification_reader = '^notification\.reservations\.v1$'
    }
    foreach ($user in $readers.Keys) {
        $grant = Get-BrokerResource "permissions/$encoded/$user"
        $identity = Get-BrokerResource "users/$user"
        if ($grant.configure -cne '^$' -or $grant.read -cne $readers[$user] -or
            $grant.write -cne '^$' -or $identity.tags.Count -ne 0) {
            throw "Unexpected reader permissions for $user."
        }
    }
    foreach ($user in 'inventory_publisher','reservation_publisher') {
        $grant = Get-BrokerResource "permissions/$encoded/$user"
        if ($grant.configure -cne '^$' -or $grant.read -cne '^$' -or $grant.write -cne '^reservely\.events$') {
            throw "Unexpected publisher permissions for $user."
        }
    }
}

# Allow the management statistics database time to reflect a fresh import.
for ($attempt = 1; $attempt -le 15; $attempt++) {
    try {
        Assert-BrokerTopology
        Write-Output 'Verified exchanges, bindings, quorum queues, effective policies and service grants.'
        break
    }
    catch {
        if ($attempt -eq 15) { throw }
        Start-Sleep -Seconds 2
    }
}
