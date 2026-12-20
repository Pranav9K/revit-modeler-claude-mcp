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
import uuid

if __package__:
    from .engineering import EngineeringInputs, UnresolvedTarget
else:
    from engineering import EngineeringInputs, UnresolvedTarget


TOOLS = json.loads(Path(__file__).with_name('tool-catalog.json').read_text(encoding='utf-8'))
BY_NAME = {tool['name']: tool for tool in TOOLS}
VERSIONS = {'2025-11-25', '2025-06-18', '2025-03-26', '2024-11-05'}


def check(schema, value, path):
    kind = schema.get('type')

    if not kind and 'anyOf' in schema:
        for option in schema['anyOf']:
            candidate = option['type']
            if ((candidate == 'string' and isinstance(value, str)) or
                (candidate == 'array' and isinstance(value, list)) or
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
                if schema.get('additionalProperties') is True:
                    continue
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



def ordered_fields(value):
    if isinstance(value, dict):
        return {key: ordered_fields(item) for key, item in sorted(value.items())}
    if isinstance(value, list):
        return [ordered_fields(item) for item in value]
    return value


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

    if name == 'set_view_filters':
        seen = set()
        for spec in arguments['filters']:
            if 'filter_id' in spec and {'name', 'categories', 'text_rule', 'element_ids'} & spec.keys():
                raise ValueError('Use filter_id or a named filter definition, not both.')
            if 'element_ids' in spec and {'categories', 'text_rule'} & spec.keys():
                raise ValueError('A selection-based filter uses element IDs instead of categories and text rules.')
            if 'element_ids' in spec and len(set(spec['element_ids'])) != len(spec['element_ids']):
                raise ValueError('A selection-based filter requires distinct element IDs.')
            identity = ('id', spec['filter_id']) if 'filter_id' in spec else ('name', spec['name'].strip().casefold())
            if identity in seen:
                raise ValueError('A view filter may appear only once per edit.')
            seen.add(identity)

    if name in ('set_view_filters', 'set_view_graphics'):
        # The add-in identifies replays by serialized arguments. Preserve array order and sort object fields.
        arguments = ordered_fields(arguments)

    if name in ('remove_view_filters', 'set_view_filter_order') and len(set(arguments['filter_ids'])) != len(arguments['filter_ids']):
        raise ValueError('A view filter may appear only once per edit.')

    if name == 'set_view_graphics':
        for field, identity in (('elements', 'element_id'), ('categories', 'category_id'), ('worksets', 'workset_id')):
            edits = arguments.get(field, [])
            if len({edit[identity] for edit in edits}) != len(edits):
                raise ValueError('Each target in ' + field + ' may appear only once per edit.')
        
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


GUIDANCE_TOOLS = {'find_revit_tools', 'prepare_revit_call'}
TASK_ALIASES = {
    'get_model_context': 'active project, open project, open model, project context',
    'get_selected_elements': 'selection, selected objects',
    'query_elements': 'empty support tags, blank parameter, missing support tag, filter by value',
    'get_bulk_parameters': 'read many parameters, bulk parameter read, selected element parameters',
    'get_view_tags': 'existing tag text, read labels',
    'get_view_filters': 'read view filters, list view filters, list filters, inspect graphics filters',
    'get_graphics_catalog': 'list line patterns, list fill patterns, drafting hatch patterns',
    'get_canvas_theme': 'get canvas theme, read canvas theme',
    'set_canvas_theme': 'dark canvas, change canvas theme, light canvas',
    'export_view_preview': 'export view preview, screenshot floor plan, render floor plan, preview plan graphics',
    'get_view_graphics': 'inspect view graphics, diagnose missing geometry, read workset visibility',
    'set_view_graphics': 'unhide elements, unhide cable trays, set visual style, change workset visibility, change category graphics',
    'find_hidden_view_elements': 'find hidden elements, list hidden cable trays, find explicitly hidden trays',
    'set_view_filter_order': 'reorder filters, set filter priority, change filter order',
    'get_view_link_display': 'read link display mode, inspect linked model graphics, read link visibility',
    'get_link_display_flags': 'read link underlay, read link halftone, inspect link checkboxes, link underlay capability',
    'set_link_display_flags': 'set link underlay, change link halftone, enable architectural link underlay, disable link underlay, change link checkboxes',
    'set_link_display_by_host_view': 'switch entire link display to host view, change overall link display mode',
    'set_link_view_filters_by_host_view': 'use host view filters, apply host filters to architectural link, preserve custom link settings, change only link view filters',
    'set_view_filters': 'add filters, apply filters, add view filters, change view filters, show cable trays using filters, wall background halftone',
    'remove_view_filters': 'remove filters, remove view filters, detach view filters',
    'get_element_grid_locations': 'nearest grid intersection, grid offsets',
    'create_prismatic_member': 'sloped solid, polygon section',
    'create_round_solid': 'cylinder, cone, taper, frustum',
    'create_structural_beam': 'place beam, steel beam',
    'create_structural_brace': 'place brace, diagonal bracing',
    'get_structural_framing_types': 'beam types, brace types, framing sections',
    'create_cable_tray_run': 'route cable tray',
    'create_conduit_run': 'route conduit',
    'create_text_note': 'place note, write text, tray callout',
    'create_annotation_tag': 'tag support, place tag',
    'layout_annotations': 'tidy tags, rearrange labels',
    'resolve_revit_target': 'resolve name, lookup id, identify target',
    'normalize_revit_dimensions': 'convert units, normalize dimensions, convert diameter, level elevation',
    'create_rectangular_room': 'build room, rectangular room',
}


def search_words(text):
    ignored = {'a', 'an', 'the', 'and', 'for', 'to', 'in', 'of', 'with', 'my', 'me', 'it',
               'revit', 'please', 'i', 'want', 'how', 'do', 'can', 'by', 'on', 'using',
               'is', 'this', 'that', 'what', 'which', 'are', 'some'}
    words = re.findall(r'[a-z0-9]+', text.lower())
    return {word.removesuffix('s') if len(word) > 3 else word for word in words if word not in ignored}


def find_revit_tools(task, read_only=False):
    words = search_words(task)
    ranked = []
    common = {'get', 'find', 'read', 'create', 'draw', 'place', 'list', 'set', 'element', 'tool'}
    exact = task.strip().lower()
    named_tool = re.fullmatch(r'(?:get|create|draw|find|set|delete|remove|move|query|place)_[a-z0-9_]+', exact)
    for tool in TOOLS:
        name = tool['name']
        if name in GUIDANCE_TOOLS or (read_only and not tool['annotations']['readOnlyHint']):
            continue
        if named_tool and name != exact:
            continue
        aliases = [search_words(phrase) for phrase in TASK_ALIASES.get(name, '').split(',') if phrase]
        name_hits = words & search_words(name)
        description_hits = words & search_words(tool['description'])
        # Prefer specific vocabulary to verbs shared by dozens of tools.
        score = 8 * len(name_hits - common) + len(description_hits - common)
        score += max((10 * len(alias) for alias in aliases if alias <= words), default=0)
        if exact == name:
            score += 1000
        if score:
            ranked.append((score + len(name_hits & common), name))
    results = []
    ranked.sort(key=lambda item: (-item[0], item[1]))
    for score, name in ranked[:3]:
        if score < ranked[0][0] / 3:
            break
        tool = BY_NAME[name]
        schema = tool['inputSchema']
        results.append({'tool': name, 'read_only': tool['annotations']['readOnlyHint'],
                        'summary': tool['description'].split('. ')[0].rstrip('.') + '.',
                        'required': schema.get('required', []),
                        'optional': [k for k in schema['properties'] if k not in schema.get('required', [])]})
    return {'matches': results, 'next': 'Choose a match and pass its tool name and known inputs to prepare_revit_call.'
            if results else 'No match in the available tools with these filters. Try a shorter task or use the full catalog.'}


def input_sources(name, fields):
    sources = []
    if fields & {'level', 'view_id'}:
        sources.append('get_model_context')
    if 'type_id' in fields:
        if name.startswith('create_structural_'):
            sources.append('get_structural_framing_types')
        elif name in ('create_cable_tray_run', 'create_conduit_run'):
            sources.append('get_electrical_routing_catalog')
        elif name.startswith('draw_'):
            sources.append('get_draw_catalog')
    if fields & {'element_id', 'elementId', 'element_ids', 'wall_ids', 'wall_id', 'annotation_ids', 'annotation_id'}:
        sources.append('get_selected_elements')
    if 'surface_reference' in fields:
        sources.append('find_spot_elevation_surfaces')
    if name in ('set_view_filters', 'remove_view_filters', 'set_view_filter_order') and fields & {'filters', 'filter_ids'}:
        sources.append('get_view_filters')
        if name == 'set_view_filters':
            sources.append('get_graphics_catalog')
    if name in ('get_view_graphics', 'set_view_graphics', 'find_hidden_view_elements') and fields & {'categories', 'category_ids', 'elements', 'worksets'}:
        sources.extend(('get_view_graphics', 'get_graphics_catalog') if name == 'set_view_graphics' else ('get_graphics_catalog',))
    if name in ('get_view_link_display', 'set_link_display_by_host_view', 'set_link_view_filters_by_host_view',
                'get_link_display_flags', 'set_link_display_flags') and 'link_instance_id' in fields:
        sources.append('get_current_view_elements')
    if 'references' in fields:
        sources.append('list_element_references')
    return [source for source in sources if source in BY_NAME]


def prepare_revit_call(tool, inputs=None):
    if tool not in BY_NAME or tool in GUIDANCE_TOOLS:
        raise ValueError('Choose an advertised Revit tool using find_revit_tools.')
    schema = BY_NAME[tool]['inputSchema']
    fields = schema['properties']
    args = dict(inputs or {})
    engineering = EngineeringInputs(lookup_target, args.get('document_id'))
    # Check supplied fields even when others are missing.
    for key, value in args.items():
        if key not in fields:
            return {'ready': False, 'error': 'Unknown field: ' + key, 'accepted_fields': list(fields)}
        try:
            args[key] = engineering.field(tool, key, value, fields[key], 'document_id' in fields,
                                          'link_instance_id' in args)
            check(fields[key], args[key], 'inputs.' + key)
        except UnresolvedTarget as exc:
            return {'ready': False, 'field': key, 'error': str(exc), 'resolution': exc.result}
        except ValueError as exc:
            return {'ready': False, 'error': str(exc), 'field': key, 'expected': fields[key]}
    if engineering.project is not None:
        args['document_id'] = engineering.document_id
    missing = [k for k in schema.get('required', [])
               if k not in args and k not in ('document_id', 'operation_id')]
    if missing:
        partial = {'ready': False, 'missing': {k: fields[k] for k in missing},
                   'lookup_tools': input_sources(tool, set(missing)),
                   'next': 'Add these fields to your original inputs and prepare the call again.'}
        if engineering.project is not None:
            partial.update(project=engineering.project, inputs=args,
                           next='Add the missing fields to the returned inputs and prepare again.')
        return partial
    auto_doc = 'document_id' in schema.get('required', []) and 'document_id' not in args
    if auto_doc:
        args['document_id'] = 'pending'  # Check cross-field rules before reading the project.
    if 'operation_id' in schema.get('required', []) and 'operation_id' not in args:
        args['operation_id'] = uuid.uuid4().hex
    try:
        args = validate(tool, args)
    except ValueError as exc:
        return {'ready': False, 'error': str(exc), 'accepted_fields': list(fields)}
    result = {'ready': True, 'read_only': BY_NAME[tool]['annotations']['readOnlyHint'],
              'next': 'Call the named tool with these arguments.'}
    if engineering.project is not None:
        result['project'] = engineering.project
    if auto_doc:
        context = invoke_pipe('get_model_context', {})
        result['project'] = context['title']
        args['document_id'] = context['document_id']
        args = validate(tool, args)
    result['call'] = {'name': tool, 'arguments': args}
    if 'operation_id' in args:
        result['next'] += ' For a retry, reuse this exact call, including its operation_id.'
    return result


def lookup_target(query):
    return invoke_pipe('resolve_revit_target', validate('resolve_revit_target', query))


def normalize_revit_dimensions(quantity, target, document_id=None):
    engineering = EngineeringInputs(lookup_target, document_id)
    try:
        value = engineering.dimension(quantity, target)
    except UnresolvedTarget as exc:
        return {'ready': False, 'error': str(exc), 'resolution': exc.result}
    result = {'ready': True, 'target': target, 'value': value}
    if engineering.project is not None:
        result.update(project=engineering.project, document_id=engineering.document_id)
    return result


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
                           'capabilities':{'tools':{}},'serverInfo':{'name':'revit-modeler','version':'1.0.0'},
                           'instructions':'When unsure, use find_revit_tools with a short task. Use prepare_revit_call to check inputs, then call the returned tool.'}
    elif method == 'ping':
        reply['result'] = {}
    elif method == 'tools/list':
        reply['result'] = {'tools':TOOLS}
    elif method == 'tools/call':
        try:
            params = request.get('params') or {}
            name = params.get('name')
            args = validate(name, params.get('arguments', {}))
            if name == 'find_revit_tools':
                value = find_revit_tools(**args)
            elif name == 'prepare_revit_call':
                value = prepare_revit_call(**args)
            elif name == 'normalize_revit_dimensions':
                value = normalize_revit_dimensions(**args)
            else:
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
