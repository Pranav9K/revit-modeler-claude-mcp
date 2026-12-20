using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class ViewGraphicsCommands
    {
        static bool Controlled(Document doc, View view, BuiltInParameter field)
        {
            return ViewFilterCommands.TemplateControlsGraphics(doc, view, field);
        }

        static void RequireEditable(Document doc, View view, BuiltInParameter field)
        {
            if (Controlled(doc, view, field))
                throw new InvalidOperationException("The assigned view template controls " + LabelUtils.GetLabelFor(field) + ".");
        }

        static Category CategoryByKey(Document doc, string key)
        {
            long number;
            BuiltInCategory builtIn;
            Category category = null;
            if (long.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number))
                category = Category.GetCategory(doc, new ElementId(number));
            else if (key.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) && Enum.TryParse(key, true, out builtIn))
                category = Category.GetCategory(doc, builtIn);
            if (category == null)
                throw new ArgumentException("Choose a category ID or OST_ identifier from get_graphics_catalog: " + key);
            return category;
        }

        static BuiltInParameter CategoryTemplateField(Category category)
        {
            var root = category.Parent ?? category;
            if (root.BuiltInCategory == BuiltInCategory.INVALID || root.BuiltInCategory == BuiltInCategory.OST_ImportObjectStyles)
                return BuiltInParameter.VIS_GRAPHICS_IMPORT;
            if (root.CategoryType == CategoryType.Annotation) return BuiltInParameter.VIS_GRAPHICS_ANNOTATION;
            if (root.CategoryType == CategoryType.AnalyticalModel) return BuiltInParameter.VIS_GRAPHICS_ANALYTICAL_MODEL;
            return BuiltInParameter.VIS_GRAPHICS_MODEL;
        }

        internal static object Catalogue(Document doc, Dictionary<string, object> args)
        {
            object enabled;
            var categories = args.TryGetValue("include_categories", out enabled) && (bool)enabled ?
                doc.Settings.Categories.Cast<Category>().OrderBy(c => c.Name).Select(c => new {
                    id = GraphicOverrides.Id(c.Id), name = c.Name, built_in = c.BuiltInCategory.ToString(),
                    subcategories = c.SubCategories.Cast<Category>().OrderBy(sub => sub.Name)
                        .Select(sub => new { id = GraphicOverrides.Id(sub.Id), name = sub.Name, built_in = sub.BuiltInCategory.ToString() }).ToArray()
                }).ToArray() : null;
            return new { patterns = GraphicOverrides.Catalogue(doc), categories };
        }

        static object CategorySnapshot(Document doc, View view, Category category)
        {
            using (var settings = view.GetCategoryOverrides(category.Id))
                return new {
                    category_id = GraphicOverrides.Id(category.Id), name = category.Name,
                    individually_hidden = view.GetCategoryHidden(category.Id),
                    parent_hidden = category.Parent != null && view.GetCategoryHidden(category.Parent.Id),
                    controlled_by_template = Controlled(doc, view, CategoryTemplateField(category)),
                    graphics = GraphicOverrides.Describe(settings)
                };
        }

        static object ElementSnapshot(View view, Element element)
        {
            var category = element.Category;
            using (var settings = view.GetElementOverrides(element.Id))
                return new {
                    element_id = ModelCommands.Id(element), name = element.Name,
                    category_id = category == null ? null : GraphicOverrides.Id(category.Id),
                    owner_view_id = GraphicOverrides.Id(element.OwnerViewId),
                    individually_hidden = element.IsHidden(view),
                    category_hidden = category != null && (view.GetCategoryHidden(category.Id) ||
                        (category.Parent != null && view.GetCategoryHidden(category.Parent.Id))),
                    workset_id = element.WorksetId.IntegerValue,
                    can_hide = element.CanBeHidden(view), graphics = GraphicOverrides.Describe(settings)
                };
        }

        static object Worksets(Document doc, View view)
        {
            if (!doc.IsWorkshared) return new object[0];
            using (var worksets = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
            {
                var defaults = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc);
                return worksets.OrderBy(w => w.Name).Select(w => new {
                    id = w.Id.IntegerValue, name = w.Name, open = w.IsOpen,
                    visible_by_default = defaults.IsWorksetVisible(w.Id),
                    visibility = view.GetWorksetVisibility(w.Id).ToString()
                }).ToArray();
            }
        }

        static object Snapshot(Document doc, View view, IEnumerable<Category> categories, IEnumerable<Element> elements)
        {
            return new {
                view_id = ModelCommands.Id(view), view_name = view.Name,
                display_style = view.DisplayStyle.ToString(), detail_level = view.DetailLevel.ToString(),
                display_style_controlled = Controlled(doc, view, BuiltInParameter.MODEL_GRAPHICS_STYLE) ||
                    Controlled(doc, view, BuiltInParameter.GRAPHIC_DISPLAY_OPTIONS_MODEL),
                detail_level_controlled = Controlled(doc, view, BuiltInParameter.VIEW_DETAIL_LEVEL),
                worksets_controlled = Controlled(doc, view, BuiltInParameter.VIS_GRAPHICS_WORKSETS),
                temporary_hide_isolate_active = view.IsTemporaryHideIsolateActive(),
                worksets = Worksets(doc, view),
                categories = categories.Select(c => CategorySnapshot(doc, view, c)).ToArray(),
                elements = elements.Select(e => ElementSnapshot(view, e)).ToArray()
            };
        }

        internal static object Get(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            object raw;
            var categories = args.TryGetValue("category_ids", out raw) ? ((IList)raw).Cast<string>()
                .Select(id => CategoryByKey(doc, id)) : Enumerable.Empty<Category>();
            var elements = args.TryGetValue("element_ids", out raw) ? ((IList)raw).Cast<string>()
                .Select(id => ModelCommands.GetById(doc, id)) : Enumerable.Empty<Element>();
            return Snapshot(doc, view, categories, elements);
        }

        static void CategoryEdit(Document doc, View view, Category category, Dictionary<string, object> change)
        {
            RequireEditable(doc, view, CategoryTemplateField(category));
            object value;
            if (change.TryGetValue("visible", out value) && view.GetCategoryHidden(category.Id) == (bool)value)
            {
                if (!view.CanCategoryBeHidden(category.Id))
                    throw new ArgumentException("This view does not allow visibility edits for " + category.Name + ".");
                view.SetCategoryHidden(category.Id, !(bool)value);
            }
            if (change.TryGetValue("graphics", out value))
                using (var current = view.GetCategoryOverrides(category.Id))
                    GraphicOverrides.Apply(doc, current, (Dictionary<string, object>)value,
                        changed => view.SetCategoryOverrides(category.Id, changed));
        }

        static void ElementEdit(Document doc, View view, Element element, Dictionary<string, object> change,
            ICollection<ElementId> hide, ICollection<ElementId> unhide)
        {
            if (element is ElementType || (element.ViewSpecific && element.OwnerViewId != view.Id))
                throw new ArgumentException("Choose host element instances belonging to the intended view.");
            object value;
            if (change.TryGetValue("visible", out value))
            {
                bool hidden = element.IsHidden(view);
                if ((bool)value && hidden) unhide.Add(element.Id);
                if (!(bool)value && !hidden)
                {
                    if (!element.CanBeHidden(view)) throw new ArgumentException("Element cannot be hidden in this view: " + ModelCommands.Id(element));
                    hide.Add(element.Id);
                }
            }
            if (change.TryGetValue("graphics", out value))
                using (var current = view.GetElementOverrides(element.Id))
                    GraphicOverrides.Apply(doc, current, (Dictionary<string, object>)value,
                        changed => view.SetElementOverrides(element.Id, changed));
        }

        internal static object Set(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            object raw;
            if (args.TryGetValue("display_style", out raw))
            {
                RequireEditable(doc, view, BuiltInParameter.MODEL_GRAPHICS_STYLE);
                RequireEditable(doc, view, BuiltInParameter.GRAPHIC_DISPLAY_OPTIONS_MODEL);
                view.DisplayStyle = (DisplayStyle)Enum.Parse(typeof(DisplayStyle), (string)raw);
            }
            if (args.TryGetValue("detail_level", out raw))
            {
                RequireEditable(doc, view, BuiltInParameter.VIEW_DETAIL_LEVEL);
                if (!view.HasDetailLevel()) throw new ArgumentException("This view has no detail level setting.");
                view.DetailLevel = (ViewDetailLevel)Enum.Parse(typeof(ViewDetailLevel), (string)raw);
            }
            if (args.TryGetValue("reset_temporary_hide_isolate", out raw) && (bool)raw && view.IsTemporaryHideIsolateActive())
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            var categories = new List<Category>();
            if (args.TryGetValue("categories", out raw))
                foreach (var change in ((IList)raw).Cast<Dictionary<string, object>>())
                {
                    var category = CategoryByKey(doc, ModelCommands.Str(change, "category_id"));
                    if (categories.Any(previous => previous.Id == category.Id))
                        throw new ArgumentException("Specify each category once per edit.");
                    CategoryEdit(doc, view, category, change);
                    categories.Add(category);
                }
            var elements = new List<Element>();
            if (args.TryGetValue("elements", out raw))
            {
                var hide = new List<ElementId>();
                var unhide = new List<ElementId>();
                foreach (var change in ((IList)raw).Cast<Dictionary<string, object>>())
                {
                    var element = ModelCommands.GetById(doc, ModelCommands.Str(change, "element_id"));
                    if (elements.Any(previous => previous.Id == element.Id))
                        throw new ArgumentException("Specify each element once per edit.");
                    ElementEdit(doc, view, element, change, hide, unhide);
                    elements.Add(element);
                }
                if (hide.Count != 0) view.HideElements(hide);
                if (unhide.Count != 0) view.UnhideElements(unhide);
            }
            if (args.TryGetValue("worksets", out raw))
            {
                RequireEditable(doc, view, BuiltInParameter.VIS_GRAPHICS_WORKSETS);
                if (!doc.IsWorkshared) throw new ArgumentException("Worksets require a workshared project.");
                var table = doc.GetWorksetTable();
                foreach (var change in ((IList)raw).Cast<Dictionary<string, object>>())
                {
                    var id = new WorksetId(Convert.ToInt32(change["workset_id"], CultureInfo.InvariantCulture));
                    var workset = table.GetWorkset(id);
                    if (workset == null || workset.Kind != WorksetKind.UserWorkset)
                        throw new ArgumentException("Choose a user workset ID returned by get_view_graphics.");
                    view.SetWorksetVisibility(id, (WorksetVisibility)Enum.Parse(typeof(WorksetVisibility), ModelCommands.Str(change, "visibility")));
                }
            }
            doc.Regenerate();
            return Snapshot(doc, view, categories, elements);
        }

        internal static object HiddenElements(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var categories = ((IList)args["category_ids"]).Cast<string>().Select(id => CategoryByKey(doc, id).Id).Distinct().ToList();
            object raw;
            long after = args.TryGetValue("after_id", out raw) ? Convert.ToInt64(raw, CultureInfo.InvariantCulture) : 0;
            int limit = args.TryGetValue("limit", out raw) ? Convert.ToInt32(raw, CultureInfo.InvariantCulture) : 100;
            using (var collector = new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .WherePasses(new ElementMulticategoryFilter(categories)))
            {
                var rows = collector.Where(element => element.Id.Value > after &&
                    (!element.ViewSpecific || element.OwnerViewId == view.Id) && element.IsHidden(view))
                    .OrderBy(element => element.Id.Value).Take(limit + 1).ToList();
                return new {
                    view_id = ModelCommands.Id(view),
                    elements = rows.Take(limit).Select(element => {
                        var point = NativeCommands.ModelLocation(element);
                        return new { id = ModelCommands.Id(element), name = element.Name, category = element.Category.Name,
                            level = NativeCommands.LevelName(element), xyz_m = point == null ? null : LinkedRoomCommands.Coordinates(point) };
                    }).ToArray(),
                    next_after_id = rows.Count > limit ? (long?)rows[limit - 1].Id.Value : null
                };
            }
        }
    }
}
