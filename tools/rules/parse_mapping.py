# -*- coding: utf-8 -*-
"""
CX Mapping Parser
=================
CX Preflight copy of RSP_test "CX Settings" parse_mapping.py. Changes: each parameter also lists
all its "disciplines" (not only the first row's), and metadata records "cop_edition" (3rd argument).
With "rsp" as the 4th argument it reads RSP CX Mapping.xlsx ("RSP CX Pilot Mapping" sheet, the
source of truth), filters rows by RSP_COPVersion, and keeps each parameter's Revit categories and
its rows' discipline / RSP_Gateway / RSP_DataCategory.
Build the edition folders with tools/rules/build_rules.ps1.

Parses the BCA CORENET X Industry Mapping Excel file into a JSON config.
Uses ONLY Python standard library (zipfile + xml.etree.ElementTree).
Compatible with IronPython 2.7 and CPython 3.x — no pip install required.

Usage:
    python parse_mapping.py
    python parse_mapping.py <excel_path> <output_path>
"""
from __future__ import print_function, unicode_literals

import os
import sys
import io
import json
import zipfile
import xml.etree.ElementTree as ET
from datetime import datetime, timedelta


# IronPython 2.7 uses Python 2 types: str == bytes, unicode is separate.
# CPython 3 uses: str == unicode, bytes is separate.
# We detect once at import time for efficiency.
try:
    _TEXT_TYPE   = unicode   # Python 2 / IronPython 2.7  # noqa: F821
    _BINARY_TYPE = str
except NameError:
    _TEXT_TYPE   = str       # Python 3 / CPython
    _BINARY_TYPE = bytes


def _u(s):
    """
    Return s as a guaranteed unicode (text) string.
    - None            → None
    - byte string     → decoded as UTF-8
    - non-string type → converted via text_type()
    - already unicode → returned unchanged
    This is the ONLY place str() / unicode() should be called on cell data.
    """
    if s is None:
        return None
    if isinstance(s, _BINARY_TYPE):
        return s.decode('utf-8')
    if not isinstance(s, _TEXT_TYPE):
        return _TEXT_TYPE(s)
    return s

# ===========================================================================
# Minimal xlsx reader — no external dependencies
# ===========================================================================
_SS_NS  = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
_REL_NS = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'

# Excel date epoch (1899-12-30, accounting for the Lotus 1-2-3 leap-year bug)
_XL_EPOCH = datetime(1899, 12, 30)

# Built-in Excel numFmt IDs that represent date/time values
_BUILTIN_DATE_FMT_IDS = set(range(14, 18)) | {22}


def _tag(ns, local):
    return '{' + ns + '}' + local


def _xl_serial_to_date(serial):
    return _XL_EPOCH + timedelta(days=float(serial))


def _col_letter_to_idx(col):
    """'A'->0, 'B'->1, 'Z'->25, 'AA'->26 ..."""
    idx = 0
    for ch in col.upper():
        idx = idx * 26 + (ord(ch) - ord('A') + 1)
    return idx - 1


def _parse_xml_from_zip(zf, path):
    with zf.open(path) as fh:
        return ET.parse(fh).getroot()


class XlsxReader(object):
    """
    Read-only xlsx reader using stdlib only.
    Handles string, number, boolean, date, and inline-string cells.
    """

    def __init__(self, path):
        self._zf            = zipfile.ZipFile(path, 'r')
        self._shared        = self._load_shared_strings()
        self._date_xf_ids   = self._load_date_style_indices()
        self._sheet_paths   = self._load_sheet_paths()

    # ------------------------------------------------------------------
    def _load_shared_strings(self):
        strings = []
        try:
            root = _parse_xml_from_zip(self._zf, 'xl/sharedStrings.xml')
        except KeyError:
            return strings
        si_tag = _tag(_SS_NS, 'si')
        t_tag  = _tag(_SS_NS, 't')
        for si in root.iter(si_tag):
            text = u''.join((_u(t.text) or u'') for t in si.iter(t_tag))
            strings.append(text)
        return strings

    def _load_date_style_indices(self):
        date_xf = set()
        try:
            root = _parse_xml_from_zip(self._zf, 'xl/styles.xml')
        except KeyError:
            return date_xf

        custom_date_ids = set()
        num_fmts_elem = root.find(_tag(_SS_NS, 'numFmts'))
        if num_fmts_elem is not None:
            for nf in num_fmts_elem:
                fmt_id   = int(nf.get('numFmtId', 0))
                fmt_code = nf.get('formatCode', '').lower()
                if (any(c in fmt_code for c in ('y', 'd')) and
                        '$' not in fmt_code and '#' not in fmt_code):
                    custom_date_ids.add(fmt_id)

        all_date_ids = _BUILTIN_DATE_FMT_IDS | custom_date_ids
        cell_xfs = root.find(_tag(_SS_NS, 'cellXfs'))
        if cell_xfs is not None:
            for i, xf in enumerate(cell_xfs):
                if int(xf.get('numFmtId', 0)) in all_date_ids:
                    date_xf.add(i)
        return date_xf

    def _load_sheet_paths(self):
        wb_root   = _parse_xml_from_zip(self._zf, 'xl/workbook.xml')
        rels_root = _parse_xml_from_zip(self._zf, 'xl/_rels/workbook.xml.rels')

        rid_to_target = {}
        for rel in rels_root:
            target = rel.get('Target', '').lstrip('/')
            if not target.startswith('xl/'):
                target = 'xl/' + target
            rid_to_target[rel.get('Id')] = target

        sheet_paths = {}
        sheets_elem = wb_root.find(_tag(_SS_NS, 'sheets'))
        if sheets_elem is not None:
            for sh in sheets_elem:
                name = sh.get('name', '')
                rid  = sh.get(_tag(_REL_NS, 'id'), '')
                if rid in rid_to_target:
                    sheet_paths[name] = rid_to_target[rid]
        return sheet_paths

    # ------------------------------------------------------------------
    def iter_rows(self, sheet_name, min_row=1):
        """
        Yield rows (lists) for the given sheet starting from min_row (1-based).
        Missing cells are filled with None.
        """
        path = self._sheet_paths.get(sheet_name)
        if not path:
            return
        try:
            root = _parse_xml_from_zip(self._zf, path)
        except KeyError:
            return

        sheet_data = root.find(_tag(_SS_NS, 'sheetData'))
        if sheet_data is None:
            return

        row_tag  = _tag(_SS_NS, 'row')
        cell_tag = _tag(_SS_NS, 'c')
        v_tag    = _tag(_SS_NS, 'v')
        is_tag   = _tag(_SS_NS, 'is')
        t_tag    = _tag(_SS_NS, 't')

        for row_elem in sheet_data.findall(row_tag):
            row_num = int(row_elem.get('r', 0))
            if row_num < min_row:
                continue

            cell_dict = {}
            for cell in row_elem.findall(cell_tag):
                ref       = cell.get('r', '')
                col_str   = ''.join(ch for ch in ref if ch.isalpha())
                col_idx   = _col_letter_to_idx(col_str) if col_str else 0
                cell_type = cell.get('t', '')
                style_idx = int(cell.get('s', -1))
                v_elem    = cell.find(v_tag)
                is_elem   = cell.find(is_tag)
                value     = None

                if cell_type == 's':
                    if v_elem is not None and v_elem.text is not None:
                        idx   = int(v_elem.text)
                        value = self._shared[idx] if idx < len(self._shared) else ''
                elif cell_type == 'b':
                    if v_elem is not None and v_elem.text is not None:
                        value = (v_elem.text.strip() == '1')
                elif cell_type in ('str', 'e'):
                    value = (v_elem.text or '') if v_elem is not None else ''
                elif cell_type == 'inlineStr':
                    if is_elem is not None:
                        t_e   = is_elem.find(t_tag)
                        value = (t_e.text or '') if t_e is not None else ''
                else:
                    if v_elem is not None and v_elem.text is not None:
                        raw = float(v_elem.text)
                        if style_idx in self._date_xf_ids:
                            value = _xl_serial_to_date(raw)
                        elif raw == int(raw):
                            value = int(raw)
                        else:
                            value = raw

                cell_dict[col_idx] = value

            if cell_dict:
                max_col = max(cell_dict.keys())
                yield [cell_dict.get(i) for i in range(max_col + 1)]

    def close(self):
        self._zf.close()


# ===========================================================================
# Defaults
# ===========================================================================
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))

def _find_excel(directory):
    for fname in os.listdir(directory):
        if fname.lower().endswith('.xlsx') and 'mapping' in fname.lower():
            return os.path.join(directory, fname)
    return None

DEFAULT_EXCEL  = _find_excel(SCRIPT_DIR) or os.path.join(SCRIPT_DIR, 'mapping.xlsx')
DEFAULT_OUTPUT = os.path.join(SCRIPT_DIR, 'cx_ifc_config.json')


# ===========================================================================
# Parsing helpers
# ===========================================================================
_PLACEHOLDER = {
    'n.a', 'n/a', 'please refer to property sets below',
    'please refer to properties below', '', 'none'
}

def clean(val):
    if val is None:
        return None
    s = _u(val).strip()   # _u() instead of str() — safe for IronPython 2.7
    return None if s.lower() in _PLACEHOLDER else s

def _parse_subtype_token(token):
    t = token.strip()
    if t.upper() in ('N.A', 'N/A'):
        return {'subtype_id': 'N.A', 'predefined_type': None, 'export_as': None}
    if t.startswith('*'):
        name = t[1:]
        return {'subtype_id': name, 'predefined_type': 'USERDEFINED', 'export_as': name}
    return {'subtype_id': t, 'predefined_type': t, 'export_as': None}

_ALL_COP = '__ALL_COP_SUBTYPES__'

def _parse_col_k(val):
    if val is None:
        return []
    s = _u(val).strip()
    if not s or s.lower() in _PLACEHOLDER:
        return []
    if s.lower().startswith('all subtypes'):
        return _ALL_COP
    tokens = [t.strip() for t in s.split(',') if t.strip()]
    return [_parse_subtype_token(t) for t in tokens]

def _parse_accepted_values(val):
    if val is None:
        return None
    s = _u(val).strip()
    if not s or s.lower() in _PLACEHOLDER:
        return None
    if s.upper() == 'TRUE/FALSE':
        return ['TRUE', 'FALSE']
    if ',' in s:
        parts = [p.strip() for p in s.split(',') if p.strip()]
        return parts or None
    if '/' in s:
        parts = [p.strip() for p in s.split('/') if p.strip()]
        return parts or None
    return [s]


# ===========================================================================
# RSP CX Mapping (RSP's copy of the industry Excel, with RSP_ columns)
# ===========================================================================
RSP_SHEET = 'RSP CX Pilot Mapping'

# The industry sheet's column order, which the passes below read by position.
_OFFICIAL_COLUMNS = [
    'S/N', 'Agency', 'Identified Component', 'Identified parameters', 'Suggested Revit Representation',
    None, None, None, 'Suggested Discipline', 'IFC4 Entities', 'IFC Sub Types (* = USERDEFINED)',
    'Property Set', 'Property Name', 'Property Type', 'Property Unit', 'IFC4 Material Set',
    'Accepted Values (for parameters with Input Limitations)',
    'Sample Value for Reference (for parameters without Input Limitations)',
]


def _norm_header(h):
    return ' '.join(_u(h).split()) if h is not None else ''


def _text(v):
    """A cell as trimmed text ('' for empty); 4.0 and 4 both read '4'."""
    if v is None:
        return ''
    if isinstance(v, float) and v == int(v):
        v = int(v)
    return _u(v).strip()


def _edition_names(wb, sheet):
    """Property names in an industry-layout sheet (column M)."""
    names = set()
    for row in wb.iter_rows(sheet, min_row=2):
        n = clean(row[12] if len(row) > 12 else None)
        if n:
            names.add(n)
    return names


def _rsp_rows(wb, cop_edition):
    """
    Rows of the RSP sheet for one COP edition, rearranged into the industry sheet's column
    order, plus each row's RSP columns. COP 3.1 = rows tagged 3.1. COP 4 = rows tagged 3.1 or 4,
    without the parameters COP 4 dropped (in the COP3.1 sheet but not the COP4 sheet).
    """
    rows = list(wb.iter_rows(RSP_SHEET, min_row=1))
    if not rows:
        raise ValueError('No "{}" sheet in the workbook.'.format(RSP_SHEET))
    header = [_norm_header(h) for h in rows[0]]
    pos = dict((h, i) for i, h in enumerate(header) if h)
    missing = [c for c in _OFFICIAL_COLUMNS if c and c not in pos]
    for c in ('RSP_COPVersion', 'RSP_Gateway', 'RSP_DataCategory'):
        if c not in pos:
            missing.append(c)
    if missing:
        raise ValueError('RSP sheet is missing columns: {}'.format(', '.join(missing)))

    def get(row, name):
        i = pos.get(name)
        return row[i] if i is not None and i < len(row) else None

    dropped = set()
    if cop_edition == '4':
        dropped = _edition_names(wb, 'COP3.1 CX Pilot Mapping') - _edition_names(wb, 'COP4 CX Pilot Mapping')
    keep = {'3.1': ('3.1',), '4': ('3.1', '4')}.get(cop_edition, ('3.1', '4'))

    out, extras = [], []
    for row in rows[1:]:
        ver = _text(get(row, 'RSP_COPVersion'))
        if ver not in keep:
            continue
        if _text(get(row, 'Property Name')) in dropped:
            continue
        out.append([get(row, c) if c else None for c in _OFFICIAL_COLUMNS])
        cats = [c.strip() for c in _text(get(row, 'Suggested Revit Representation')).split(',')]
        extras.append({
            'cop': ver,
            'discipline': _text(get(row, 'Suggested Discipline')),
            'gateway': _text(get(row, 'RSP_Gateway')).upper(),
            'kind': _text(get(row, 'RSP_DataCategory')),
            'priority': _text(get(row, 'RSP_Priority')),
            'typology': _text(get(row, 'RSP_Typology')),
            'category': _text(get(row, 'RSP_Category')),
            'comment': _text(get(row, 'RSP_Comments')),
            'revit_categories': [c for c in cats if c and c.upper() not in ('N.A', 'N.A.', 'N/A')],
        })
    return out, extras, sorted(dropped)


def _merge_rsp(param, extra):
    """Adds one RSP row to a parameter: its Revit categories and its (discipline, gateway, kind)."""
    for c in extra['revit_categories']:
        if c not in param['revit_categories']:
            param['revit_categories'].append(c)
    use = {'discipline': extra['discipline'], 'gateway': extra['gateway'], 'kind': extra['kind'], 'cop': extra['cop']}
    if use not in param['rsp_rows']:
        param['rsp_rows'].append(use)
    for k in ('priority', 'typology', 'category', 'comment'):
        v = extra[k]
        if v and v not in param['rsp_' + k]:
            param['rsp_' + k].append(v)


# ===========================================================================
# Main parser
# ===========================================================================
def parse(excel_path, output_path, cop_edition=None, rsp=False):
    print('Loading: {}'.format(excel_path))
    wb = XlsxReader(excel_path)

    # ── README ───────────────────────────────────────────────────────────
    version_note = ''
    for row in wb.iter_rows('README', min_row=1):
        version_note = clean(row[0] if row else None) or ''
        break

    # ── Change Log: latest date ──────────────────────────────────────────
    latest_date = None
    for row in wb.iter_rows('Change Log', min_row=2):
        val = row[0] if row else None
        if isinstance(val, datetime):
            if latest_date is None or val > latest_date:
                latest_date = val

    # ── CX Pilot Mapping — Pass 1: subtype header rows ───────────────────
    ifc_types_dict     = {}
    entity_ud_subtypes = {}
    warnings           = []

    def _get(row, idx):
        return row[idx] if idx < len(row) else None

    rsp_extra, dropped = None, []
    if rsp:
        all_rows, rsp_extra, dropped = _rsp_rows(wb, cop_edition)
    else:
        all_rows = list(wb.iter_rows('CX Pilot Mapping', min_row=2))

    for row in all_rows:
        col_b = clean(_get(row, 1))
        col_c = clean(_get(row, 2))
        col_d = _get(row, 3)
        col_i = clean(_get(row, 8))
        col_j = clean(_get(row, 9))
        col_k = _get(row, 10)

        if not (col_d is not None and _u(col_d).strip().upper() == 'N.A'):
            continue
        if not col_j:
            continue

        parsed = _parse_col_k(col_k)
        if parsed == _ALL_COP:
            continue

        for st in parsed:
            sid = st['subtype_id']
            key = (col_j, sid)
            if key not in ifc_types_dict:
                ifc_types_dict[key] = {
                    'ifc_entity':                col_j,
                    'subtype_id':                sid,
                    'component':                 col_c,
                    'discipline':                col_i,
                    'agency':                    [],
                    'revit_ifc_object_type':     col_j,
                    'revit_ifc_predefined_type': st['predefined_type'],
                    'revit_ifc_export_as':       st['export_as'],
                }
            rec = ifc_types_dict[key]
            if col_b and col_b not in rec['agency']:
                rec['agency'].append(col_b)
            if st['predefined_type'] == 'USERDEFINED':
                entity_ud_subtypes.setdefault(col_j, [])
                if sid not in entity_ud_subtypes[col_j]:
                    entity_ud_subtypes[col_j].append(sid)

    ifc_types = sorted(
        ifc_types_dict.values(),
        key=lambda x: (x['ifc_entity'], x['subtype_id'])
    )

    # ── CX Pilot Mapping — Pass 2: parameter rows ────────────────────────
    params_dict = {}

    for row_index, row in enumerate(all_rows):
        row_num = row_index + 2
        col_b = clean(_get(row, 1))
        col_c = clean(_get(row, 2))
        col_d = _get(row, 3)
        col_e = _get(row, 4)
        col_i = clean(_get(row, 8))
        col_j = clean(_get(row, 9))
        col_k = _get(row, 10)
        col_m = _get(row, 12)
        col_n = clean(_get(row, 13))
        col_o = clean(_get(row, 14))
        col_p = clean(_get(row, 15))
        col_q = _get(row, 16)
        col_r = _get(row, 17)

        if col_d is not None and _u(col_d).strip().upper() == 'N.A':
            continue
        if not col_m or _u(col_m).strip().lower() in _PLACEHOLDER:
            continue

        property_name = _u(col_m).strip()
        display_name  = clean(col_d) or property_name

        if not col_j:
            warnings.append('Row {}: no IFC entity for "{}".'.format(row_num, property_name))
            continue

        k_parsed = _parse_col_k(col_k)
        if k_parsed == _ALL_COP:
            applies_to = list(entity_ud_subtypes.get(col_j, []))
        elif k_parsed:
            applies_to = [st['subtype_id'] for st in k_parsed]
        else:
            applies_to = ['N.A']
            warnings.append(
                'Row {}: blank Col K for "{}" on {} — defaulted to N.A.'.format(
                    row_num, property_name, col_j)
            )

        is_proj_info = (
            col_e is not None and _u(col_e).strip().upper() == 'N.A'
        )

        applies_to_key = tuple(sorted(applies_to))
        key = (property_name, col_j, applies_to_key)

        if key in params_dict:
            if col_b and col_b not in params_dict[key]['agency']:
                params_dict[key]['agency'].append(col_b)
            # CX Preflight: keep every discipline that uses the row, not only the first one,
            # so an Architecture-only file still gets parameters it shares with External Works.
            if col_i and col_i not in params_dict[key]['disciplines']:
                params_dict[key]['disciplines'].append(col_i)
        else:
            params_dict[key] = {
                'property_name':          property_name,
                'display_name':           display_name,
                'ifc_entity':             col_j,
                'applies_to':             list(applies_to),
                'component':              col_c,
                'agency':                 [col_b] if col_b else [],
                'discipline':             col_i,
                'disciplines':            [col_i] if col_i else [],
                'property_type':          col_n,
                'unit':                   col_o,
                'accepted_values':        _parse_accepted_values(col_q),
                'sample_value':           clean(col_r),
                'material_set':           clean(col_p),
                'is_project_information': is_proj_info,
                'gateway':                None,
            }
            if rsp_extra is not None:
                params_dict[key].update({
                    'revit_categories': [], 'rsp_rows': [], 'rsp_priority': [],
                    'rsp_typology': [], 'rsp_category': [], 'rsp_comment': [],
                })
        if rsp_extra is not None:
            _merge_rsp(params_dict[key], rsp_extra[row_index])

    parameters = list(params_dict.values())

    # ── Space Values ─────────────────────────────────────────────────────
    space_values = {}
    for row in wb.iter_rows('RSP Space Values' if rsp else 'Space Values', min_row=2):
        if len(row) >= 2 and row[0] and row[1]:
            prop = _u(row[0]).strip()
            val  = _u(row[1]).strip()
            space_values.setdefault(prop, [])
            if val not in space_values[prop]:
                space_values[prop].append(val)

    wb.close()

    # ── Assemble + write config ───────────────────────────────────────────
    config = {
        'metadata': {
            'source_file':         os.path.basename(excel_path),
            'cop_edition':         cop_edition,
            'generated_at':        datetime.now().strftime('%Y-%m-%dT%H:%M:%S'),
            'version_note':        version_note,
            'latest_mapping_date': latest_date.strftime('%Y-%m-%d') if latest_date else None,
            'source':              'RSP CX Mapping' if rsp else 'IFC-SG mapping',
            'dropped_parameters':  dropped,
        },
        'ifc_types':    ifc_types,
        'parameters':   parameters,
        'space_values': space_values,
    }

    # ── Sanitise + write JSON ─────────────────────────────────────────────
    # IronPython 2.7's json encoder calls py_encode_basestring_ascii even
    # when ensure_ascii=False, which crashes on byte strings containing
    # non-ASCII bytes (e.g. ç in BeamFaçade).
    # Fix: (1) recursively coerce every string in the config to unicode,
    #      (2) use ensure_ascii=True so the output is pure 7-bit ASCII
    #          with \uXXXX escapes — no codec issues at all.
    def _sanitize(obj):
        if isinstance(obj, dict):
            return dict((_sanitize(k), _sanitize(v)) for k, v in obj.items())
        if isinstance(obj, list):
            return [_sanitize(item) for item in obj]
        if isinstance(obj, _BINARY_TYPE):
            return obj.decode('utf-8')
        return obj

    json_text = json.dumps(_sanitize(config), indent=2, ensure_ascii=True)
    with open(output_path, 'w') as f:
        f.write(json_text)

    # ── Summary ───────────────────────────────────────────────────────────
    from collections import Counter
    counts = Counter(p['ifc_entity'] for p in parameters)
    print('')
    print('=' * 60)
    print('  Config written: {}'.format(output_path))
    print('=' * 60)
    print('  IFC type entries : {}'.format(len(ifc_types)))
    print('  Parameters       : {}'.format(len(parameters)))
    print('  Space value sets : {}'.format(len(space_values)))
    print('')
    print('  Parameters by IFC entity:')
    for entity, n in sorted(counts.items()):
        print('    {:<40} {:>4}'.format(entity, n))
    if warnings:
        print('')
        print('  WARNINGS ({}):'.format(len(warnings)))
        for w in warnings[:10]:
            print('    [WARN] {}'.format(w))
        if len(warnings) > 10:
            print('    ... and {} more.'.format(len(warnings) - 10))
    print('=' * 60)

    return config


# ===========================================================================
# Entry point
# ===========================================================================
if __name__ == '__main__':
    excel_path  = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_EXCEL
    output_path = sys.argv[2] if len(sys.argv) > 2 else DEFAULT_OUTPUT

    if not os.path.exists(excel_path):
        print('ERROR: Excel not found: {}'.format(excel_path))
        sys.exit(1)

    # 4th argument "rsp": read the "RSP CX Pilot Mapping" sheet of RSP CX Mapping.xlsx.
    parse(excel_path, output_path, sys.argv[3] if len(sys.argv) > 3 else None,
          rsp=len(sys.argv) > 4 and sys.argv[4].lower() == 'rsp')
