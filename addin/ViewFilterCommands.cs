using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class ViewFilterCommands
    {
        static readonly Dictionary<string, BuiltInParameter> TextParameters = new Dictionary<string, BuiltInParameter> {
            { "comments", BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS },
            { "mark", BuiltInParameter.ALL_MODEL_MARK },
            { "type_comments", BuiltInParameter.ALL_MODEL_TYPE_COMMENTS }
        };

        sealed class TextRule
        {
            public string parameter { get; set; }
            public string[] equals_any { get; set; }
        }

        internal static View GraphicsView(Document doc, Dictionary<string, object> args)
        {
            var view = ModelCommands.GetById(doc, ModelCommands.Str(args, "view_id")) as View;
            if (view == null || view.IsTemplate || !view.AreGraphicsOverridesAllowed())
                throw new ArgumentException("Choose a non-template view that supports Visibility/Graphics overrides.");
            return view;
        }

        internal static bool TemplateControlsGraphics(Document doc, View view, BuiltInParameter field)
        {
            var template = doc.GetElement(view.ViewTemplateId) as View;
            var parameter = new ElementId(field);
            return template != null && template.GetTemplateParameterIds().Contains(parameter) &&
                !template.GetNonControlledTemplateParameterIds().Contains(parameter);
        }

        static View EditableFilterView(Document doc, Dictionary<string, object> args)
        {
            var view = GraphicsView(doc, args);
            if (TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_FILTERS))
                throw new InvalidOperationException("The assigned view template controls V/G Overrides Filters for this view.");
            return view;
        }

        static object CategoryInfo(Document doc, ElementId id)
        {
            var category = Category.GetCategory(doc, id);
            return new {
                id = id.Value.ToString(CultureInfo.InvariantCulture),
                name = category == null ? null : category.Name,
                built_in = category == null ? null : category.BuiltInCategory.ToString()
            };
        }

        static bool ReadEqualsRules(ElementFilter filter, List<FilterStringRule> rules)
        {
            if (filter.Inverted) return false;
            var parameterFilter = filter as ElementParameterFilter;
            if (parameterFilter != null)
            {
                var entries = parameterFilter.GetRules();
                if (entries.Count != 1) return false;
                var rule = entries[0] as FilterStringRule;
                if (rule == null || !(rule.GetEvaluator() is FilterStringEquals)) return false;
                rules.Add(rule);
                return true;
            }
            var logical = filter as ElementLogicalFilter;
            if (logical == null) return false;
            var children = logical.GetFilters();
            return (logical is LogicalOrFilter || children.Count == 1) &&
                children.All(child => ReadEqualsRules(child, rules));
        }

        static TextRule ReadTextRule(ElementFilter filter)
        {
            var rules = new List<FilterStringRule>();
            if (filter == null || !ReadEqualsRules(filter, rules) || rules.Count == 0) return null;
            ElementId parameter = rules[0].GetRuleParameter();
            string field = TextParameters.FirstOrDefault(p => parameter == new ElementId(p.Value)).Key;
            if (field == null || rules.Any(rule => rule.GetRuleParameter() != parameter)) return null;
            return new TextRule { parameter = field, equals_any = rules.Select(rule => rule.RuleString).ToArray() };
        }

        static object Definition(Document doc, FilterElement filter)
        {
            var parameterFilter = filter as ParameterFilterElement;
            var selectionFilter = filter as SelectionFilterElement;
            ElementFilter rules = parameterFilter == null ? null : parameterFilter.GetElementFilter();
            return new {
                filter_id = ModelCommands.Id(filter), name = filter.Name,
                kind = parameterFilter != null ? "parameter" : "selection",
                categories = parameterFilter == null ? null : parameterFilter.GetCategories().OrderBy(id => id.Value)
                    .Select(id => CategoryInfo(doc, id)).ToArray(),
                has_rules = parameterFilter == null ? (bool?)null : rules != null,
                text_rule = ReadTextRule(rules),
                selection_count = selectionFilter == null ? (int?)null : selectionFilter.GetElementIds().Count
            };
        }

        static object Applied(Document doc, View view, ElementId id)
        {
            using (var graphics = view.GetFilterOverrides(id))
                return new {
                    definition = Definition(doc, (FilterElement)doc.GetElement(id)),
                    visible = view.GetFilterVisibility(id), enabled = view.GetIsFilterEnabled(id),
                    halftone = graphics.Halftone, projection_line_color_rgb = GraphicOverrides.Rgb(graphics.ProjectionLineColor),
                    cut_line_color_rgb = GraphicOverrides.Rgb(graphics.CutLineColor), graphics = GraphicOverrides.Describe(graphics)
                };
        }

        internal static object Get(Document doc, Dictionary<string, object> args)
        {
            var view = GraphicsView(doc, args);
            var applied = view.GetOrderedFilters();
            return new {
                view_id = ModelCommands.Id(view), view_name = view.Name,
                template_id = view.ViewTemplateId == ElementId.InvalidElementId ? null :
                    view.ViewTemplateId.Value.ToString(CultureInfo.InvariantCulture),
                controlled_by_template = TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_FILTERS),
                applied_filters = applied.Select(id => Applied(doc, view, id)).ToArray(),
                available_filters = args.ContainsKey("include_available_filters") && (bool)args["include_available_filters"] ?
                    ProjectFilters(doc).Where(filter => !applied.Contains(filter.Id))
                        .OrderBy(filter => filter.Name).Select(filter => Definition(doc, filter)).ToArray() : null
            };
        }

        static FilterElement[] ProjectFilters(Document doc)
        {
            using (var collector = new FilteredElementCollector(doc).OfClass(typeof(FilterElement)))
                return collector.Cast<FilterElement>().ToArray();
        }

        static ElementId ResolveCategory(Document doc, ICollection<ElementId> filterable, string name)
        {
            BuiltInCategory builtIn;
            long numericId;
            if (name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse(name, true, out builtIn))
            {
                var id = new ElementId(builtIn);
                if (filterable.Contains(id)) return id;
            }
            else if (long.TryParse(name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numericId))
            {
                var id = new ElementId(numericId);
                if (filterable.Contains(id)) return id;
            }
            else
            {
                var matches = filterable.Where(id => {
                    var category = Category.GetCategory(doc, id);
                    return category != null && string.Equals(category.Name, name, StringComparison.OrdinalIgnoreCase);
                }).Take(2).ToArray();
                if (matches.Length == 1) return matches[0];
                if (matches.Length > 1) throw new ArgumentException("Ambiguous filter category: " + name + ". Supply its OST_ identifier.");
            }
            throw new ArgumentException("Unknown or unfilterable category: " + name);
        }

        static FilterElement GetFilter(Document doc, string id)
        {
            var filter = ModelCommands.GetById(doc, id) as FilterElement;
            if (filter == null) throw new ArgumentException("The supplied ID is not a project view filter: " + id);
            return filter;
        }

        static FilterElement Define(Document doc, Dictionary<string, object> spec, IEnumerable<FilterElement> projectFilters)
        {
            string name = ModelCommands.Str(spec, "name").Trim();
            var existing = projectFilters.FirstOrDefault(filter => string.Equals(filter.Name, name, StringComparison.OrdinalIgnoreCase));
            if (spec.ContainsKey("element_ids"))
            {
                var members = new HashSet<ElementId>(((IList)spec["element_ids"]).Cast<string>()
                    .Select(id => ModelCommands.GetById(doc, id).Id));
                var selectionFilter = existing as SelectionFilterElement;
                if (selectionFilter != null && members.SetEquals(selectionFilter.GetElementIds())) return selectionFilter;
                if (existing != null) throw NameConflict(name);
                selectionFilter = SelectionFilterElement.Create(doc, name);
                selectionFilter.SetElementIds(members);
                return selectionFilter;
            }
            var filterable = ParameterFilterUtilities.GetAllFilterableCategories();
            var categories = ((IList)spec["categories"]).Cast<string>()
                .Select(category => ResolveCategory(doc, filterable, category.Trim())).ToHashSet();
            TextRule requested = null;
            object raw;
            if (spec.TryGetValue("text_rule", out raw))
            {
                var rule = (Dictionary<string, object>)raw;
                requested = new TextRule { parameter = ModelCommands.Str(rule, "parameter"),
                    equals_any = ((IList)rule["equals_any"]).Cast<string>().ToArray() };
            }
            if (existing != null)
            {
                var parameterFilter = existing as ParameterFilterElement;
                if (parameterFilter != null && categories.SetEquals(parameterFilter.GetCategories()))
                {
                    var rules = parameterFilter.GetElementFilter();
                    var current = ReadTextRule(rules);
                    if (requested == null ? rules == null : current != null && current.parameter == requested.parameter &&
                        new HashSet<string>(current.equals_any, StringComparer.OrdinalIgnoreCase).SetEquals(requested.equals_any))
                        return existing;
                }
                throw NameConflict(name);
            }
            if (requested == null) return ParameterFilterElement.Create(doc, name, categories);

            var parameter = new ElementId(TextParameters[requested.parameter]);
            if (!ParameterFilterUtilities.GetFilterableParametersInCommon(doc, categories).Contains(parameter))
                throw new ArgumentException("The text rule parameter must be filterable in all requested categories.");
            var clauses = requested.equals_any.Distinct(StringComparer.OrdinalIgnoreCase).Select(value =>
                (ElementFilter)new ElementParameterFilter(ParameterFilterRuleFactory.CreateEqualsRule(parameter, value))).ToList();
            ElementFilter match = clauses.Count == 1 ? clauses[0] : new LogicalOrFilter(clauses);
            return ParameterFilterElement.Create(doc, name, categories, match);
        }

        static ArgumentException NameConflict(string name)
        {
            return new ArgumentException("A different filter already uses the name " + name + ". Choose a new name or apply an existing filter by ID.");
        }

        static void ApplySettings(Document doc, View view, ElementId id, Dictionary<string, object> settings)
        {
            object value;
            if (settings.TryGetValue("visible", out value)) view.SetFilterVisibility(id, (bool)value);
            if (settings.TryGetValue("enabled", out value)) view.SetIsFilterEnabled(id, (bool)value);
            if (GraphicOverrides.HasChanges(settings))
                using (var graphics = view.GetFilterOverrides(id))
                    GraphicOverrides.Apply(doc, graphics, settings, changed => view.SetFilterOverrides(id, changed));
        }

        internal static object Set(Document doc, Dictionary<string, object> args)
        {
            var view = EditableFilterView(doc, args);
            var existing = new HashSet<ElementId>(view.GetFilters());
            var updated = new List<ElementId>();
            var projectFilters = ProjectFilters(doc);
            foreach (var spec in ((IList)args["filters"]).Cast<Dictionary<string, object>>())
            {
                var filter = spec.ContainsKey("filter_id") ? GetFilter(doc, ModelCommands.Str(spec, "filter_id")) :
                    Define(doc, spec, projectFilters);
                if (updated.Contains(filter.Id)) throw new ArgumentException("A view filter may appear only once per edit.");
                if (!existing.Contains(filter.Id)) view.AddFilter(filter.Id);
                object settings;
                if (spec.TryGetValue("settings", out settings))
                    ApplySettings(doc, view, filter.Id, (Dictionary<string, object>)settings);
                updated.Add(filter.Id);
            }
            return new { view_id = ModelCommands.Id(view), applied_filters = updated.Select(id => Applied(doc, view, id)).ToArray() };
        }

        internal static object Remove(Document doc, Dictionary<string, object> args)
        {
            var view = EditableFilterView(doc, args);
            var requested = ((IList)args["filter_ids"]).Cast<string>().Select(id => GetFilter(doc, id).Id).ToArray();
            var applied = new HashSet<ElementId>(view.GetFilters());
            var removed = requested.Where(applied.Contains).ToArray();
            foreach (var id in removed) view.RemoveFilter(id);
            return new {
                view_id = ModelCommands.Id(view),
                removed_filter_ids = removed.Select(id => id.Value.ToString(CultureInfo.InvariantCulture)).ToArray(),
                already_absent_filter_ids = requested.Where(id => !applied.Contains(id))
                    .Select(id => id.Value.ToString(CultureInfo.InvariantCulture)).ToArray()
            };
        }

        // Revit 2024 appends filters in AddFilter order. Reattach with the exact saved settings.
        internal static object Order(Document doc, Dictionary<string, object> args)
        {
            var view = EditableFilterView(doc, args);
            var before = view.GetOrderedFilters();
            var order = ((IList)args["filter_ids"]).Cast<string>().Select(id => GetFilter(doc, id).Id).ToArray();
            if (order.Length != before.Count || order.Distinct().Count() != before.Count || !new HashSet<ElementId>(before).SetEquals(order))
                throw new ArgumentException("Supply every currently applied filter ID exactly once, in the desired order.");
            if (!before.SequenceEqual(order))
            {
                var settings = new Dictionary<ElementId, OverrideGraphicSettings>();
                try
                {
                    var visible = before.ToDictionary(id => id, view.GetFilterVisibility);
                    var enabled = before.ToDictionary(id => id, view.GetIsFilterEnabled);
                    foreach (var id in before) settings.Add(id, view.GetFilterOverrides(id));
                    foreach (var id in before) view.RemoveFilter(id);
                    foreach (var id in order)
                    {
                        view.AddFilter(id);
                        view.SetFilterOverrides(id, settings[id]);
                        view.SetFilterVisibility(id, visible[id]);
                        view.SetIsFilterEnabled(id, enabled[id]);
                    }
                    if (!view.GetOrderedFilters().SequenceEqual(order))
                        throw new InvalidOperationException("Revit did not apply the requested filter order.");
                }
                finally
                {
                    foreach (var graphics in settings.Values) graphics.Dispose();
                }
            }
            return new { view_id = ModelCommands.Id(view), before = before.Select(GraphicOverrides.Id).ToArray(),
                after = order.Select(GraphicOverrides.Id).ToArray() };
        }
    }
}
