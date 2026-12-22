<h1 align="center">
  Acmebot for Microsoft Azure
</h1>
<p align="center">
  ACME SSL/TLS certificate automation for Microsoft Azure, built around DNS-01 validation and Azure Key Vault
  <br>
  (App Service / Container Apps / Application Gateway / Front Door / Web PubSub / Event Grid / others)
</p>
<p align="center">
  <a href="https://github.com/polymind-inc/acmebot/actions/workflows/ci.yml" rel="nofollow"><img src="https://github.com/polymind-inc/acmebot/actions/workflows/ci.yml/badge.svg" alt="CI" style="max-width: 100%;"></a>
  <a href="https://github.com/polymind-inc/acmebot/releases/latest" rel="nofollow"><img src="https://badgen.net/github/release/polymind-inc/acmebot" alt="Release" style="max-width: 100%;"></a>
  <a href="https://github.com/polymind-inc/acmebot/stargazers" rel="nofollow"><img src="https://badgen.net/github/stars/polymind-inc/acmebot" alt="Stargazers" style="max-width: 100%;"></a>
  <a href="https://github.com/polymind-inc/acmebot/network/members" rel="nofollow"><img src="https://badgen.net/github/forks/polymind-inc/acmebot" alt="Forks" style="max-width: 100%;"></a>
  <a href="https://github.com/polymind-inc/acmebot/blob/master/LICENSE"><img src="https://badgen.net/github/license/polymind-inc/acmebot" alt="License" style="max-width: 100%;"></a>
  <a href="https://registry.terraform.io/modules/polymind-inc/acmebot/azurerm/latest" rel="nofollow"><img src="https://badgen.net/badge/terraform/registry/5c4ee5" alt="Terraform" style="max-width: 100%;"></a>
  <br>
  <a href="https://github.com/polymind-inc/acmebot/commits/master" rel="nofollow"><img src="https://badgen.net/github/last-commit/polymind-inc/acmebot" alt="Last commit" style="max-width: 100%;"></a>
  <a href="https://acmebot.dev/guide/" rel="nofollow"><img src="https://badgen.net/badge/documentation/available/ff7733" alt="Documentation" style="max-width: 100%;"></a>
  <a href="https://github.com/polymind-inc/acmebot/discussions" rel="nofollow"><img src="https://badgen.net/badge/discussions/welcome/ff7733" alt="Discussions" style="max-width: 100%;"></a>
</p>

## Motivation

Acmebot helps Azure platform and operations teams automate ACME certificate issuance and renewal without building a dedicated certificate pipeline. It uses DNS-01 validation, stores private keys and issued certificates in Azure Key Vault, and exposes a dashboard and HTTP API for day-to-day operations.

Acmebot is designed for teams that need to:

- Store SSL/TLS certificates securely in Azure Key Vault
- Centralize certificates for multiple Azure services and domains
- Automate certificate fleets with per-certificate renewal state and predictable operational behavior
- Monitor certificate operations through Application Insights and webhooks
- Keep DNS provider credentials and Azure access scoped to the resources Acmebot manages

## Feature Support

- Issue certificates for zone apex names, wildcards, and SANs (multiple domains)
- Dedicated dashboard for certificate management
- ARI-aware renewal scheduling for each managed certificate, with CA-provided renewal windows, `Retry-After` timing, and an expiry-based fallback
- Independent renewal state and next-check timing per certificate, built for long-running certificate fleets
- Support for ACME v2 compliant Certification Authorities
  - [Let's Encrypt](https://letsencrypt.org/)
  - [GlobalSign](https://www.globalsign.com/) (Requires EAB Credentials)
  - [Google Trust Services](https://pki.goog/) (Requires EAB Credentials)
  - [SSL.com](https://www.ssl.com/guide/ssl-tls-certificate-issuance-and-revocation-with-acme/) (Requires EAB Credentials)
  - [ZeroSSL](https://zerossl.com/features/acme/) (Requires EAB Credentials)
- Certificates can be used with many Azure services
  - App Service (Web Apps / Functions / Containers)
  - Container Apps (Include custom DNS suffix)
  - Front Door (Standard / Premium)
  - Application Gateway v2
  - API Management
  - Web PubSub (Premium)
  - Event Grid Namespaces
  - SignalR Service (Premium)
  - Virtual Machine

## Deployment

Acmebot **v5 is generally available**. Deploy the latest release with a single click. The template provisions the required Function App ([Flex Consumption](https://learn.microsoft.com/en-us/azure/azure-functions/flex-consumption-plan)), Storage, Application Insights, Log Analytics, and optionally a new Key Vault.

The v5 deployment template supports the Azure public cloud only because Flex Consumption is not available in Azure China or Azure Government.

<a href="https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2FuiFormDefinition.json" target="_blank"><img src="https://aka.ms/deploytoazurebutton" /></a>

For detailed setup instructions and DNS provider configuration, see the [Getting Started](https://acmebot.dev/guide/getting-started.html) guide.

## Sponsors

[![ZEN Architects](docs/images/zenarchitects.png)](https://zenarchitects.co.jp)

Thank you for your support of our development. Interested in supporting the project? [Become a Sponsor](https://github.com/sponsors/shibayan)

## Thanks

- [Durable Functions](https://github.com/Azure/azure-functions-durable-extension) by @cgillum and contributors
- [DnsClient.NET](https://github.com/MichaCo/DnsClient.NET) by @MichaCo

## Commercial Support

Commercial support for Acmebot v5 is now available from Polymind Inc.

Commercial support is optional and intended for organizations running Acmebot in production. It can cover deployment planning, v4-to-v5 migration, Azure and DNS provider configuration, troubleshooting, and operational guidance.

Acmebot remains fully open source and free to use under the Apache License 2.0. Community questions and bug reports continue to be handled through GitHub Discussions and Issues.

To discuss commercial support, visit the [Polymind Acmebot support page](https://polymind.jp/acmebot) or see the [Support guide](https://acmebot.dev/guide/support.html).

## Community

- [Contributing Guide](CONTRIBUTING.md)
- [Support](SUPPORT.md)
- [Security Policy](SECURITY.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)

## License

This project is licensed under the [Apache License 2.0](https://github.com/polymind-inc/acmebot/blob/master/LICENSE)
