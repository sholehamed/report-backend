# RPT-29B.3 — Designer regression: joined view, saved expressions and revisions

Status: implementation in review. Base RPT-29B.2 PR #28 merged both, 97/97 backend and 72/72 frontend (runs 49096846489 and 49096850451). Live cross-repository browser execution remains unverified.

## Scope and acceptance before code
- Extend the existing isolated SQL Server HTTP test with a second report using a registered View joined to a Table. Keep the original report/fixture IDs and browser handshake behavior unchanged.
- Verify semantic graph labels, LEFT JOIN, TOP 1 related selection with numeric conversion of a text rank, save/load settings and stale-revision rejection. Related rows belonging to other organizations or deleted rows must not win TOP 1; unmatched root must remain.
- Verify output designer save/read of independent columns, transformed numeric value, CASE output and conditional aggregate formula, exact golden results. Reject stale output revision. Verify original report preview still returns the prior result after editing the second report.
- Frontend: test semantic API revision round-trip and independent per-source diagram settings; keep actual shared Dropdown and Chrome regressions. No production UI changes, no dependency or schema changes.
- Gate: exact-head CI in both repos; these tests exercise real HTTP SQL on backend and mocked HTTP on frontend. Do not equate independent CI with live Angular-to-API execution or measured usability.

## Remaining
- The committed live runner needs an environment with both repositories and SQL Server. Shared GitHub Actions workflow creation was unavailable; do not bypass the access restriction. Record actual live execution before passing that gate.
- Corporate Identity integration and portable SQL connection configuration remain open. No production data used in tests.
- Real human quick-design UX measurement and reference PDF mapping still pending. For structural acceptance, use synthetic labels and data, and verify unreadable fields/formulas with owner.
- RPT-30 starts after the baseline gate is reviewed, with backwards compatibility and security tests in every feature PR.
