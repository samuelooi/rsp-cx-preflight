# CX Preflight knowledge base

The answers Samuel has given on how CX Preflight should work, kept in one place so Claude and the team
can check against them. Started 2 Dec 2026.

**How this works**
- Each ruling has an ID, a date and its status. New answers are added; old ones are not rewritten.
  When an answer replaces an earlier one, the old ruling is marked *Superseded by …*.
- Before acting on a ruling, Claude checks it against this file. If a new answer contradicts an earlier one,
  Claude asks Samuel to clarify and lists it under **To clarify** until he does.
- Questions without an answer yet go under **Parked**, with what would unblock them. Questions
  waiting for Samuel's answer go under **Open**.
- Status: **Agreed** (Samuel said so) · **Interpretation** (Claude's reading of an answer; needs a yes) ·
  **Superseded**.

---

## 1. Project and setup

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-01 | 2 Dec | The cxproject file needs two people: the Project Architect holds the submission information and fills in the setup form; the BIM Lead sets up the Revit project, checks the form and owns every later edit. | Agreed (resolves C-1) |
| K-02 | 2 Dec | Project number and title come from RSP's project register. Write them back to Revit later. | Agreed |
| K-03 | 2 Dec | One project can have more than one typology (set per block). | Agreed |
| K-04 | 2 Dec | One COP edition for the whole project. | Agreed |
| K-05 | 2 Dec | Storeys belong to each model file, not to project setup (a podium file holds only podium storeys). | Agreed |
| K-06 | 2 Dec | Agencies: always all. Not asked in setup. | Agreed |
| K-07 | 2 Dec | The discipline of a file comes from its file name code (`-AR-`, `-ST-`, `-ME-`). Each discipline looks after its own models. | Agreed |
| K-08 | 2 Dec | Only some files are exported to IFC. Setup must record which ones. | Agreed |
| K-40 | 2 Dec | The cxproject file records each file's role and the evidence for it: **Exported to IFC**, **Reference only**, or **Datum** (the grids and levels master; the storey check compares the blocks against it). Pre-set from evidence (IFC view, saved RSP export setup, stored IfcGUIDs; names like DATUM, XXXX, OUTDATED), then confirmed. | Agreed |
| K-41 | 2 Dec | Files are grouped by the discipline code in their name; each discipline's lead confirms only their own group. | Agreed |
| K-09 | 26–27 Nov | Project folder on SharePoint/Teams synced by OneDrive; one project file shared with CX Radar; BIM Lead owns the project (decisions 7–11 in HANDOVER.md). | Agreed |

## 2. The process and the panel

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-10 | 2 Dec | Guide the user stage by stage so they're not overwhelmed. | Agreed |
| K-11 | 2 Dec | Progress is a checklist to move stage by stage until the model is ready to be modelled and filled, plus one bar for filling. | Agreed |
| K-51 | 4 Dec | **Every step has a proactive action that helps the user fulfil it.** Where an automatic fix isn't allowed, the action is guided (show the elements, open the right Revit dialog, link the how-to). | Agreed |
| K-38 | 2 Dec | The checklist is itemised into quantifiable items. Some are definite requirements on every project: at least one internal road access, a bin centre, a green verge, and so on. The rules come later. Replaces the weighted score of 27 Nov (decision 6). | Agreed · rules Parked P-5 |

## 3. Model readiness

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-13 | 2 Dec | Non-negotiable (blocking) checks: Revit and IFC exporter version, parameters loaded, geolocation, IFC export view, IFC export settings. | Agreed |
| K-14 | 2 Dec | Storeys don't block: they are added and removed as the project develops. | Agreed |
| K-15 | 2 Dec | An outdated Revit or exporter blocks: the user must update to proceed. | Agreed |
| K-16 | 2 Dec | Minimum IFC exporter for Revit 2025: **25.4.50.6**. | Agreed |
| K-17 | 2 Dec | IFC export settings: the **RSP standard** is right where a project differs. Samuel owns the RSP standard. | Agreed |
| K-18 | 2 Dec | The property set file needs a single source of truth that can't be tampered with, and it must be easy to deploy. A plain copy on each PC is not enough. | Agreed (how: Open Q-4) |
| K-19 | 2 Dec | Level names may carry a block suffix (`_BLK6`) to tell blocks apart. | Agreed |
| K-20 | 2 Dec | A level that isn't a standard storey shouldn't be a Building Story (e.g. `SWITCHROOM_BLK6`). The standard name is like `1st Storey_BLK6`; a non-standard name gets a warning, not a block. | Agreed (resolves C-4) |
| K-21 | 2 Dec | Storeys with no elements shouldn't be exported. Allowed while modelling; flagged only at export. | Agreed (resolves C-5) |
| K-39 | 2 Dec | The IFC export view must show every CX category. Plumbing fixtures such as urinals are needed for submission. A CX category switched off in the export view is a readiness failure. | Agreed (answers Q-3) |
| K-22 | 2 Dec | CX instance parameters are bound "vary by group instance". Existing bindings in live projects may be switched, as long as no data is lost. | Agreed |

## 4. Classification

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-23 | 2 Dec | Fix classification first. Every element in the export view has its IFC class and subtype; no USERDEFINED with an empty ObjectType. | Agreed |
| K-24 | 2 Dec | A component that isn't in the CX mapping list doesn't need a CX classification. | Agreed · see C-6 |
| K-25 | 2 Dec | Curtain walls export as IfcCurtainWall. | Agreed |
| K-42 | 2 Dec | ~~Curtain-hosted sunshade families export as IfcShadingDevice.~~ | Superseded by K-44 |
| K-44 | 4 Dec | The window families hosted in BLK6's glazing curtain walls (`Window_CurtainHosted_Sunshade_WIN`, `…_Louvre_WIN`, `Window_Instance_Fixed_WIN1`) are windows: they export as **IfcWindow** (checked by isolating the 973 sunshade windows in BLK6). | Agreed |
| K-26 | 2 Dec | In-place families are not best practice but are allowed. | Agreed |

## 5. Filling

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-27 | 2 Dec | Type values mostly come pre-filled in content-catalogue families. Some family parameters are instance parameters and depend on the context in the model. | Agreed |
| K-28 | 2 Dec | Instance values depend on the instance; some parameters have their own allowed values. Help the user decide quickly what to fill. | Agreed |
| K-29 | 2 Dec | Suggested values are a risk (an inexperienced modeller may accept a wrong one). The best way to fill must be tested before choosing. | Agreed · Parked P-4 |
| K-30 | 2 Dec | Project Architects decide space use and area names. | Agreed |
| K-31 | 2 Dec | Not every IFC-SG parameter applies to every element; the CX committee is still working out which. | Agreed · Parked P-2 |
| K-32 | 2 Dec | A door with no fire rating has FireRating left blank (not "0") in the IFC. | Agreed |
| K-43 | 2 Dec | A deliberate blank must be told apart from a missed one, and the IFC must carry the value blank. Typing **N.A.** into a text value is acceptable; the export then leaves it blank without changing the model (no rollback). | Agreed · method for all data types: Q-7 |
| K-45 | 4 Dec | No extra text parameter in the model for marking deliberate blanks. | Agreed |
| K-46 | 4 Dec | Deliberate blanks are handled by marking a **whole parameter optional**, stored with a Revit extensible storage schema. Optional parameters don't count towards the progress bar. | Agreed · scope Q-11 |
| K-47 | 4 Dec | (Interpretation) The optional list is kept on one storage element in each model, with the master copy in the cxproject file; Preflight flags a model whose copy differs; Radar reads the master. Only the BIM Lead, with the Project Architect, can make a parameter optional, with a reason; IFC-SG mandatory parameters can never be optional. Filled values of optional parameters are still validated. | Interpretation |
| K-48 | 4 Dec | Optional applies to the whole parameter only, for now. Narrowing to one IFC class is parked until its value is evaluated. | Agreed (answers Q-11) |
| K-49 | 4 Dec | Element-level deliberate blanks, for every data type (numbers included), are accepted by **condition rules** in the cxproject file, set by the BIM Lead: "*Parameter* may be blank on *IFC class* when *condition*" (another CX value, a built-in Revit value, the IFC class or subtype, the type name). Measurable numbers (Length, Width, Thickness, NumberOfRiser, TreadLength) are computed from geometry, never accepted blank. Guards: each rule shows how many blanks it accepts; a rule can't accept a blank when its own deciding value is blank; rules are logged; mandatory parameters can't get a rule. N.A. in text values stays accepted (K-43). | Agreed (answers Q-12) |
| K-50 | 4 Dec | Progress bar: **total** = elements in the export view × parameters they need, minus optional parameters (stable; changes only when elements or the optional list change). **Complete** = filled + blanks accepted by a rule. **Missing** = the rest; done means missing = 0. The bar shows three segments (filled · accepted blank · missing); clicking the accepted segment lists the rules and their counts. The same split goes into the export record, the project log and Radar. Optional parameters are shown as a note beside the bar. | Agreed |

## 6. Export

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-33 | 2 Dec | IFC file name follows the Revit file name. | Agreed |
| K-34 | 2 Dec | The user chooses the output folder. Radar is not opened automatically. | Agreed |
| K-35 | 2 Dec | When a deadline can't be met, export below target is allowed, with someone accountable for it. | Agreed |
| K-37 | 2 Dec | Preflight runs the IFC export where that prevents issues. How Preflight exports must be documented. Replaces decision 3 of 26 Nov ("no IFC export in Preflight"). | Agreed (resolves C-2) |

## 7. Onboarding existing projects

| ID | Date | Ruling | Status |
|---|---|---|---|
| K-36 | 2 Dec | Preflight may record a baseline of each file automatically. | Agreed |

## 8. Project facts: ABCD

| ID | Date | Fact | Status |
|---|---|---|---|
| F-01 | 2 Dec | COP 3.1, Design Gateway. | Agreed |
| F-02 | 2 Dec | Files exported to IFC: RSP AR BLK1–BLK9 and SITE 900002. | Agreed |
| F-03 | 2 Dec | SITE 900001 is the datum file: the master for grids and levels. Not exported. | Agreed |
| F-04 | 2 Dec | AGF_BuildingTypology seems to be a sub-parameter of AGF_DevelopmentUse and doesn't cover every typology. | Agreed · Parked P-1 |
| F-05 | 2 Dec | BLK6's "IFC" view has six CX categories switched off by mistake (Plumbing Fixtures, Specialty Equipment, Lighting Fixtures, Generic Models, Casework, Furniture Systems): 1,444 CX elements missing from the IFC. | Agreed |

---

## 9. What the app fixes for the user (assistive fixes)

Pattern for every fix: Preflight finds the problem, shows what it will change, applies it in one undoable step,
skips elements someone else owns (and lists them), and records it in the project log.
Status: **Agreed** · **Agreed with limits** · **Not doing** · **Proposed** (not yet answered) · **To clarify**.

| ID | Fix | Status |
|---|---|---|
| A-01 | Missing CX parameters: inject the parameters needed (Samuel, 4 Dec). | Agreed |
| A-02 | Wrong IFC export settings: reset them to the RSP standard (Samuel, 4 Dec). | Agreed |
| A-03 | No export view: create one and set it as the export view (Samuel, 4 Dec). | Agreed |
| A-04 | Missing values: pull out the parameters for all similar types and let the user pick and fill (Samuel, 4 Dec). | Agreed |
| A-05 | Project setup form filled in **manually**; no RSP project register access yet. Pre-filling from the register comes later. Files, disciplines and file roles can still be pre-filled from the model. | Agreed with limits |
| A-06 | Set up every file of a project in one go. | Agreed |
| A-07 | Repair partial parameter bindings (extend to missing categories) and switch them to "vary by group instance", without losing data. | Agreed |
| A-08 | Fix the export view: switch CX categories back on, set the phase, show hidden worksets. **Leave the section box alone**: some large models use it to split the export into two parts for file size and performance. | Agreed with limits |
| A-09 | Storey names: warn when a level name isn't standard, and **offer** the standard name. Renamed only after the user confirms, and only the level (never the views that use its name). | Agreed (resolves C-7) |
| A-10 | Coordinates from the datum file: **not doing**, neither taking them nor comparing against them. A block may have been moved on purpose (Relocate Project). The geolocation check itself stays (K-13). | Not doing (resolves C-8) |
| A-11 | Repair duplicate IfcGUIDs: regenerate on the copies, keep the original's. | Agreed |
| A-12 | Outdated Revit or exporter: show the required version and the download link. | Agreed |
| A-13 | Unplaced rooms: list them, with "show in model". No deleting. | Agreed |
| A-14 | Project-wide fixes and batch export: **not only the BIM Lead**. (Editing the cxproject file itself stays with the BIM Lead, K-01.) | Agreed · interpretation in brackets |
| A-15 | Suggest the IFC class and subtype per family type (mapping, category, family name); apply at type level. | Proposed |
| A-16 | Bulk-fix known patterns, e.g. window families hosted in curtain walls → IfcWindow with the window subtype. | Proposed |
| A-17 | Correct invalid subtypes from the valid list. | Proposed |
| A-18 | Apply the export policy for unmapped components (after Q-5). | Proposed |
| A-19 | Fill values the model already knows (storey from level, IsExternal from wall function, sizes and stair counts from geometry), after the rules are confirmed. | Proposed |
| A-20 | Room and area data from a name table kept by the Project Architect; flag names not in the table. | Proposed |
| A-21 | Copy values from a matching element (same type, same kind of room). | Proposed |
| A-22 | Same value in every copy of a group. | Proposed |
| A-23 | Correct invalid values: case and spacing to the accepted value; known wrong placeholders (FireRating "0") to proper blanks. | Proposed |
| A-24 | Show values as colours in the view; fill a selection with one pick. | Proposed |
| A-25 | Spreadsheet round trip for people who don't use Revit (room and area gaps). | Proposed |
| A-26 | Rooms not enclosed: zoom through them one by one. | Proposed |
| A-27 | Duplicate room numbers: renumber after showing a list. | Proposed |
| A-28 | One-click export: gates, official property set file with fingerprint, name from the central model, N.A. blanked in the IFC, export record. | Proposed |
| A-29 | Check the IFC straight after export: counts per class against the model, storeys, georeferencing, file size. | Proposed |
| A-30 | Batch export of every exported file of a project. | Proposed |
| A-31 | Fix at the highest level first: catalogue family before project type, type before instance. | Proposed |
| A-32 | Write corrections from Radar back into Revit. | Proposed |

## To clarify (answers that seem to disagree)

| ID | The two answers | Claude's suggested reading |
|---|---|---|
| C-6 | **K-24:** components not in the mapping need no classification. **2 Dec:** but agencies will question missing context, e.g. toilet partitions. | A per-family export policy: some unmapped components are exported for context without a CX class, the rest not at all. See Q-5. |

Resolved on 2 Dec: C-1 → K-01 · C-2 → K-37 · C-3 → K-38 · C-4 → K-20 · C-5 → K-21. · Resolved on 4 Dec: C-7 → A-09 · C-8 → A-10.

## Open (waiting for Samuel)

| ID | Question | Claude's proposal |
|---|---|---|
| Q-4 | How do we keep one tamper-proof property set file that is also easy to deploy? | **Build the property set files into the Preflight add-in itself**, one per COP edition. Installing or updating Preflight deploys them; there is no separate file for anyone to copy, find or edit. At export, Preflight writes a temporary copy, checks its fingerprint (SHA-256), points the export at it, and records the fingerprint with the export. A new property set file is published by releasing a new Preflight version (CI builds it). Alternative if releases are too slow: keep the official file in the project folder on SharePoint, with its fingerprint built into Preflight, so a changed file is refused. Possible now that Preflight exports (K-37). |
| Q-5 | Components outside the CX mapping that give context (toilet partitions): export or not? | A per-family-type policy set by the BIM Lead: **CX class** (in the mapping) · **Context only** (export as IfcBuildingElementProxy, USERDEFINED, with a readable ObjectType such as "TOILET PARTITION") · **Don't export** (robe hooks, soap holders). |
| ~~Q-6~~ | Answered 4 Dec by K-44: the curtain-hosted families are windows. | — |
| ~~Q-7~~ | Answered 4 Dec by K-46: whole-parameter optional marks in extensible storage. Element-level cases: Q-12. | — |
| Q-8 | Until the CX committee decides (P-2), do conditional parameters count in the fill bar? | Show them separately as "To confirm" and leave them out of the fill bar, so the bar isn't dragged down by parameters that may not apply. |
| Q-9 | BLK8 has no Building Storeys yet, and datum-like levels (`B8_DATUM`). Expected at this stage? | — |
| Q-10 | How does the export leave N.A. blank (K-43)? | **Without a rollback:** after Revit writes the IFC, Preflight empties any property whose value is exactly N.A. in the IFC file (the property stays, with no value). The model is never changed. Values marked as hidden data (Q-7) are already blank and need nothing. Documented with the export steps (K-37). |
| ~~Q-11~~ | Answered 4 Dec by K-48 (whole parameter only); narrowing parked as P-6. | — |
| ~~Q-12~~ | Answered 4 Dec by K-49 (condition rules) and K-50 (rule-accepted blanks count as complete, shown as their own segment). | — |

| Q-13 | When a large model is exported in two parts using the section box (A-08), how are the parts named and recorded? (K-33 says the IFC takes the Revit file name.) | `<Revit file name>_part1.ifc`, `_part2.ifc`, both recorded in one export record, with a check that every CX element is in exactly one part. |

## Parked (no answer yet; kept aside)

| ID | Question | What would unblock it |
|---|---|---|
| P-1 | Accepted values for AGF_BuildingTypology / AGF_DevelopmentUse for typologies the list doesn't cover (e.g. ABCD's "Institution"). | The official value list, or a CORENET X / URA answer. Until then: don't flag values outside the list as errors for these two parameters. |
| P-2 | Which IFC-SG parameters apply to which elements (e.g. ShelterUsage only on household-shelter walls; 42 space parameters for a school). | The CX committee's guidance. Until then: Q-8. |
| P-4 | The best way to fill values (pick list, colour by value, schedule, suggestion and confirm). | A pilot on one file: same kind of elements filled each way, the BIM Lead checks a sample, compare time and error rate. |
| P-5 | The project-wide minimum requirements for the checklist (at least one internal road access, bin centre, green verge, …). | Samuel to list them; then each becomes a checklist item that counts the elements in the exported files. |
| P-6 | Narrowing an optional parameter to one IFC class (e.g. IfcDoor.DOOR only). | Evaluate whether whole-parameter optional (K-48) leaves real cases uncovered. |
---

## Evidence: baselines (2 Dec)

Read-only, run with the pyRevit check engine. Scores assume an Architecture setup, all agencies.
Files are in `Downloads\CX Preflight testing` on Samuel's PC.

| File | Read from | CX elements | Filled | Classification | Storeys | Export view | Export settings |
|---|---|---|---|---|---|---|---|
| BLK6 906000 | Opened (detached) | 12,471 | 17.8% (16,650 / 93,395) | 501 proxies without subtype (38 types), 1,808 no subtype, 11 invalid subtype | 12, all storeys | 1,444 CX elements hidden | 8 differences, pset path points to a colleague's Desktop Connector |
| BLK1 901000 | Link in BLK6 | 66 | 7.0% (12 / 171) | 17 wrong or none, 20 to review | 6 storeys incl. `1ST STOREY 1500 _BLK1` | 1 hidden | 8 differences |
| BLK8 908000 | Link in BLK6 | 117 | 8.0% (29 / 364) | 21 wrong or none, 2 to review | **0 storeys**, datum levels | 20 hidden | 8 differences |

Other findings: the RSP standard export file itself contains Samuel's own Desktop Connector path; BLK6 is
42% grouped (4,376 CX elements in 3,025 groups), with 103 CX instance parameters not yet varying by group;
spaces and areas are 45% of BLK6's required values; 765 values are flagged invalid, 740 of them on GFA areas (P-1).
Link baselines show the link as loaded in BLK6 and may lag the central model.
