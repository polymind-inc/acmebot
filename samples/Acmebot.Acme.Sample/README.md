# Acmebot.Acme.Sample

A console application that uses `Acmebot.Acme` to create an ACME account and order, respond to challenges, and download the issued certificate.

## Usage

Run from the repository root:

```shell
dotnet run --project samples/Acmebot.Acme.Sample -- --email admin@example.com --domain example.com --domain www.example.com --challenge dns-01 --output artifacts
```

## Options

- `--email`: Contact email address for the ACME account.
- `--domain`: Domain to include in the certificate. Repeat it to add more domains.
- `--challenge`: `dns-01` or `http-01`. Defaults to `dns-01`.
- `--directory`: ACME directory URL. Defaults to Let's Encrypt staging.
- `--output`: Output directory for keys and certificates. Defaults to `output`.
- `--poll-interval`: Polling interval in seconds. Defaults to `5`.

## Notes

- The sample does not publish challenge responses. Add the displayed value to DNS or your HTTP server, then press Enter.
- Certificates from the default staging directory are not publicly trusted. Set `--directory` explicitly for production.
