"""One-shot Fusion script. No saved design, cloud upload, command listener or startup hook."""
import hashlib
import json
import math
from pathlib import Path
import traceback

import adsk.core as core
import adsk.fusion as fusion


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stats(body):
    if not body.isSolid:
        raise ValueError('A closed solid is required. Sew open sheets in the source CAD system.')
    p = body.getPhysicalProperties(fusion.CalculationAccuracy.VeryHighCalculationAccuracy)
    if not (p.volume > 0 and p.area > 0):
        raise ValueError('The attached solid returned invalid mass properties.')
    box = body.preciseBoundingBox
    return dict(volume=p.volume * 1000, area=p.area * 100,
                bounds=[v * 10 for pt in (box.minPoint, box.maxPoint) for v in pt.asArray()],
                centroid=[v * 10 for v in p.centerOfMass.asArray()], faces=body.faces.count)


def sample(manager):
    # Fusion's internal lengths are centimetres. Asymmetric placement exposes frame errors.
    point, vector = core.Point3D.create, core.Vector3D.create
    box = core.OrientedBoundingBox3D.create(point(0, 0, 0), vector(1, 0, 0), vector(0, 1, 0), 4, 2.6, .8)
    plate = manager.createBox(box)
    drill = manager.createCylinderOrCone(point(.6, .3, -1), .3, point(.6, .3, 1), .3)
    if not manager.booleanOperation(plate, drill, fusion.BooleanTypes.DifferenceBooleanType):
        raise ValueError('Fusion could not construct the sample bore.')
    return plate


def unit_mm(source):
    # SAT and SMT text headers store millimetres per model unit on line three.
    with source.open('rb') as stream:
        for _ in range(3):
            line = stream.readline(65537)
            if not line.endswith(b'\n') or len(line) > 65536:
                raise ValueError('Expected a three-line text SAT or SMT header.')
    try:
        scale = float(line.split()[0])
    except (ValueError, IndexError):
        scale = None
    if not scale or not math.isfinite(scale) or scale <= 0:
        raise ValueError('No positive mm per unit in the header. Specify units in the source CAD and re-export.')
    return scale


def translate(app, manager, folder, item, index, example):
    ext = item['format']
    if ext not in ('sat', 'smt'):
        raise ValueError('Expected a SAT or SMT input.')
    source = folder / f'{index}.{ext}'
    step = folder / f'{index}.step'

    if example:
        body = sample(manager)

        if source.exists() or not manager.exportToFile([body], str(source)):
            raise ValueError('Could not write the Fusion specimen. Prepare a new job.')
    sha = digest(source)
    if not example and sha != item['sha256']:
        raise ValueError('The input changed. Prepare a new job.')
    mm = unit_mm(source)
    bodies = manager.createFromFile(str(source))
    if bodies is None or bodies.count != 1:
        raise ValueError('Expected one body. Export a single SAT v7 or SMT solid.')
    body = bodies.item(0)
    # createFromFile exposes raw coordinates as centimetres even for SAT in mm.
    if mm != 10:
        matrix = core.Matrix3D.create()
        for axis in range(3):
            matrix.setCell(axis, axis, mm / 10)
        if not manager.transform(body, matrix):
            raise ValueError('Fusion could not apply the file unit scale.')

    if digest(source) != sha:
        raise ValueError('The input changed during translation.')
    if step.exists():
        raise ValueError('STEP already exists. Prepare a new job.')
    doc = app.documents.add(core.DocumentTypes.FusionDesignDocumentType)
    try:
        design = fusion.Design.cast(doc.products.itemByProductType('DesignProductType'))
        design.designType = fusion.DesignTypes.DirectDesignType
        attached = design.rootComponent.bRepBodies.add(body)
        if not attached:
            raise ValueError('Unable to transfer solid into the temporary design.')
        # Transient bodies can return zero mass properties even for closed solids.
        measured = stats(attached)
        writer = design.exportManager
        options = writer.createSTEPExportOptions(str(step), design.rootComponent)
        if not writer.execute(options) or not step.is_file():
            raise ValueError('Fusion STEP export failed. Check export availability in this edition.')
    finally:
        doc.close(False)
    return dict(index=index, sha256=sha, stepSha256=digest(step), mmPerUnit=mm, measured=measured)


def outbound(app, folder, item):
    source = folder / '0.input.step'
    native = folder / '0.f3d'
    step = folder / '0.step'
    sha = digest(source)
    if item['format'] != 'ap242' or sha != item['sha256']:
        raise ValueError('The staged AP242 changed. Prepare a new job.')
    if native.exists() or step.exists():
        raise ValueError('Outputs already exist. Prepare a fresh job.')

    def transfer(options, output, archive):
        doc = app.importManager.importToNewDocument(options)
        if not doc:
            raise ValueError('Fusion could not import the local file into a new document.')
        try:
            design = fusion.Design.cast(doc.products.itemByProductType('DesignProductType'))
            root = design.rootComponent
            bodies = list(root.bRepBodies)
            for occurrence in root.allOccurrences:
                bodies.extend(occurrence.bRepBodies)
            if len(bodies) != 1:
                raise ValueError('Expected exactly one solid. Export a single part.')
            measured = stats(bodies[0])
            writer = design.exportManager
            export = (writer.createFusionArchiveExportOptions(str(output)) if archive
                      else writer.createSTEPExportOptions(str(output), root))
            if output.exists() or not writer.execute(export) or not output.is_file() or not output.stat().st_size:
                raise ValueError(f'Fusion could not export {output.name}. Check local export availability.')
            return measured
        finally:
            doc.close(False)

    transfer(app.importManager.createSTEPImportOptions(str(source)), native, True)
    native_sha = digest(native)
    measured = transfer(app.importManager.createFusionArchiveImportOptions(str(native)), step, False)
    if digest(source) != sha or digest(native) != native_sha:
        raise ValueError('A file changed during translation.')
    return dict(index=0, sha256=sha, nativeSha256=native_sha, stepSha256=digest(step), mmPerUnit=10,
                measured=measured)


def process(app, path):
    data = path.read_bytes()
    request = json.loads(data.decode('utf-8-sig'))
    sending = request.get('direction') == 'out' and request.get('schema') == 'aetheris.exchange/2'
    incoming = request.get('direction', 'in') == 'in' and request.get('schema') == 'aetheris.exchange/1'
    if not (sending or incoming) or request.get('provider') != 'fusion' or path.name != 'request.json':
        raise ValueError('Choose request.json from an Aetheris Fusion job.')
    items = request['items']
    if sending and (len(items) != 1 or request['sample']):
        raise ValueError('Choose an outbound job for one AP242 part.')
    if not 1 <= len(items) <= 64:
        raise ValueError('Expected between 1 and 64 inputs.')
    folder = path.parent
    receipt = folder / 'fusion.json'
    if receipt.exists():
        raise ValueError('This job has already run. Qualify it or prepare a new job.')
    manager = fusion.TemporaryBRepManager.get()
    report = dict(schema='aetheris.fusion/2' if sending else 'aetheris.fusion/1',
                  requestSha256=hashlib.sha256(data).hexdigest(), version=app.version,
                  capabilities=dict(read=hasattr(manager, 'createFromFile'),
                                    sample=hasattr(manager, 'exportToFile'),
                                    step=hasattr(fusion.ExportManager, 'createSTEPExportOptions')), items=[])
    previous = app.activeDocument
    try:
        for i, item in enumerate(items):
            try:
                result = (outbound(app, folder, item) if sending
                          else translate(app, manager, folder, item, i, request['sample']))
            except Exception:
                result = dict(index=i, error=traceback.format_exc())
            report['items'].append(result)
    finally:
        if previous and previous.isValid:
            previous.activate()
    with receipt.open('x', encoding='utf-8') as stream:
        json.dump(report, stream, indent=2, allow_nan=False)
    return sum('error' not in item for item in report['items']), len(items)


def run(context):
    app = core.Application.get()
    try:
        picker = app.userInterface.createFileDialog()
        picker.title = 'Choose an Aetheris exchange request'
        picker.filter = 'Aetheris exchange (request.json);;All files (*.*)'
        if picker.showOpen() != core.DialogResults.DialogOK:
            return
        path = Path(picker.filename)
        good, total = process(app, path)
        app.log(f'Aetheris Exchange: {good}/{total} translated. See {path.parent / "fusion.json"}')
        if good != total:
            app.userInterface.messageBox(f'{good}/{total} translated. See fusion.json in the job folder for details.')
    except Exception:
        app.userInterface.messageBox(traceback.format_exc(), 'Aetheris Exchange')
