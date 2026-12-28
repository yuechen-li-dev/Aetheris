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


def process(app, path):
    data = path.read_bytes()
    request = json.loads(data.decode('utf-8-sig'))
    if request.get('schema') != 'aetheris.exchange/1' or request.get('provider') != 'fusion':
        raise ValueError('Choose request.json from an Aetheris Fusion job.')
    items = request['items']
    if not 1 <= len(items) <= 64:
        raise ValueError('Expected between 1 and 64 inputs.')
    folder = path.parent
    receipt = folder / 'fusion.json'
    if receipt.exists():
        raise ValueError('This job has already run. Qualify it or prepare a new job.')
    manager = fusion.TemporaryBRepManager.get()
    report = dict(schema='aetheris.fusion/1', requestSha256=hashlib.sha256(data).hexdigest(), version=app.version,
                  capabilities=dict(read=hasattr(manager, 'createFromFile'),
                                    sample=hasattr(manager, 'exportToFile'),
                                    step=hasattr(fusion.ExportManager, 'createSTEPExportOptions')), items=[])
    previous = app.activeDocument
    try:
        for i, item in enumerate(items):
            try:
                result = translate(app, manager, folder, item, i, request['sample'])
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
