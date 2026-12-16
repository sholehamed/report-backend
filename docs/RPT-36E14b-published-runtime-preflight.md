# RPT-36E.14b — published PDF runtime preflight

Backend #164 at corrected head ac5fbf913275768275332f4a23fa6cf87f5dcc10 passed baseline 49706529227 (484/484), live PDF 49706529234, and all four matrix jobs in offline package 49706529422. Merged 75d9119fcbe3b48643dbfba34769850aea43b29f. Linux loopback was enabled inside the isolated network namespace solely for local VSTest communication; no external interface or route was added. Windows tested relocated Chromium/fonts with empty cache; actual Windows native merger and network isolation remain pending.

## Operator command

From the target machine with the published directory and required OS/runtime dependencies already installed:

```powershell
dotnet ./web.dll --verify-pdf-runtime
dotnet ./web.dll --verify-pdf-runtime --require-tools
```

The first verifies the bundled Chromium and embedded regular/bold Persian fonts by rendering a fixed synthetic document. The second requires a verified native Poppler payload under Resources/PdfTools and exercises actual page count and merge operations. Both resolve Resources relative to the application binary rather than working directory, ignore normal appsettings and do not start HTTP, initialize databases, call Identity, or modify application configuration. Temporary synthetic merge artifacts are removed on completion. Exit codes: 0 success, 1 verification failure with a fixed diagnostic stage, 2 invalid command arguments. No user report content, paths or stack traces are emitted by the command's diagnostic messages. Run under the deployment service identity when possible.

Sandbox defaults to enabled. Explicit --no-sandbox is for controlled test environments only; CI uses it to accommodate hosted runners. This command does not enforce OS-level network isolation by itself; the renderer disables external content requests and the Linux CI namespace enforces no external network. Preserve authenticated distribution and read-only ACLs for deployment assets.

## Acceptance

- Existing relocated test harness remains, plus execute the actual archived web.dll from another working directory, with no explicit Playwright driver override or external browser cache.
- Linux executes both Chromium and bundled Poppler through the published command in the disconnected namespace. Reject unknown argument with exit 2.
- Windows runs published Chromium/font verification, rejects required missing Poppler with exit 1 and tools-manifest diagnostic, and rejects unknown argument with exit 2. A vetted Windows native distribution remains operator-provisioned; no automatic native tool download is introduced.
- Unit tests cover rejection of unknown and repeated arguments before any runtime operations. Normal application startup path is unchanged for ordinary arguments.
- Scope: actual published process diagnostic, not full web-host startup with SQL/Identity, installer acceptance or deployment authorization. The preflight does not certify third-party license compliance, service account ACLs, system library completeness for all target OS versions or production capacity. Next: deployment-host acceptance and company Identity integration.
