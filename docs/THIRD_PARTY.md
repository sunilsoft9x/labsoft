# Third-Party Dependencies

Every external package and tool used by LabSoft must use an approved open-source licence (`MIT`, `Apache-2.0`, `BSD`, `ISC`, `PostgreSQL`, or `LGPL` used unmodified as a library). No commercial, licence-key, or revenue-gated dependencies are permitted.

## Backend (.NET 10, pinned in `backend/Directory.Packages.props`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `EFCore.NamingConventions` | `10.0.1` | MIT | PostgreSQL snake_case naming conventions for EF Core |
| `FsCheck` | `3.3.2` | BSD-3-Clause | Property-based test engine (transitive dependency of `FsCheck.Xunit`) |
| `FsCheck.Xunit` | `3.3.2` | BSD-3-Clause | Property-based domain tests using FsCheck |
| `FSharp.Core` | `5.0.2` | MIT | F# runtime library (transitive dependency of FsCheck) |
| `Microsoft.AspNetCore.OpenApi` | `10.0.14` | MIT | Built-in ASP.NET Core OpenAPI document generation |
| `Microsoft.AspNetCore.Mvc.Testing` | `10.0.14` | MIT | In-process `WebApplicationFactory` host for API tests |
| `Microsoft.EntityFrameworkCore.Design` | `10.0.15` | MIT | EF Core migration design-time support |
| `Microsoft.IdentityModel.Protocols.OpenIdConnect` | `8.19.2` | MIT | Google OpenID Connect discovery and ID-token validation |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | MIT | .NET test platform runner host |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.4` | PostgreSQL | Entity Framework Core provider for PostgreSQL |
| `Testcontainers.PostgreSql` | `4.17.0` | MIT | PostgreSQL 18 containers for integration tests |
| `xunit` | `2.9.3` | Apache-2.0 | Unit, integration, and API test framework |
| `xunit.runner.visualstudio` | `3.1.4` | Apache-2.0 | xUnit VSTest adapter for `dotnet test` |
| `coverlet.collector` | `6.0.4` | MIT | Code coverage collector |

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

## End-to-End Tests (`e2e/`, locked in `e2e/package-lock.json`)

| Package | Version | Licence | Purpose |
| --- | --- | --- | --- |
| `@playwright/test` | `1.65.2` | Apache-2.0 | Browser end-to-end test runner |

## Dev & Container Images (pinned in `compose.dev.yaml`)

| Image | Tag | Licence | Purpose |
| --- | --- | --- | --- |
| `postgres` | `18.7-bookworm` | PostgreSQL | Local development PostgreSQL 18 database |
| `axllent/mailpit` | `v1.34.1` | MIT | Local development SMTP capture server and web UI |
