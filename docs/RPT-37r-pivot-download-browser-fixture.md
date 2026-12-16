# RPT-37r — isolated Pivot download browser handshake

Frontend #90 passed mock 207/207, live 21/21 and SQL fixture 1/1 against backend #176; merged c1b8c04cc1502f694363b52a20363e2a05f766ae.

Test assembly only. Add REPORT_BINDING_BROWSER_PIVOT_EXPORT=true as an explicit opt-in requiring the existing small pivot/layout/native-print/authenticated-export ready/done fixture; reject use with export load. Continue the existing real signed HTTP preflight. Reuse its gate helper to enable only the two Pivot download flags before readiness and disable them in finally before host shutdown. The semantic fixture marker pivot.exportBrowserEnabled distinguishes browser acceptance from backend preflight. Existing large export load CI explicitly unsets the new flag and requires the marker false. The same signed fixture owner, other-user and expired tokens remain available through existing exports metadata; no credentials or signing keys added. One gate prerequisite/cleanup test plus existing real SQL preflight. No production code, routes, mappings or Identity activation changed. CI pending.

Next: pin this reviewed revision in frontend, require the new marker, click the three actual Pivot download buttons, inspect resulting bytes and verify denied and stale requests never produce an attachment. This increment does not yet execute the new browser journey.
