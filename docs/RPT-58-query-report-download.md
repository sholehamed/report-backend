# RPT-58 – direct saved query report downloads

POST /Report/IndependentQueryExports/Download accepts reportGuid, explicit expectedRevisionGuid (null for the default layout), format (pdf/xlsx/csv), and logical inputs. Add this exact POST route to company Identity Api/MenuApi permissions for the report role where an external API allowlist is used. No database migration or background Identity adapter is required for this request-scoped path.

The existing streaming exporters and permission/metadata/definition stamp checks are reused. CSV is a ZIP containing CSV files and their index; Excel is XLSX. PDF uses the already-installed PDF renderer and bundled assembly tools. Only single-query reports are handled. The request has a ten-minute budget and two concurrent generation slots; host export resource limits still apply. Temporary output is private and deleted on response completion. Saved layout/print settings are used if present. No preview row cap is applied to downloads.
