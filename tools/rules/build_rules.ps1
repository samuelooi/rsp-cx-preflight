<#
.SYNOPSIS
  Builds data/rules/cop-<edition>/ from RSP CX Mapping.xlsx and the CORENET X SPT files.

.DESCRIPTION
  RSP CX Mapping.xlsx is the source of truth for what each file must carry. Its
  "RSP CX Pilot Mapping" sheet is filtered by RSP_COPVersion (COP 3.1 = rows tagged 3.1;
  COP 4 = rows tagged 3.1 or 4, without the parameters COP 4 dropped) and parsed into
  cx_ifc_config.json by tools/rules/parse_mapping.py, keeping each parameter's Revit
  categories and its rows' discipline, RSP_Gateway and RSP_DataCategory.

  The shared parameters (GUIDs, types, groups) come from the CORENET X SPT configuration
  files. tools/rules/rsp_spt.py adds the categories the Excel names to each parameter and
  writes spt_config.xml: the file the add-in reads, and the one to load in Autodesk's
  IFC+SG Shared Parameters Tool to get RSP's categories.

  The ARC checklist (cx_arc_requirements_rules.json) is built from the 09-2026 mapping, so
  it goes in cop-4 only, without the parameters COP 4 dropped (Litre). Uses the Python 3
  that ships with pyRevit.

.EXAMPLE
  ./tools/rules/build_rules.ps1
#>
param(
    [string] $RspMapping = (Join-Path $env:USERPROFILE 'OneDrive - RSP ARCHITECTS PLANNERS & ENGINEERS (PTE) LTD\Documents\20260305 IFC Model Checker\RSP CX Mapping.xlsx'),
    [string] $Spt31 = (Join-Path $env:USERPROFILE 'Downloads\COP Comparison\3.1\Shared Parameters Configuration\RSP_IFC+SG_SharedParameters_R2024.xml'),
    [string] $Spt4 = (Join-Path $env:USERPROFILE 'Downloads\COP Comparison\4-latest\IFC+SG_SPTConfiguration_R2024.xml'),
    [string] $Python = (Join-Path $env:APPDATA 'pyRevit-Master\bin\cengines\CPY3123\python.exe')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path -LiteralPath $RspMapping)) { throw "RSP CX Mapping not found: $RspMapping" }

foreach ($e in @('3.1', '4')) {
    $dst = Join-Path $root "data/rules/cop-$e"
    $spt = if ($e -eq '4') { $Spt4 } else { $Spt31 }
    if (-not (Test-Path -LiteralPath $spt)) { throw "SPT configuration not found: $spt" }
    New-Item -ItemType Directory -Force $dst | Out-Null
    $cfg = Join-Path $dst 'cx_ifc_config.json'

    & $Python -I (Join-Path $PSScriptRoot 'parse_mapping.py') $RspMapping $cfg $e rsp | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Parsing RSP CX Mapping for COP $e failed." }

    $report = & $Python -I (Join-Path $PSScriptRoot 'rsp_spt.py') $spt $cfg (Join-Path $dst 'spt_config.xml') | Out-String
    if ($LASTEXITCODE -ne 0) { throw "Writing the RSP SPT configuration for COP $e failed." }
    $r = $report | ConvertFrom-Json
    Write-Host "COP $e  <- RSP CX Mapping.xlsx, $(Split-Path -Leaf $spt): $($r.categories_added) categories added to $($r.parameters_changed) parameters" -ForegroundColor Green
    if ($r.unknown_categories.Count) { Write-Host "  not Revit categories: $($r.unknown_categories -join ', ')" -ForegroundColor Yellow }
    if ($r.excel_parameters_not_in_spt.Count) { Write-Host "  in the Excel, not in the SPT file (no GUID): $($r.excel_parameters_not_in_spt -join ', ')" -ForegroundColor Yellow }
    $report | Set-Content -Encoding utf8 (Join-Path $dst 'spt_changes.json')
}

& $Python -I (Join-Path $PSScriptRoot 'filter_checklist.py') (Join-Path $root 'data/rules/cx_arc_requirements_rules.json') `
    (Join-Path $root 'data/rules/cop-4/cx_ifc_config.json') (Join-Path $root 'data/rules/cop-4/cx_arc_requirements_rules.json')
if ($LASTEXITCODE -ne 0) { throw 'Filtering the ARC checklist failed.' }
Write-Host 'COP 4  <- ARC checklist (built from the 09-2026 mapping, without what COP 4 dropped)' -ForegroundColor Green
