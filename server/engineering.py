"""Explicit engineering inputs for Revit tool preparation."""
import math
import re


METRES = {'mm': 0.001, 'cm': 0.01, 'm': 1.0, 'in': 0.0254, 'ft': 0.3048}
MEASUREMENT = re.compile(r'([+-]?(?:\d+(?:\.\d*)?|\.\d+))\s*(mm|cm|m|in|ft)\b(?:\s+(.+))?', re.I)
TYPE_KINDS = {
    'create_structural_beam': 'framing_type', 'create_structural_brace': 'framing_type',
    'create_conduit_run': 'conduit_type', 'create_cable_tray_run': 'cable_tray_type',
    **{'draw_' + kind: kind + '_type' for kind in ('door', 'window', 'column', 'component', 'floor', 'ceiling', 'roof')},
}
VIEW_KINDS = {
    **dict.fromkeys(('get_view_range', 'set_view_range', 'get_plan_regions', 'open_plan_region_editor'), 'plan_view'),
    **dict.fromkeys(('get_view_filters', 'set_view_filters', 'remove_view_filters', 'set_view_filter_order',
                    'get_view_link_display', 'set_link_display_by_host_view', 'set_link_view_filters_by_host_view', 'get_view_graphics',
                    'set_view_graphics', 'find_hidden_view_elements', 'export_view_preview'), 'view'),
}


class UnresolvedTarget(ValueError):
    def __init__(self, result):
        super().__init__('Choose an exact target or refine its name, family, category or level.')
        self.result = result


class EngineeringInputs:
    """Share a single document identity across all lookups for one requested call."""
    def __init__(self, lookup, document_id=None):
        self.lookup = lookup
        self.document_id = document_id
        self.project = None
        self.matches = {}

    def resolve(self, kind, selector):
        if not selector.get('name') or set(selector) - {'name', 'family', 'level', 'category'}:
            raise ValueError('A named target needs name and optionally family, category or level.')
        query = {'kind': kind, **selector}
        if not all(isinstance(v, str) for v in query.values()):
            raise ValueError('Target names and qualifiers must be strings.')
        key = tuple(sorted(query.items()))
        if key not in self.matches:
            if self.document_id is not None:
                query['document_id'] = self.document_id
            result = self.lookup(query)
            if self.document_id is not None and result['document_id'] != self.document_id:
                raise ValueError('Active document changed during target resolution.')
            self.document_id = result['document_id']
            self.project = result['project']
            if result['status'] != 'resolved':
                raise UnresolvedTarget(result)
            self.matches[key] = result['candidates'][0]
        return self.matches[key]

    def dimension(self, text, target):
        match = MEASUREMENT.fullmatch(text.strip()) if len(text) <= 256 else None
        if not match:
            raise ValueError('Supply a number with mm, cm, m, in or ft, for example "600 mm".')
        number, unit, meaning = match.groups()
        metres = float(number) * METRES[unit.lower()]
        label = (meaning or '').casefold()
        if target == 'elevation_m':
            if label != 'absolute':
                relative = re.fullmatch(r'(above|below)\s+(.+)', meaning or '', re.I)
                if not relative or metres < 0:
                    raise ValueError('Use an explicit datum, e.g. "3 m absolute" or "3 m above Level 2".')
                level = self.resolve('level', {'name': relative[2].strip()})
                metres = level['elevation_m'] + (metres if relative[1].lower() == 'above' else -metres)
        elif target.startswith(('radius_', 'diameter_')):
            if label not in ('radius', 'diameter') or metres < 0:
                raise ValueError('Specify a nonnegative radius or diameter, for example "600 mm diameter".')
            if target.startswith('radius_') and label == 'diameter':
                metres /= 2
            elif target.startswith('diameter_') and label == 'radius':
                metres *= 2
        elif label:
            raise ValueError('This length field accepts a number and unit only.')
        value = metres * 1000 if target.endswith('_mm') else metres
        if not math.isfinite(value):
            raise ValueError('Converted value must be finite.')
        return value

    def field(self, tool, key, value, schema, document_bound, linked):
        if isinstance(value, dict) and key in ('level', 'view_id', 'element_id', 'anchor_element_id', 'type_id'):
            if not document_bound:
                raise ValueError('Named inputs require a tool with a document_id field.')
            if linked and key in ('element_id', 'anchor_element_id'):
                raise ValueError('Linked element targets require an ID from the linked document.')
            kind = {'level': 'level', 'view_id': VIEW_KINDS.get(tool, 'floor_plan'), 'element_id': 'element',
                    'anchor_element_id': 'element', 'type_id': TYPE_KINDS.get(tool)}[key]
            if kind is None:
                raise ValueError('Supply the catalog type ID for this tool.')
            row = self.resolve(kind, value)
            return row['name'] if key == 'level' else row['id']
        if not key.endswith(('_m', '_mm')):
            return value
        unit = key.rsplit('_', 1)[1]
        shape = 'radius' if key.endswith('_radius_m') else 'diameter' if key == 'diameter_mm' else 'length'

        def convert(item, spec, z=False):
            if spec.get('type') == 'array' and isinstance(item, list):
                if len(item) > spec.get('maxItems', len(item)):
                    raise ValueError('Too many coordinates or vertices.')
                xyz = key in ('start_m', 'end_m', 'path_m') and spec.get('maxItems') == 3
                return [convert(v, spec['items'], xyz and i == 2) for i, v in enumerate(item)]
            if spec.get('type') == 'number' and isinstance(item, str):
                return self.dimension(item, 'elevation_m' if z else shape + '_' + unit)
            return item

        return convert(value, schema)
