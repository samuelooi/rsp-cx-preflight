# -*- coding: utf-8 -*-
"""
Unattended parity run, for the pyRevit CLI:

    pyrevit run tools\\parity\\run_parity.py "<model.rvt>" --revit=2025

Opens the model detached (worksets kept, nothing saved), writes both parity files
(see lib/cxparity.py) and a run log next to them, then closes the model.
Needs the CxParity extension installed and the add-in deployed for that Revit.
"""
import os
import sys
import io
import traceback
import datetime

import System
from Autodesk.Revit import DB

LIB = os.path.join(os.environ['APPDATA'], 'pyRevit', 'Extensions', 'CxParity.extension', 'lib')
if LIB not in sys.path:
    sys.path.append(LIB)
import cxparity

log_path = os.path.join(cxparity.folder(), u'run_parity.log')
log = io.open(log_path, 'a', encoding='utf-8')


def say(msg):
    log.write(u'{} {}\n'.format(datetime.datetime.now().strftime('%H:%M:%S'), msg))
    log.flush()


app = __revit__.Application if hasattr(__revit__, 'Application') else __revit__
say(u'start · Revit {} · models {}'.format(app.VersionNumber, list(__models__)))

for model in __models__:
    doc = None
    try:
        opts = DB.OpenOptions()
        opts.DetachFromCentralOption = DB.DetachFromCentralOption.DetachAndPreserveWorksets
        opts.Audit = False
        mp = DB.ModelPathUtils.ConvertUserVisiblePathToModelPath(model)
        say(u'opening {}'.format(model))
        try:
            doc = app.OpenDocumentFile(mp, opts)
        except Exception as ex:
            say(u'detached open failed ({}); opening as is'.format(ex))
            opts.DetachFromCentralOption = DB.DetachFromCentralOption.DoNotDetach
            doc = app.OpenDocumentFile(mp, opts)
        say(u'opened "{}"'.format(doc.Title))
        path, lines = cxparity.dump_pyrevit(doc)
        say(u'pyRevit file {}'.format(path))
        for l in lines:
            say(u'  ' + l)
        cpath, secs = cxparity.dump_addin(doc)
        say(u'add-in file {} ({:.1f} s)'.format(cpath, secs))
    except Exception:
        say(u'FAILED\n' + traceback.format_exc())
    finally:
        if doc is not None:
            try:
                doc.Close(False)
            except Exception:
                pass

say(u'done')
log.close()
