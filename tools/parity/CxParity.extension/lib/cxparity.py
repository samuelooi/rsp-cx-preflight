# -*- coding: utf-8 -*-
"""
Parity dumps for RSP CX Preflight (the C# rebuild of the pyRevit FlightDeck).

    dump_pyrevit(doc) -> path   runs the pyRevit FlightDeck audit and Pre-export Gate checks
    dump_addin(doc)   -> path   asks the C# add-in, loaded in this Revit, to do the same

Both write Documents\\CxPreflight\\parity\\<model>.<producer>.json in one format
(cx-preflight-parity/params-audit, version 2). Read-only: nothing in the model changes.
No pyrevit imports, so `pyrevit run` can use it as well as the ribbon button.
"""
import io
import os
import sys
import json
import time
import hashlib
import datetime

import System

FLIGHTDECK_LIB = os.path.join(os.environ['APPDATA'], 'pyRevit', 'Extensions', 'RSP_CXFlightDeck.extension', 'lib')
if FLIGHTDECK_LIB not in sys.path:
    sys.path.append(FLIGHTDECK_LIB)

import cxfd
from cxfd import params, ifcclass, checks, ifcexport, checklist as ck
from cxfd import revitutil as ru
from Autodesk.Revit import DB


def folder():
    f = os.path.join(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), 'CxPreflight', 'parity')
    if not os.path.isdir(f):
        os.makedirs(f)
    return f


def safe_name(title):
    bad = set(System.IO.Path.GetInvalidFileNameChars())
    return u''.join(u'_' if c in bad else c for c in title)


def sha256(path):
    if not path or not os.path.isfile(path):
        return None
    with open(path, 'rb') as fh:
        return hashlib.sha256(fh.read()).hexdigest()


def category_names(d):
    """Lower-case top-level category name -> OST_ name, as the C# reader builds it."""
    m = {}
    for c in d.Settings.Categories:
        n = ru.bic_name(c)
        if n:
            m[c.Name.lower()] = n
    return m


def export_view(d):
    """The export view the add-in picks: ui.pick_3d_view's first entry ('ifc' in the name first, then by name)."""
    views = [v for v in DB.FilteredElementCollector(d).OfClass(DB.View3D) if not v.IsTemplate]
    views = sorted(views, key=lambda v: (0 if 'ifc' in v.Name.lower() else 1, v.Name))
    return views[0] if views else None


def result_json(r):
    """A cxfd Result in the add-in's CheckResult shape: status split off, element lists as ids."""
    has_status = bool(r.columns) and r.columns[0] == 'Status'
    rows = []
    for row in r.rows:
        status = row[0] if has_status else 'pass'
        cells, ids = [], []
        for c in (row[1:] if has_status else row):
            if isinstance(c, checks.Ids):
                ids = [ru.eid_int(i) for i in c]
            else:
                cells.append(c if isinstance(c, basestring) else unicode(c))
        rows.append({'status': status, 'cells': cells, 'ids': ids})
    return {'id': r.id, 'title': r.title, 'status': r.status, 'headline': r.headline,
            'counts': dict((k, float(v)) for k, v in r.counts.items()), 'notes': list(r.notes), 'rows': rows}


def dump_pyrevit(doc):
    """Runs the pyRevit audit (as the Setup window) and the gate's checks (as Pre-export Gate). Returns (path, summary lines)."""
    t0 = time.time()
    ctx = cxfd.context(doc)
    elems = ck.collect_elements(doc, ctx.checklist) if ctx.checklist is not None else None
    index = ifcclass.build_index(doc, ctx.cfg, elems)
    res = params.audit(ctx, index)
    seconds = time.time() - t0

    t1 = time.time()
    view = export_view(doc)
    full_index = ifcclass.build_index(doc, ctx.cfg)
    settings_res, _setups = ifcexport.check(doc)
    results, verdict = checks.run_all(ctx, view=view, export_settings=settings_res, index=full_index)
    check_seconds = time.time() - t1

    groups = {}
    for _e, info in index:
        k = (info.entity, info.subtype, info.raw_subtype or '', info.category or '', bool(info.excluded), info.source)
        groups[k] = groups.get(k, 0) + 1

    bindings = []
    for name, b in params.project_bindings(doc).items():
        bindings.append({'name': name, 'kind': b['kind'], 'categories': sorted(b['cats']), 'shared': bool(b['shared'])})
    bindings.sort(key=lambda b: b['name'])

    data = {
        'format': 'cx-preflight-parity/params-audit',
        'version': 2,
        'producer': 'pyrevit cxfd ' + cxfd.__version__,
        'model': {'title': doc.Title},
        'createdAt': datetime.datetime.now().strftime('%Y-%m-%dT%H:%M:%S'),
        'durationSeconds': round(seconds + check_seconds, 2),
        'auditSeconds': round(seconds, 2),
        'checksSeconds': round(check_seconds, 2),
        'exportView': view.Name if view is not None else None,
        'checkedElements': len(full_index),
        'verdict': verdict,
        'checks': [result_json(r) for r in results],
        'ruleset': {
            'mappingSha256': sha256(ctx.cfg.path),
            'checklistSha256': sha256(ctx.checklist.path) if ctx.checklist is not None else None,
            'mappingPath': ctx.cfg.path,
            'checklistPath': ctx.checklist.path if ctx.checklist is not None else None,
        },
        'log': {'setup': ctx.log.get('setup'), 'checklist': ctx.log.get('checklist')},
        'categoryNames': category_names(doc),
        'bindings': bindings,
        'index': [{'entity': k[0], 'subtype': k[1], 'rawSubtype': k[2], 'category': k[3], 'excluded': k[4],
                   'source': k[5], 'count': n} for k, n in sorted(groups.items(), key=lambda kv: str(kv[0]))],
        'audit': {
            'total': res.counts['total'],
            'missing': res.counts['missing'],
            'partial': res.counts['partial'],
            'rows': [list(r) for r in res.rows],
        },
    }

    path = os.path.join(folder(), safe_name(doc.Title) + u'.pyrevit.json')
    with io.open(path, 'w', encoding='utf-8') as fh:
        fh.write(unicode(json.dumps(data, indent=2, ensure_ascii=False)))

    lines = [u'**{}**'.format(res.headline),
             u'Audit: {:,} elements in {:.1f} s · mapping {}'.format(len(index), seconds, ctx.cfg.path),
             u'Gate: **{}** · {} checks on {:,} elements in {:.1f} s · export view {}'.format(
                 verdict, len(results), len(full_index), check_seconds, view.Name if view is not None else '(none)')]
    lines += [u'- {} · {}: {}'.format(r.status.upper(), r.title, r.headline) for r in results]
    return path, lines


def dump_addin(doc):
    """Calls CxPreflight.Addin.Parity.Write(doc) in the add-in Revit loaded. Returns (path, seconds)."""
    asm = None
    for a in System.AppDomain.CurrentDomain.GetAssemblies():
        if a.GetName().Name == 'CxPreflight.Addin':
            asm = a
            break
    if asm is None:
        raise Exception('The RSP CX Preflight add-in is not loaded in this Revit.')
    t = asm.GetType('CxPreflight.Addin.Parity')
    if t is None:
        raise Exception('This build of the add-in has no Parity entry point; deploy the current build.')
    t0 = time.time()
    try:
        path = t.GetMethod('Write').Invoke(None, System.Array[System.Object]([doc]))
    except System.Reflection.TargetInvocationException as ex:
        raise Exception(u'The add-in failed: {} (details in {})'.format(
            ex.InnerException.Message, os.path.join(folder(), safe_name(doc.Title) + u'.preflight.error.txt')))
    return path, time.time() - t0
