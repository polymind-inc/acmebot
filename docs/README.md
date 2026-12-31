# Acmebot Docs

This directory contains the VitePress documentation site for Acmebot.

## Development

```bash
npm install
npm run dev
```

## Build

```bash
npm run build
```

## Deployment Links

Write links to `deploy/` templates against `master`. When the site is built from a release tag, the build replaces `master` with that tag. To check the result locally, set `GITHUB_REF_TYPE=tag` and `GITHUB_REF_NAME=<tag>` before building.
