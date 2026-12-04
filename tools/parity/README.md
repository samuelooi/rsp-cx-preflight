# Parity with the pyRevit FlightDeck

P1 ports the pyRevit checks (`RSP_CXFlightDeck.extension/lib/cxfd`) to C#. A check counts
as ported when, on a real model, the C# version gives the same result as pyRevit.

Each side writes a parity file for the open model in the same format
(`cx-preflight-parity/params-audit` version 2, see `src/CxPreflight.Core/Rules/ParityFixture.cs`):
what the parameter audit read from the model (project log setup, parameter bindings, element
IFC classes, category names), what it found, and the result of every Pre-export Gate check.

| Side | How | Writes |
|---|---|---|
| pyRevit | **CX Parity › Dump Parity** (this folder's extension) | `Documents\CxPreflight\parity\<model>.pyrevit.json` |
| Add-in | **Shift+click Run Checks** on the RSP CX Preflight ribbon | `Documents\CxPreflight\parity\<model>.preflight.json` |

The tests in `tests/CxPreflight.Core.Tests/ParityTests.cs` then check:

1. **Audit logic:** the C# audit, given pyRevit's inputs, gives pyRevit's result row for row.
2. **Audit reader:** the add-in read the same inputs from the model as pyRevit did.
3. **Every check, end to end:** completeness, values, agency, IFC class mapping, rooms,
   levels and coordinates, IfcGUIDs, will-it-export and export settings give pyRevit's
   counts, rows (with the same element ids) and headline.

Both sides pick the export view the same way: the first non-template 3D view with "ifc"
in its name, else the first 3D view by name.

Known, deliberate differences (not compared):
- Export settings: pyRevit reports a setting the standard leaves null as different even when
  the setup leaves it null too, and compares nested settings (ProjectAddress,
  ClassificationSettings) as Python text, so they never match. The add-in treats null = null
  as a match and compares nested settings field by field.
- Rows whose order pyRevit leaves to dictionary order are compared as a set, and the
  "most-missed parameters" cell by how many it lists.

## Steps (BLK3)

1. Install the dev extension once: copy `tools/parity/CxParity.extension` to
   `%APPDATA%\pyRevit\Extensions\`, then pyRevit › Reload. A **CX Parity** tab appears.
2. Open BLK3 in Revit 2025. Click **CX Parity › Dump Parity**.
3. Shift+click **RSP CX Preflight › Run Checks**.
4. Copy both files from `Documents\CxPreflight\parity\` into `tests/fixtures/parity/`.
5. `dotnet test tests/CxPreflight.Core.Tests`.

Both dumps must use the same rules files as `data/rules/` (checked by SHA-256). If pyRevit's
copy changes, copy the new files into `data/rules/` and dump again.

The fixtures hold parameter names, category names and element counts, and no geometry or
project values. Check that the project is fine with them being in the repo before committing one.
