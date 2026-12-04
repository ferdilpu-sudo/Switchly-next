# Switchly Next

> **Project phase:** **M-009 Complete — Switchly v2.0.5 Commercial Release Ready** (`TASK-001`..`043` + `D1`..`D22` complete; **151/151 desktop + 42/42 server tests PASS**; Windows 10/11 `<supportedOS>` DirectComposition GPU manifest fix + native multi-tab renderer scaling (`D22`), native Win32 `CefSharp.Wpf.HwndHost` GPU rendering & non-destructive crash recovery (`D21`), and CEF `156.0.30` proprietary-codec overlay verified; live `https://api.switchly.site` Creator licensing & Midtrans billing active with 7-Day Trial, Rp 20k/mo, Rp 150k/yr & Rp 350k Permanent single-Windows plans; self-contained `.msixbundle` for Microsoft Store `9PH5FF24TKZR` + Inno Setup EXE + Portable ZIP verified on Windows 11 x64).  
> **Product name:** Switchly (official name per D8; https://www.switchly.site/).  
> **Purpose:** Windows desktop workspace for managing many isolated web browser profiles, tabs and windows.

## 1. At a glance

Switchly Next is designed to reduce repeated logout/login when working with many website accounts. Each profile uses its own browser storage context. The product is local-first and supports manual encrypted backup/restore.

**MVP:** profile management, isolated browser sessions, groups, Hybrid Integrated Workspace with multi-window/tabs (D7), browser basics, Chrome/Edge data import (bookmarks, history, open-tab URLs), encrypted password vault with CSV import & explicit-click autofill (D6), local security, and manual encrypted backup/restore. Extensions (`REQ-007`, M-005) and scheduled automatic backups (`REQ-017`, D2) remain deferred post-MVP.

## 2. Current technology stack

| Component | Selection | Notes |
|---|---|---|
| Desktop UI | C# / WPF / MVVM | Windows desktop shell (`ADR-001`, Accepted) |
| Runtime | .NET 10 LTS | Windows 11 primary; Windows 10 compatibility requires policy validation (`ADR-002`, Accepted) |
| Embedded browser | `CefSharp.Wpf.HwndHost 156.0.300` + CEF `156.0.30` (Chrome Runtime, Win32 `HwndHost`) | Validated in M-001 / `D21` (`ADR-003`, `ADR-011`, Accepted); isolated strictly in `Switchly.BrowserHost` (D5) |
| Metadata | Plain SQLite + EF Core `10.x` | Non-secret app metadata + AEAD-encrypted `VaultCredential` blobs (D6); no plaintext secrets (`ADR-004`, Accepted) |
| Local security | Windows DPAPI (`CurrentUser`) + optional master password / Windows Hello + AES-256-GCM Vault | Encrypted password vault (`ENT-009`) & CSV import implemented per D6 (`ADR-005`) |
| Portable backup | Manual chunked streaming AES-256-GCM with passphrase KDF | Cross-device restore excludes device-bound Chromium cookies (D2, D3, `ADR-006`) |
| Tests | `xUnit` (`xunit 2.9.3`) | Unit, integration, browser and E2E tests |

Technology rationale and risks: [architecture.md](./architecture.md), [decisions.md](./decisions.md).

## 3. Prerequisites

Planned development environment:
- Windows 11 x64 (preferred).
- Visual Studio 2026 or a current supported Visual Studio with .NET desktop/WPF workload.
- .NET 10 SDK.
- Git.
- Access to the selected CefSharp/CEF release and its required native runtime/VC++ redistributables.

The Windows 10 target needs explicit qualification. Microsoft currently lists .NET 10 support on Windows 10 Enterprise/LTSC editions, not consumer Home/Pro; Windows 10 Home/Pro also passed regular support on 14 October 2025. See:
- [Microsoft .NET Windows install support matrix](https://learn.microsoft.com/en-us/dotnet/core/install/windows)
- [Windows 10 lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/windows-10-home-and-pro)

## 4. Getting started

`Switchly.sln` contains the full desktop solution (`Switchly.App`, `Switchly.Domain`, `Switchly.Application`, `Switchly.Infrastructure`, `Switchly.BrowserHost`) and automated test suites. Build and test from the repository root:

```powershell
dotnet restore .\Switchly.sln
dotnet build .\Switchly.sln -c Release
dotnet test .\Switchly.sln -c Release
dotnet test .\server\Switchly.Licensing.Api.Tests\Switchly.Licensing.Api.Tests.csproj -c Release
```

M-001 engine spike artifacts live under `artifacts/engine-spike/`; M-008 compatibility and QA evidence lives in [docs/compatibility-and-qa-matrix.md](./docs/compatibility-and-qa-matrix.md).

## 5. Repository orientation (target structure)

```text
src/
  Switchly.App/
  Switchly.Domain/
  Switchly.Application/
  Switchly.Infrastructure/
  Switchly.BrowserHost/
tests/
  Switchly.Domain.Tests/
  Switchly.Application.Tests/
  Switchly.Infrastructure.Tests/
server/
  Switchly.Licensing.Api/
  Switchly.Licensing.Api.Tests/
  deploy/oracle/
packaging/
artifacts/
docs/
```

This is a proposed layout. Keep each source file focused on one primary responsibility; see [rules.md](./rules.md).

## 6. Configuration

No environment variables or service credentials are required for local Free usage (up to 5 active profiles offline).

Optional DEBUG-only commercial licensing overrides (`D19`, read by `HttpLicenseApiClient` in `DEBUG` builds; `Release` builds pin `https://api.switchly.site` and the production ECDSA P-256 public key at compile time):
- `SWITCHLY_LICENSE_API_URL` (e.g., `https://api.switchly.site`)
- `SWITCHLY_ENTITLEMENT_PUBLIC_KEY_B64` (Base64 PEM ECDSA P-256 public key)
- `SWITCHLY_ENFORCE_LICENSING` (`true` | `false`)

Never put real secrets or private keys in documentation or source control.

## 7. Quality checks

Quality checks (run from the repository root):
```powershell
dotnet format .\Switchly.sln --verify-no-changes
dotnet build .\Switchly.sln -c Release
dotnet test .\Switchly.sln -c Release
```

CEF-specific tests require Windows and a valid runtime build. Refer to [testing.md](./testing.md).

## 8. AI development workflow

This repository is configured for Antigravity and includes a workspace-scoped EGM plugin snapshot at `.agents/plugins/egm/`. Read [AGENTS.md](./AGENTS.md) first and follow [EGM Antigravity Setup](./docs/EGM-ANTIGRAVITY-SETUP.md) and [EGM Workflow Map](./docs/EGM-WORKFLOW-MAP.md). EGM is a methodology layer; the project documents remain the source of truth.

The original Switchly repository is reference-only. This generation starts from a clean solution and a newly designed WPF UI; WebView2 is excluded.

## 9. Documentation map

- [PRD](./prd.md) — product scope and acceptance requirements.
- [Design](./design.md) — screens, flows, UI states and interaction.
- [Architecture](./architecture.md) — runtime, modules and trust boundaries.
- [Schema](./schema.md) — SQLite entities, validation and contracts.
- [Decisions](./decisions.md) — ADRs and open decisions.
- [Rules](./rules.md) — enforceable coding, security and quality rules.
- [Testing](./testing.md) — test cases and release gates.
- [Plan](./plan.md) — milestones and task order.
- [Agent instructions](./AGENTS.md) — required workflow for AI coding agents.

## 10. Important known limitations

- Extension support is not a core requirement. Chrome Runtime is the only CEF mode since CEF 128 (Alloy removed); do not promise Chrome Web Store extension parity.
- Profile storage is isolated per direct-child `<profile-guid>` context (`ADR-011`); validated in M-001 on Windows 11.
- Chrome/Edge cookies and login sessions are intentionally not imported (`ADR-010`), and cross-device backup restore does not carry device-bound Chromium cookies (D3).
- Unattended scheduled backups (D2, `REQ-017`) and optional extensions (`REQ-007`, M-005) are deferred post-MVP. (Encrypted password vault & CSV import were reopened and implemented per D6.)
- Commercial billing and licensing are active per `D19`: Free max 5 active profiles without login, 7-day Free Creator Trial (1x per email/installation/hardware), Creator Bulanan (`Rp 20.000/month`), Creator Tahunan (`Rp 150.000/year`, max 2 PCs), and Creator Permanen (`Rp 350.000` one-time, locked to 1 Windows installation) via Midtrans Snap + ECDSA P-256 offline tokens.
- Official supported OS is Windows 11 x64 (`D8` / `OPEN-002`); Windows 10 is best-effort/unsupported.

## 11. Current next step

**v2.0.5 (`2.0.5.0`) is packaged and verified for Microsoft Store (`9PH5FF24TKZR`) and direct distribution**, fixing the Windows 10/11 `<supportedOS>` manifest entry required for Chromium's DirectComposition GPU `Intermediate D3D Window` (`0` GPU crashes across multi-tab workloads) and removing the `6`-renderer cap for native Chrome-like multi-tab isolation (`D22`), alongside `HwndHost` rendering (`D21`), crash-time `OS_MEM` diagnostics, and live `Switchly.Licensing.Api` (`https://api.switchly.site`) Creator plans (`D19`).
