# -*- coding: utf-8 -*-
"""
Writes both parity files for RSP CX Preflight on the open model:
  <model>.pyrevit.json    the pyRevit FlightDeck audit and Pre-export Gate checks
  <model>.preflight.json  the C# add-in's run, in the same Revit session
to Documents\\CxPreflight\\parity. Read-only: nothing in the model changes.
"""
__title__ = 'Dump\nParity'
__doc__ = 'Write both parity files (pyRevit and the C# add-in) for the open model. Read-only.'

from pyrevit import revit, script
import cxparity

out = script.get_output()
doc = revit.doc

path, lines = cxparity.dump_pyrevit(doc)
for l in lines:
    out.print_md(l)
out.print_md(u'pyRevit file: `{}`'.format(path))

try:
    cpath, secs = cxparity.dump_addin(doc)
    out.print_md(u'Add-in file: `{}` ({:.1f} s)'.format(cpath, secs))
except Exception as ex:
    out.print_md(u'**Add-in dump failed:** {}'.format(ex))
