# RPT-36E.8c3 — optional offline PDF merge tools

- Backend #146 passed its four workflows at head 2f90ec0d7578755fb19f5c1bb4dd27fe1803a38f and merged a637d2cc27a7dbb9517baea08780be4171691327.
- Preserve explicit PdfUnitePath and PdfInfoPath configuration. When neither is supplied, resolve both from the optional verified tools bundle under ReportExport:Pdf:BundleRoot (default application Resources). Never mix explicit and bundled tools. Missing or invalid bundles fail closed; assembly remains disabled by default.
- On a trusted connected or offline build machine, first publish the existing Chromium/font backend package, then package a vetted local Poppler payload:

```powershell
pwsh -NoProfile -File scripts/publish-offline-pdf.ps1 -Output ./publish
pwsh -NoProfile -File scripts/package-offline-pdf-tools.ps1 -ResourcesRoot ./publish/Resources -PayloadSource /absolute/path/to/vetted/poppler-payload
```

- The source must contain bin/pdfunite and bin/pdfinfo (with .exe on Windows), LICENSES.txt with applicable notices, and required redistributable native libraries/support files. Use the same x64 target OS as the build machine. The packaging script copies only local files and records SHA-256 for the entire inventory in pdf-tools-bundle.json. It neither downloads nor executes the supplied binaries. No replacement of an existing package; discard an incomplete output and rebuild.
- Keep the entire published Resources directory together. The manifest validates platform, path safety, file count/size, exact inventory, hashes, executable names and Linux execute bits. Unexpected or changed files are rejected. Hashes detect package drift, not publisher authenticity; the administrator must protect the trusted install directory and manifest with OS permissions.
- Linux system library dependencies, Windows runtime dependencies, and redistribution/license obligations remain installer/operator responsibilities. No native distribution is downloaded or committed here. Native package loading and manifest rejection have fixture tests. Actual offline execution of a complete Poppler distribution on each target platform, native resource limits and a clean-host installer acceptance test are still required.
- Existing PDF rendering and explicit-path deployments remain supported. No schema, public API, production feature-flag activation or worker integration changes.
