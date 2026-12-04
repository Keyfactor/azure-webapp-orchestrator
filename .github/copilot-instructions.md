# Copilot Instructions

## Project Guidelines
- Azure App Service has eventual consistency between ARM control-plane binding updates (HostNameSslState PATCH) and the data-plane front-end instances actually serving the new TLS certificate; there is no ARM readiness API for this, so verification must be done via a live TLS probe with retry/backoff.