---
title: "Automate Application Gateway TLS Certificates with Key Vault"
description: "Issue and renew ACME certificates in Key Vault with Acmebot, connect them to Application Gateway v2 HTTPS listeners, and configure versionless rotation."
---

# Application Gateway TLS Certificates

Use Acmebot to issue and renew a certificate in Key Vault, then let Application Gateway v2 retrieve it for an HTTPS listener. Acmebot does not create listeners or change routing rules. See the [integration overview](../service-integration) for other consuming services.

## When to Use This Integration

This fits applications that already need Application Gateway for regional routing or a web application firewall and need ACME renewal, a particular CA, wildcard names, or a shared Key Vault certificate.

Application Gateway's Key Vault integration consumes certificates; it does not issue them. If your application can be served directly by App Service or Front Door and its native managed certificate meets your domain and CA requirements, that can remove the need to operate a separate issuer. Evaluate the service's current managed certificate limitations before choosing Acmebot.

## Prerequisites

- An Application Gateway **Standard_v2** or **WAF_v2** resource with a public frontend, a reachable backend, and an appropriate routing rule. Key Vault integration is limited to v2.
- A working [Acmebot deployment](../getting-started) with DNS-01 permissions for the certificate's names and write access to its configured Key Vault.
- An enabled Key Vault certificate with an **exportable, software-backed private key** and a PFX backing secret. HSM-backed keys cannot be used for this integration. Start with Acmebot's RSA 2048 default unless you have verified other requirements for your environment.
- A certificate SAN covering the public hostname. A wildcard such as `*.example.com` does not cover `example.com` or `a.b.example.com`. Use a production CA chain trusted by your clients.
- A **user-assigned managed identity** for Application Gateway. Its read access is separate from the Acmebot Function App's certificate issuance permissions. Only one managed identity can be attached to a gateway; check existing bindings before changing it.
- Permission to configure the gateway and assign the consuming identity access to Key Vault. The operator also needs access to certificate metadata for the PowerShell procedure below.
- DNS control for both ACME validation and routing the application hostname to the gateway. Creating `_acme-challenge` TXT records does not configure application routing.

The [Microsoft Key Vault integration guide](https://learn.microsoft.com/azure/application-gateway/key-vault-certs) describes these constraints and the current portal and PowerShell procedures.

## 1. Issue and Inspect the Certificate

Complete [Getting Started](../getting-started) through Key Vault verification. In Key Vault, inspect the current certificate's names, expiry, policy, and enabled state. Keep its certificate name stable across renewals.

Application Gateway needs the certificate's **backing secret URI**, with a `/secrets/` path. A `/certificates/` identifier refers to the public certificate object and is not the listener's secret reference. Do not download or paste the PFX or private key into deployment files.

## 2. Grant the Gateway Identity Read Access

Create or select a user-assigned identity and grant it access using the vault's existing permission model:

- **Azure RBAC:** assign **Key Vault Secrets User** on the certificate vault.
- **Vault access policy:** grant the gateway identity **Get** under **Secret permissions**, then save the policy.

The gateway needs only read access. Keep Acmebot's existing write permissions in place, and allow time for the role assignment to take effect.

Use a vault dedicated to the application or environment where practical. If a shared vault must expose only one certificate, you can assign the role on its backing secret instead; the operator then needs separate permission to find the certificate. See [Key Vault RBAC scope guidance](https://learn.microsoft.com/azure/key-vault/general/rbac-guide#best-practices-for-individual-keys-secrets-and-certificates-role-assignments).

If the vault restricts network access, also configure one of these:

- **Service endpoint:** enable the `Microsoft.KeyVault` service endpoint on the gateway subnet, allow that subnet in the vault, and allow trusted services through the vault firewall.
- **Private endpoint:** ensure private connectivity, and link the `privatelink.vaultcore.azure.net` private DNS zone to the gateway's virtual network, even if it uses custom DNS servers.

See [Key Vault firewall requirements](https://learn.microsoft.com/azure/application-gateway/key-vault-certs#verify-firewall-permissions-to-key-vault).

## 3. Add a Versionless Key Vault Reference

Choose the procedure that matches the vault's permission model.

### Azure RBAC

The Azure portal cannot create the first reference to a certificate in a vault that uses Azure RBAC. Create the reference with Azure PowerShell, Azure CLI, Bicep, or an ARM template, then select it on the listener in the portal.

The following Azure PowerShell example adds a certificate reference to an existing gateway. Before running it:

- Install the Az.Network, Az.ManagedServiceIdentity, and Az.KeyVault modules if needed.
- Sign in with `Connect-AzAccount` and select the subscription with `Set-AzContext`.
- Choose a certificate reference name that the gateway does not already use.

::: warning
The script sets the gateway's managed identity. If the gateway already uses an identity for other listeners, confirm that you select the same one.
:::

```powershell
$gatewayGroup = Read-Host 'Application Gateway resource group'
$gatewayName = Read-Host 'Application Gateway name'
$identityGroup = Read-Host 'User-assigned identity resource group'
$identityName = Read-Host 'User-assigned identity name'
$vaultName = Read-Host 'Key Vault name'
$certificateName = Read-Host 'Key Vault certificate name'
$referenceName = Read-Host 'New gateway certificate reference name'

$gateway = Get-AzApplicationGateway -ResourceGroupName $gatewayGroup -Name $gatewayName
$identity = Get-AzUserAssignedIdentity -ResourceGroupName $identityGroup -Name $identityName
$certificate = Get-AzKeyVaultCertificate -VaultName $vaultName -Name $certificateName
$secretId = $certificate.SecretId
$versionlessSecretId = $secretId.Substring(0, $secretId.LastIndexOf('/') + 1)

Set-AzApplicationGatewayIdentity -ApplicationGateway $gateway -UserAssignedIdentityId $identity.Id | Out-Null
Add-AzApplicationGatewaySslCertificate -ApplicationGateway $gateway -Name $referenceName -KeyVaultSecretId $versionlessSecretId | Out-Null
Set-AzApplicationGateway -ApplicationGateway $gateway | Out-Null
```

The reference must end at `/secrets/<certificate-name>/`, with no version segment, so that Application Gateway picks up renewed versions. For the full procedure, see [Configure TLS termination using Azure PowerShell](https://learn.microsoft.com/azure/application-gateway/configure-keyvault-ps).

### Vault Access Policy

You can create the reference in the Azure portal:

1. Open **Listeners**, then add or edit a listener.
2. Set **Protocol** to **HTTPS**.
3. Under **Choose a certificate**, select **Create new**, then **Choose a certificate from Key Vault**.
4. Enter the certificate reference name, then select the managed identity, vault, and certificate.
5. Verify that the resulting reference has no version.

## 4. Bind the HTTPS Listener and Route Traffic

1. In the gateway's **Listeners**, add or edit the intended listener. Select the public frontend, HTTPS, and port 443.
2. For a hostname-based listener, configure the custom hostname and SNI settings appropriate to your routing design. The hostname must be covered by the certificate.
3. Under **Choose a certificate**, select the gateway certificate reference added above. Save the listener.
4. Associate the listener with a request routing rule and the intended backend pool and backend settings. This guide configures client-to-gateway TLS; backend HTTPS and backend certificate validation are separate settings.
5. Create or update the hostname's public DNS A record to the gateway's static public frontend IP address. Check for an old CNAME or proxy that sends traffic elsewhere. For an existing production hostname, prepare and validate the listener and routing configuration before changing DNS.

## 5. Understand Rotation

After Acmebot renews the certificate under the same name, Application Gateway checks Key Vault every **four hours** and installs the new version on its instances. A reference that includes a version keeps using that version, and a manually uploaded PFX is never updated.

A gateway configuration change also triggers a Key Vault check. Review such a change as you would any production update.

The four-hour interval is not a guaranteed rollout time. Permissions, networking, certificate validity, and gateway provisioning must all succeed. See [supported certificates and rotation](https://learn.microsoft.com/azure/application-gateway/key-vault-certs#supported-certificates).

## 6. Verify the Public HTTPS Endpoint

From a client outside the gateway's network, open the custom HTTPS URL and inspect its certificate. Confirm the application response, hostname, trusted chain, and expiry. Compare the served leaf certificate's thumbprint or serial number with the current Key Vault certificate, both after setup and after a renewal has propagated.

With OpenSSL installed, replace `app.example.com` with your hostname and run:

```bash
openssl s_client -connect app.example.com:443 -servername app.example.com -verify_hostname app.example.com -verify_return_error -showcerts </dev/null
openssl s_client -connect app.example.com:443 -servername app.example.com </dev/null 2>/dev/null | openssl x509 -noout -subject -issuer -dates -serial -fingerprint -sha1
```

These examples use a POSIX shell, such as Bash or WSL, and OpenSSL's configured trusted CA store. The first command must complete certificate verification successfully; the second prints leaf metadata for comparison with the Key Vault thumbprint (ignore colon separators). SHA-1 here identifies the certificate; it is not a recommendation for certificate signatures. Do not disable verification to make a staging or mismatched certificate pass.

## Troubleshooting

| Symptom | Check and action |
| --- | --- |
| Key Vault is current but the old certificate is served | Confirm DNS reaches this gateway, the intended SNI listener uses this reference, and the reference is versionless. Allow for the polling interval and check gateway provisioning status. |
| Listener fails or becomes disabled | Check the user-assigned identity's secret read permission, role propagation, vault firewall/private DNS, enabled secret version, and exportable PFX. Revoking vault access can disable the listener. Inspect Azure Advisor and Resource Health. |
| The Azure portal cannot select the certificate | For a vault that uses Azure RBAC, create the reference with PowerShell, Azure CLI, Bicep, or an ARM template first. Check the operator's permissions separately from the gateway identity. |
| New versions never appear | Inspect the secret URI for a trailing version; do not use a `/certificates/` URI or an uploaded PFX when expecting automatic rotation. |
| Hostname or chain verification fails | Check SAN coverage, SNI hostname, DNS destination, and the CA chain. A wildcard covers one label only. Do not confuse the backend certificate with the public listener certificate. |

Use Microsoft's [common Key Vault errors](https://learn.microsoft.com/azure/application-gateway/application-gateway-key-vault-common-errors) and [disabled listener guidance](https://learn.microsoft.com/azure/application-gateway/disabled-listeners) for diagnosis. Monitor renewal through your own deployment's Application Insights and monitor the public endpoint separately; Key Vault success alone does not prove a successful TLS rollout.
