# Third-Party Dependencies

Every external package and tool used by LabSoft must use an approved open-source licence (`MIT`, `Apache-2.0`, `BSD`, `ISC`, `PostgreSQL`, or `LGPL` used unmodified as a library). No commercial, licence-key, or revenue-gated dependencies are permitted.

## Backend (.NET 10, pinned in `backend/Directory.Packages.props`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `BouncyCastle.Cryptography` | `2.7.0` | MIT | Cryptography used by MimeKit |
| `ClosedXML` | `0.105.1` | MIT | XLSX report exports |
| `ClosedXML.Parser` | `2.0.0` | MIT | ClosedXML formula parsing |
| `Dapper` | `2.0.123` | Apache-2.0 | PostgreSQL access used by Hangfire.PostgreSql |
| `Dapper.AOT` | `1.0.48` | Apache-2.0 | Dapper support used by Hangfire.PostgreSql |
| `DocumentFormat.OpenXml` | `3.1.1` | MIT | Open XML documents used by ClosedXML |
| `DocumentFormat.OpenXml.Framework` | `3.1.1` | MIT | Open XML support used by ClosedXML |
| `EFCore.NamingConventions` | `10.0.1` | MIT | PostgreSQL snake_case naming conventions for EF Core |
| `ExcelNumberFormat` | `1.1.0` | MIT | Number formatting used by ClosedXML |
| `FsCheck` | `3.3.2` | BSD-3-Clause | Property-based test engine (transitive dependency of `FsCheck.Xunit`) |
| `FsCheck.Xunit` | `3.3.2` | BSD-3-Clause | Property-based domain tests using FsCheck |
| `FSharp.Core` | `5.0.2` | MIT | F# runtime library (transitive dependency of FsCheck) |
| `Hangfire.AspNetCore` | `1.8.25` | LGPL-3.0-or-later | ASP.NET Core job integration, used unmodified as a library |
| `Hangfire.Core` | `1.8.25` | LGPL-3.0-or-later | Background job engine, used unmodified as a library |
| `Hangfire.NetCore` | `1.8.25` | LGPL-3.0-or-later | .NET job integration, used unmodified as a library |
| `Hangfire.PostgreSql` | `1.21.1` | LGPL-3.0 | PostgreSQL job storage, used unmodified as a library |
| `MailKit` | `4.18.2` | MIT | SMTP relay client |
| `Microsoft.AspNetCore.OpenApi` | `10.0.14` | MIT | Built-in ASP.NET Core OpenAPI document generation |
| `Microsoft.AspNetCore.Mvc.Testing` | `10.0.14` | MIT | In-process `WebApplicationFactory` host for API tests |
| `Microsoft.Bcl.Cryptography` | `10.0.16` | MIT | Cryptography compatibility support |
| `Microsoft.EntityFrameworkCore.Design` | `10.0.15` | MIT | EF Core migration design-time support |
| `Microsoft.IdentityModel.Protocols.OpenIdConnect` | `8.19.2` | MIT | Google OpenID Connect discovery and ID-token validation |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | MIT | .NET test platform runner host |
| `MimeKit` | `4.18.2` | MIT | MIME message construction for MailKit |
| `Newtonsoft.Json` | `13.0.4` | MIT | JSON serialization used by Hangfire; pinned to avoid vulnerable older versions |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.4` | PostgreSQL | Entity Framework Core provider for PostgreSQL |
| `PDFsharp` | `6.2.4` | MIT | Vector PDF generation for labels and reports. PDFsharp must stay on 6.2.x: 6.5.0 and later are AGPL-3.0. Never upgrade without checking the licence. |
| `PdfPig` | `0.1.16` | Apache-2.0 | PDF parsing and verification in tests |
| `RBush.Signed` | `4.0.0` | MIT | Spatial indexing used by ClosedXML |
| `SixLabors.Fonts` | `1.0.0` | Apache-2.0 | Font measurements used by ClosedXML |
| `System.IO.Packaging` | `8.0.1` | MIT | Open XML packaging support |
| `System.Security.Cryptography.Pkcs` | `10.0.13` | MIT | PKCS support used by MimeKit |
| `Testcontainers.PostgreSql` | `4.17.0` | MIT | PostgreSQL 18 containers for integration tests |
| `xunit` | `2.9.3` | Apache-2.0 | Unit, integration, and API test framework |
| `xunit.runner.visualstudio` | `3.1.4` | Apache-2.0 | xUnit VSTest adapter for `dotnet test` |
| `ZXing.Net` | `0.16.11` | Apache-2.0 | QR and Code-128 encoding/decoding via `BitMatrix` |
| `coverlet.collector` | `6.0.4` | MIT | Code coverage collector |

## Embedded Fonts (`backend/src/LabSoft.Infrastructure/Labels/Fonts/`)

| Asset | Version / Source | Licence | Purpose |
| --- | --- | --- | --- |
| `Roboto-Regular.ttf`, `Roboto-Bold.ttf` | `googlefonts/roboto` (`src/hinted`) | Apache-2.0 | Embedded open font for PDFsharp label rendering (no system fonts in containers) |

## Frontend (Node / npm, locked in `frontend/package-lock.json`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `react` | `19.3.1` | MIT | UI component library |
| `react-dom` | `19.3.1` | MIT | React DOM renderer |
| `react-router-dom` | `7.18.7` | MIT | Client-side routing and route guards |
| `@tanstack/react-query` | `5.108.7` | MIT | Server state and `/api/me` query cache |
| `vite` | `6.4.6` | MIT | Frontend build tool and dev server |
| `@vitejs/plugin-react` | `4.7.0` | MIT | React Fast Refresh and JSX transform for Vite |
| `typescript` | `5.9.3` | Apache-2.0 | Static type checking |
| `@types/react` | `19.3.3` | MIT | TypeScript definitions for React |
| `@types/react-dom` | `19.3.0` | MIT | TypeScript definitions for React DOM |
| `tailwindcss` | `4.3.5` | MIT | Utility-first CSS framework |
| `@tailwindcss/vite` | `4.3.5` | MIT | Vite plugin for Tailwind CSS v4 |
| `vitest` | `5.1.2` | MIT | Frontend unit/component test runner |
| `jsdom` | `26.1.0` | MIT | DOM environment for Vitest |
| `@testing-library/react` | `16.3.3` | MIT | React component testing utilities |

## Mobile app (`mobile/`, locked in `mobile/package-lock.json`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `expo` | `58.1.2` | MIT | Expo SDK 58 runtime and build tooling (local builds only, no EAS) |
| `expo-router` | `58.0.35` | MIT | File-based navigation |
| `expo-camera` | `58.0.14` | MIT | Camera barcode scanning (QR, Code-128, Code-39) |
| `expo-auth-session` | `58.0.20` | MIT | Google sign-in (ID token) for staff |
| `expo-web-browser` | `58.1.0` | MIT | Browser session for Google sign-in |
| `expo-secure-store` | `58.0.4` | MIT | Access and refresh tokens in the Android Keystore |
| `expo-crypto` | `58.0.9` | MIT | Idempotency-Key UUIDs |
| `expo-file-system` | `58.0.17` | MIT | Saves the label PDF before sharing |
| `expo-sharing` | `58.0.24` | MIT | Share sheet for label PDFs |
| `expo-haptics` | `58.0.8` | MIT | Vibration on a successful scan |
| `expo-constants / expo-linking / expo-status-bar` | `58.x` | MIT | Expo support modules |
| `react / react-dom` | `19.3.0` | MIT | UI library (react-dom only satisfies expo-router's web peer) |
| `react-native` | `0.88.2` | MIT | Native runtime |
| `react-native-safe-area-context` | `5.11.1` | MIT | Safe-area layout |
| `react-native-screens` | `4.31.0` | MIT | Native navigation screens |
| `@react-native-community/netinfo` | `12.0.1` | MIT | Online/offline detection |
| `@react-native-async-storage/async-storage` | `2.2.0` | MIT | Offline catalogue cache and shelf-audit queue |
| `@tanstack/react-query (+ persist-client, async-storage-persister)` | `5.108.7` | MIT | Server state with a persisted read-only cache |
| `jest / jest-expo / @types/jest` | `30.5.2 / 58.0.16 / 30.0.0` | MIT | Unit tests (dev only) |
| `typescript` | `6.0.3` | Apache-2.0 | Type checking (dev only) |

Transitive build-time packages are all open source (mostly MIT/ISC/Apache-2.0; also MPL-2.0 `lightningcss`, BlueOak-1.0.0, CC-BY-4.0 `caniuse-lite` data). No paid service is used: the APK is built locally with Gradle, not EAS.

## End-to-End Tests (`e2e/`, locked in `e2e/package-lock.json`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `@playwright/test` | `1.65.2` | Apache-2.0 | Browser end-to-end test runner |

## Dev & Container Images (pinned in `compose.dev.yaml`)

| Image | Tag | Licence | Purpose |
| --- | --- | --- | --- |
| `postgres` | `18.7-bookworm` | PostgreSQL | Local development PostgreSQL 18 database |
| `axllent/mailpit` | `v1.34.1` | MIT | Local development SMTP capture server and web UI |

## Production Container Images (pinned in `compose.yaml`, `backend/Dockerfile`, `nginx/Dockerfile`)

| Image | Tag | Licence | Purpose |
| --- | --- | --- | --- |
| `postgres` | `18.7-bookworm` | PostgreSQL | Production database; also the throwaway-certificate build stage for `nginx -t` |
| `mcr.microsoft.com/dotnet/sdk` | `10.0.405-noble` | MIT | Build stage for the API image (not shipped) |
| `mcr.microsoft.com/dotnet/aspnet` | `10.0.16-noble` | MIT | API runtime base image |
| `node` | `22.24.0-bookworm-slim` | MIT | Build stage for the SPA (not shipped) |
| `nginx` | `1.30.9-alpine` | BSD-2-Clause | Web image: static SPA and reverse proxy |
| `cloudflare/cloudflared` | `2026.12.0` | Apache-2.0 | Cloudflare Tunnel connector (free plan; `tunnel` profile, on via `COMPOSE_PROFILES` in `.env`) |
| `certbot/dns-cloudflare` | `v5.11.0` | Apache-2.0 | Let's Encrypt DNS-01 issue and renewal (`certs` profile of the optional `compose.lan.yaml`) |

## Backup Worker (`ops/backup.Dockerfile`)

| Tool | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `age` | `1.1.1-1+b3` | BSD-3-Clause | Encrypt logical dumps before off-host upload |
| `rclone` | `1.60.1+dfsg-2+b5` | MIT | Copy and verify backups on Drive, OneDrive, and NAS |
| `curl` | `7.88.1-10+deb12u15` | curl license (MIT-like) | Report backup status to the API |
| `Python` | `3.11.2-1+b1` | PSF-2.0 | Apply daily, weekly, and monthly retention |
