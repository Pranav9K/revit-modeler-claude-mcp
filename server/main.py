"""Dependency-free, local MCP stdio bridge for Revit 2024 (Python 3.10+)."""
import json
import math
import os
from pathlib import Path
import queue
import re
import sys
import threading
import time


TOOLS = json.loads(Path(__file__).with_name('tool-catalog.json').read_text(encoding='utf-8'))
BY_NAME = {tool['name']: tool for tool in TOOLS}
VERSIONS = {'2025-11-25', '2025-06-18', '2025-03-26', '2024-11-05'}


def check(schema, value, path):
    kind = schema.get('type')

    if not kind and 'anyOf' in schema:
        for option in schema['anyOf']:
            candidate = option['type']
            if ((candidate == 'string' and isinstance(value, str)) or
                (candidate == 'boolean' and type(value) is bool) or
                (candidate == 'number' and type(value) in (float, int))):
                return check(option, value, path)
        raise ValueError(path + ' has the wrong value type.')
    
    if 'enum' in schema and value not in schema['enum']:
        raise ValueError(path + ' must be one of ' + ', '.join(schema['enum']))
    
    if kind == 'object':
        if not isinstance(value, dict):
            raise ValueError(path + ' must be an object.')
        if len(value) < schema.get('minProperties', 0):
            raise ValueError(path + ' requires at least one field.')
        properties = schema.get('properties', {})
        for key in schema.get('required', []):
            if key not in value:
                raise ValueError(path + ' requires ' + key + '.')
        for key, entry in value.items():
            if key not in properties:
                raise ValueError(path + ' contains an unknown field: ' + key)
            check(properties[key], entry, path + '.' + key)
        if 'anyOf' in schema and not any(all(k in value for k in option['required']) for option in schema['anyOf']):
            raise ValueError(path + ' requires one of ' + ' or '.join(', '.join(o['required']) for o in schema['anyOf']) + '.')

    elif kind == 'array':
        if not isinstance(value, list) or len(value) < schema.get('minItems', 0) or len(value) > schema.get('maxItems', float('inf')):
            raise ValueError(path + ' has an invalid number of coordinates or vertices.')
        for i, entry in enumerate(value):
            check(schema['items'], entry, path + '[' + str(i) + ']')

    elif kind in ('number', 'integer'):
        if type(value) not in ((int,) if kind == 'integer' else (int, float)) or not math.isfinite(value):
            raise ValueError(path + ' must be a finite ' + kind + '.')
        if kind == 'integer' and abs(value) > 9007199254740991:
            raise ValueError(path + ' must be a safe integer.')
        if ('minimum' in schema and value < schema['minimum'] or
            'exclusiveMinimum' in schema and value <= schema['exclusiveMinimum'] or
            'maximum' in schema and value > schema['maximum']):
            raise ValueError(path + ' is outside the advertised range.')
        
    elif kind == 'boolean':
        if type(value) is not bool:
            raise ValueError(path + ' must be a boolean.')
        
    elif kind == 'string':
        if (not isinstance(value, str) or len(value.strip()) < schema.get('minLength', 0) or
            len(value) > schema.get('maxLength', float('inf')) or
            ('pattern' in schema and not re.search(schema['pattern'], value))):
            raise ValueError(path + ' must be a valid string.')



def profile_check(points):
    if len({tuple(p) for p in points}) != len(points):
        raise ValueError('Polygon vertices must be distinct. Closure is automatic.')
    
    def turn(a, b, c):
        return (b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])
    
    def intersects(a, b, c, d):
        if any(max(a[i], b[i]) < min(c[i], d[i]) or max(c[i], d[i]) < min(a[i], b[i]) for i in (0, 1)):
            return False
        return turn(a,b,c)*turn(a,b,d) <= 0 and turn(c,d,a)*turn(c,d,b) <= 0
    
    n = len(points)
    for i in range(n):
        a,b,c = points[i],points[(i+1)%n],points[(i+2)%n]
        if turn(a,b,c) == 0 and (b[0]-a[0])*(c[0]-b[0])+(b[1]-a[1])*(c[1]-b[1]) < 0:
            raise ValueError('Consecutive polygon edges overlap.')
        for j in range(i+2,n):
            if i == 0 and j == n-1:
                continue
            if intersects(a,b,points[j],points[(j+1)%n]):
                raise ValueError('Polygon edges must not intersect.')



def validate(name, arguments):
    definition = BY_NAME.get(name)

    if definition is None:
        raise ValueError('Unknown modeling tool: ' + str(name))
    check(definition['inputSchema'], arguments, 'arguments')

    if name == 'query_elements':
        predicates = sum(key in arguments for key in ('value', 'is_empty'))
        if predicates != int('parameter' in arguments):
            raise ValueError('A parameter filter requires parameter and exactly one of value or is_empty.')

    if name == 'set_view_range':
        for plane_name, plane in arguments['range'].items():
            if plane['level_id'] == 'unlimited':
                if plane_name == 'cut_plane' or plane['offset_m'] != 0:
                    raise ValueError('Unlimited requires offset_m 0 and a top, bottom or view_depth plane.')
        # Keep the add-in's operation signature stable if a client reorders JSON fields on retry.
        arguments = {**arguments, 'range': {
            plane_name: {key: arguments['range'][plane_name][key] for key in ('level_id', 'offset_m')}
            for plane_name in definition['inputSchema']['properties']['range']['properties']
            if plane_name in arguments['range']}}
        
    if name == 'open_plan_region_editor':
        if (arguments['action'] == 'edit') != ('region_id' in arguments):
            raise ValueError('Use action create without region_id, or action edit with region_id.')
        
    if 'profile_m' in arguments:
        profile_check(arguments['profile_m'])

    if name in ('create_prismatic_member', 'create_round_solid', 'create_structural_beam', 'create_structural_brace'):
        if arguments['start_m'] == arguments['end_m']:
            raise ValueError('The start and end points must define a nonzero 3D axis.')
    if name == 'create_round_solid' and arguments['start_radius_m'] == arguments['end_radius_m'] == 0:
        raise ValueError('At least one radius must be positive.')

    if name in ('create_cable_tray_run', 'create_conduit_run'):
        points = arguments['path_m']
        previous = None
        for start, end in zip(points, points[1:]):
            leg = [b - a for a, b in zip(start, end)]
            length = math.hypot(*leg)
            if length < 0.00254:
                raise ValueError('Every route leg must be at least 2.54 mm long.')
            direction = [n / length for n in leg]
            if previous and abs(sum(a*b for a, b in zip(previous, direction))) >= 1 - 1e-12:
                raise ValueError('Interior route points must form bends. Remove straight or reversing waypoints.')
            previous = direction

    if 'wall_ids' in arguments and arguments['wall_ids'][0] == arguments['wall_ids'][1]:
        raise ValueError('Choose two distinct walls.')
    
    if name in ('create_wall_dimension','create_reference_dimension') and arguments['baseline_start_m'] == arguments['baseline_end_m']:
        raise ValueError('The dimension baseline must have length.')
    
    if name == 'create_reference_dimension' and arguments['references'][0] == arguments['references'][1]:
        raise ValueError('Use two distinct references.')
    
    if name in ('create_wall','draw_wall') and math.dist(arguments['start_m'], arguments['end_m']) < 0.05:
        raise ValueError('Wall length must be at least 50 mm.')
    
    if 'min_text_size_mm' in arguments and 'text_size_mm' in arguments:
        if arguments['min_text_size_mm'] > arguments['text_size_mm']:
            raise ValueError('min_text_size_mm cannot exceed text_size_mm.')
        
    if 'min_text_size_mm' in arguments or 'fallback_type_id' in arguments:
        exact_default = 'tag_xy_m' in arguments or 'note_xy_m' in arguments
        if arguments.get('placement', 'exact' if exact_default else 'auto') == 'exact':
            raise ValueError('Size fallbacks require automatic placement.')
        
    if name == 'layout_annotations':
        if any(k in arguments for k in ('text_size_mm', 'min_text_size_mm')) and any(
                k in arguments for k in ('annotation_type_id', 'fallback_type_id')):
            raise ValueError('Choose text height for notes or compatible family types for tags and symbols.')
        
    symbol = name == 'create_annotation_tag' and arguments.get('mode') == 'annotation_symbol'
    if name == 'create_text_note' or symbol:
        xy_key = 'tag_xy_m' if symbol else 'note_xy_m'
        callout = name == 'create_text_note' and (
            arguments.get('note_style') == 'tray_callout' or 'leader_end_xy_m' in arguments)
        if callout:
            if arguments.get('note_style', 'tray_callout') != 'tray_callout':
                raise ValueError('A note leader requires tray_callout style.')
            if 'anchor_element_id' not in arguments and 'leader_end_xy_m' not in arguments:
                raise ValueError('A tray callout needs an anchor or leader_end_xy_m.')
            if any(not row.strip() for row in arguments['text'].replace('\r\n', '\n').replace('\r', '\n').split('\n')):
                raise ValueError('Supply one nonempty line per callout row.')
        elif (xy_key in arguments) == ('anchor_element_id' in arguments):
            raise ValueError('Supply either anchor_element_id or ' + xy_key + '.')
        if 'link_instance_id' in arguments and 'anchor_element_id' not in arguments:
            raise ValueError('A linked placement anchor requires anchor_element_id.')
        
    if name == 'create_annotation_tag':
        if arguments.get('mode', 'element_tag') == 'element_tag':
            if 'element_id' not in arguments:
                raise ValueError('element_tag requires element_id.')
            if 'anchor_element_id' in arguments:
                raise ValueError('The tagged element already provides the placement anchor.')
            if 'text_parameter_name' in arguments or 'text' in arguments:
                raise ValueError('Custom label text requires annotation_symbol mode.')
        else:
            if 'tag_type_id' not in arguments:
                raise ValueError('annotation_symbol requires tag_type_id.')
            if 'support_layout' in arguments:
                raise ValueError('Support layout applies to element tags.')
            if any(key in arguments for key in ('element_id', 'leader_anchor_xy_m')):
                raise ValueError('annotation_symbol uses a placement anchor and has no tag leader.')
            if ('text_parameter_name' in arguments) != ('text' in arguments):
                raise ValueError('Supply text_parameter_name and text together.')
    return {key: arguments[key] for key in definition['inputSchema']['properties'] if key in arguments}


def _open_pipe(path):
    for attempt in range(51):
        try:
            return open(path, 'r+b', buffering=0)
        except OSError as exc:
            winerror = getattr(exc, 'winerror', None)
            busy = winerror == 231 or exc.errno == 22
            unavailable = isinstance(exc, FileNotFoundError) or winerror in (2, 87)
            if busy and attempt < 50:
                time.sleep(.1)
            elif unavailable and attempt < 10:
                time.sleep(.075)
            elif busy:
                raise RuntimeError('The Revit Modeler pipe is busy. Finish the current Revit operation or modal dialog and retry. If it remains busy, save the project as appropriate and restart Revit.') from exc
            elif unavailable:
                raise RuntimeError('Cannot connect to Revit. Open Revit 2024 with the modeling add-in loaded and retry.') from exc
            else:
                raise RuntimeError(str(exc)) from exc


def _pipe_call(path, name, args, result):
    try:
        # LocalPipe.cs uses one newline-framed request and waits for an ack before disconnect.
        with _open_pipe(path) as pipe:
            pipe.write((json.dumps({'tool': name, 'args': args}, ensure_ascii=False, separators=(',', ':')) + '\n').encode('utf-8'))
            chunks = bytearray()
            while len(chunks) < 2_000_000:
                block = pipe.read(4096)
                if not block:
                    raise RuntimeError('Revit closed the connection before a complete reply.')
                chunks.extend(block)
                if b'\n' in block:
                    pipe.write(b'\n')
                    reply = json.loads(chunks.split(b'\n', 1)[0])
                    if reply.get('ok') is not True:
                        raise RuntimeError(reply.get('error') or 'Revit rejected the request.')
                    result.put((True, reply['result']))
                    return
            raise RuntimeError('Bridge response exceeded the size limit.')
    except OSError as exc:
        result.put((False, RuntimeError(f'Revit pipe I/O failed: {exc}. The edit outcome may be unknown. Inspect the model before retrying.')))
    except Exception as exc:
        result.put((False, exc))


def invoke_pipe(name, args):
    pipe_name = os.environ.get('REVIT_MODELER_PIPE', 'RevitModeler.2024')
    if not re.fullmatch(r'[a-zA-Z0-9_.-]{1,100}', pipe_name):
        raise ValueError('Invalid REVIT_MODELER_PIPE name.')
    path = '\\\\.\\pipe\\' + pipe_name
    response = queue.Queue(maxsize=1)
    threading.Thread(target=_pipe_call, args=(path, name, args, response), daemon=True).start()
    try:
        ok, value = response.get(timeout=60)
    except queue.Empty as exc:
        raise RuntimeError('Revit response timed out. The edit outcome may be unknown. Inspect the model before retrying. For tools with operation_id, retry only with the same ID and identical arguments.') from exc
    if ok:
        return value
    raise value


def send(message):
    sys.stdout.write(json.dumps(message, ensure_ascii=False, separators=(',', ':')) + '\n')
    sys.stdout.flush()


def handle(line):
    try:
        request = json.loads(line)
    except ValueError:
        return send({'jsonrpc':'2.0','id':None,'error':{'code':-32700,'message':'Invalid JSON.'}})
    if not isinstance(request, dict) or request.get('jsonrpc') != '2.0' or not isinstance(request.get('method'), str):
        return send({'jsonrpc':'2.0','id':request.get('id') if isinstance(request,dict) else None,'error':{'code':-32600,'message':'Invalid request.'}})
    if 'id' not in request:
        return
    reply = {'jsonrpc':'2.0','id':request['id']}
    method = request['method']
    if method == 'initialize':
        params = request.get('params') or {}
        requested = params.get('protocolVersion') if isinstance(params, dict) else None
        reply['result'] = {'protocolVersion':requested if isinstance(requested, str) and requested in VERSIONS else '2025-11-25',
                           'capabilities':{'tools':{}},'serverInfo':{'name':'revit-modeler','version':'1.0.0'}}
    elif method == 'ping':
        reply['result'] = {}
    elif method == 'tools/list':
        reply['result'] = {'tools':TOOLS}
    elif method == 'tools/call':
        try:
            params = request.get('params') or {}
            name = params.get('name')
            args = validate(name, params.get('arguments', {}))
            value = invoke_pipe(name,args)
            reply['result'] = {'content':[{'type':'text','text':json.dumps(value,ensure_ascii=False,separators=(',',':'))}]}
        except Exception as exc:
            reply['result'] = {'isError':True,'content':[{'type':'text','text':str(exc)}]}
    else:
        reply['error'] = {'code':-32601,'message':'Method not found.'}
    send(reply)


if __name__ == '__main__':
    # MCP stdio is UTF-8 even when Windows selects a legacy code page for redirected pipes.
    sys.stdin.reconfigure(encoding='utf-8')
    sys.stdout.reconfigure(encoding='utf-8')
    for line in sys.stdin:
        handle(line)
