using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using RevitModeler;

// Executes the production ViewLinkDisplayCommands against a small 2024 API
// double. Opaque settings model data the real 2024 API cannot inspect/copy.
// This is not a substitute for an in-Revit test of a future writable adapter.
namespace Autodesk.Revit.DB
{
    public enum LinkVisibility { ByHostView, ByLinkView, Custom }
    public enum BuiltInParameter { VIS_GRAPHICS_RVT_LINKS }
    public class ElementId
    {
        public long Value;
        public ElementId(long id) { Value = id; }
        public static readonly ElementId InvalidElementId = new ElementId(-1);
    }
    public class Element { public ElementId Id; public string Name = "Fixture"; }
    public class RevitLinkType : Element { }
    public class RevitLinkInstance : Element
    {
        public ElementId TypeId;
        public ElementId GetTypeId() { return TypeId; }
        public Document LinkedDocument = new Document();
        public Document GetLinkDocument() { return LinkedDocument; }
    }
    public class RevitLinkGraphicsSettings : IDisposable
    {
        public LinkVisibility LinkVisibilityType { get; set; }
        public ElementId LinkedViewId { get; set; }
        public Dictionary<string, string> Opaque = new Dictionary<string, string>();
        public RevitLinkGraphicsSettings() { LinkedViewId = ElementId.InvalidElementId; }
        public void Dispose() { }
        public RevitLinkGraphicsSettings Copy()
        {
            return new RevitLinkGraphicsSettings { LinkVisibilityType = LinkVisibilityType,
                LinkedViewId = LinkedViewId, Opaque = new Dictionary<string, string>(Opaque) };
        }
    }
    public class View : Element
    {
        public bool Controlled, IsTemplate, AllowsGraphics = true;
        public int Writes, Reads;
        public Action<View> OnRead;
        public Dictionary<long, RevitLinkGraphicsSettings> Overrides = new Dictionary<long, RevitLinkGraphicsSettings>();
        public RevitLinkGraphicsSettings GetLinkOverrides(ElementId id)
        {
            Reads++;
            if (OnRead != null) OnRead(this);
            RevitLinkGraphicsSettings value;
            return Overrides.TryGetValue(id.Value, out value) ? value.Copy() : null;
        }
        public void SetLinkOverrides(ElementId id, RevitLinkGraphicsSettings value)
        {
            Writes++;
            Overrides[id.Value] = value.Copy();
        }
    }
    public class Application { public string VersionNumber = "2024", VersionBuild = "24.3.60.12"; }
    public class Document
    {
        public Application Application = new Application();
        public Dictionary<long, Element> Elements = new Dictionary<long, Element>();
    }
}
namespace RevitModeler
{
    static class ModelCommands
    {
        public static string Str(Dictionary<string, object> args, string key) { return (string)args[key]; }
        public static string Id(Element e) { return e.Id.Value.ToString(CultureInfo.InvariantCulture); }
        public static Element GetById(Document doc, string id)
        {
            Element e;
            if (!doc.Elements.TryGetValue(long.Parse(id), out e)) throw new ArgumentException("Element not found");
            return e;
        }
    }
    static class ViewFilterCommands
    {
        public static View GraphicsView(Document doc, Dictionary<string, object> args)
        {
            var v = ModelCommands.GetById(doc, (string)args["view_id"]) as View;
            if (v == null || v.IsTemplate || !v.AllowsGraphics) throw new ArgumentException("Invalid graphics view");
            return v;
        }
        public static bool TemplateControlsGraphics(Document doc, View v, BuiltInParameter p) { return v.Controlled; }
    }
}
class LinkViewFiltersFixture
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static Dictionary<string, object> Args()
    {
        return new Dictionary<string, object> { { "document_id", "doc" }, { "view_id", "10" },
            { "link_instance_id", "20" }, { "operation_id", "same-retry" } };
    }
    static RevitLinkGraphicsSettings Settings(LinkVisibility mode)
    {
        var s = new RevitLinkGraphicsSettings { LinkVisibilityType = mode, LinkedViewId = new ElementId(987) };
        foreach (string key in new[] { "model_categories", "annotation_categories", "imported_categories",
            "other_basics", "phase", "phase_filter", "detail", "discipline", "nested_links", "future_unknown_setting" })
            s.Opaque[key] = key + " custom effective value";
        return s;
    }
    static Document Project()
    {
        var d = new Document();
        d.Elements[10] = new View { Id = new ElementId(10) };
        d.Elements[11] = new View { Id = new ElementId(11) };
        d.Elements[20] = new RevitLinkInstance { Id = new ElementId(20), TypeId = new ElementId(30) };
        d.Elements[21] = new RevitLinkInstance { Id = new ElementId(21), TypeId = new ElementId(30) };
        d.Elements[30] = new RevitLinkType { Id = new ElementId(30) };
        ((View)d.Elements[11]).Overrides[30] = Settings(LinkVisibility.Custom);
        ((View)d.Elements[11]).Overrides[20] = Settings(LinkVisibility.Custom);
        ((View)d.Elements[10]).Overrides[21] = Settings(LinkVisibility.Custom);
        return d;
    }
    static string State(Document d)
    {
        return Json.Serialize(d.Elements.Values.OfType<View>().Select(v => new { id = v.Id.Value, v.Writes,
            v.Controlled, overrides = v.Overrides.OrderBy(p => p.Key).Select(p => new { id = p.Key, settings = p.Value }).ToArray() }).ToArray());
    }
    static Dictionary<string, object> AsObject(object value)
    {
        return Json.Deserialize<Dictionary<string, object>>(Json.Serialize(value));
    }
    static void Unsupported(Document d, string source)
    {
        string before = State(d);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try { ViewLinkDisplayCommands.UseHostViewFilters(d, Args()); throw new Exception("Expected unsupported error"); }
            catch (NotSupportedException e)
            {
                var error = Json.Deserialize<Dictionary<string, object>>(e.Message);
                Check((string)error["code"] == "unsupported_capability", "Specific error code");
                Check(!(bool)error["committed"] && !(bool)error["changed"], "Honest error flags");
                Check((bool)error["unrelated_effective_settings_preserved"], "Preservation reported");
                var snapshot = (Dictionary<string, object>)error["before"];
                Check((string)snapshot["settings_source"] == source, "Effective source retained");
                Check(Json.Serialize(error["before"]) == Json.Serialize(error["after"]), "Error reports unchanged state");
            }
        }
        Check(State(d) == before, "Preserve ALL opaque settings, sibling instances, link types and other views on retries");
    }
    static void Noop(Document d, string source)
    {
        string before = State(d);
        var result = AsObject(ViewLinkDisplayCommands.UseHostViewFilters(d, Args()));
        Check(!(bool)result["changed"] && (bool)result["unrelated_effective_settings_preserved"], "Verified no-op");
        var after = (Dictionary<string, object>)result["after"];
        Check((string)after["view_filter_inheritance"] == "ByHostView", "Host inheritance verified");
        Check((string)after["settings_source"] == source, "No new override on inherited no-op");
        Check(Json.Serialize(result) == Json.Serialize(ViewLinkDisplayCommands.UseHostViewFilters(d, Args())), "Stable retry result");
        Check(State(d) == before, "No-op leaves all stored settings untouched");
    }
    static void Rejected(Document d, Dictionary<string, object> args, Type exception)
    {
        string before = State(d);
        try { ViewLinkDisplayCommands.UseHostViewFilters(d, args); throw new Exception("Expected rejection"); }
        catch (Exception e) { Check(e.GetType() == exception, "Correct rejection: " + e); }
        Check(State(d) == before, "Rejected call changed nothing");
    }
    static void Main()
    {
        TestFlags();
        var d = Project(); var v = (View)d.Elements[10];
        v.Overrides[20] = Settings(LinkVisibility.Custom);
        v.Overrides[30] = Settings(LinkVisibility.ByHostView);
        Unsupported(d, "instance");
        var read = AsObject(ViewLinkDisplayCommands.Get(d, Args()));
        var display = (Dictionary<string, object>)read["display"];
        Check(display["view_filter_inheritance"] == null, "Do not invent Custom inheritance");
        Check((string)display["view_filter_inheritance_source"] == "instance", "Expose source even when value unavailable");
        v.Overrides[20].Opaque["view_filters"] = "ByHostView";
        Unsupported(d, "instance"); // Even already-correct Custom is unknowable in 2024.
        v.Overrides.Remove(20); v.Overrides[30] = Settings(LinkVisibility.Custom);
        Unsupported(d, "link_type");
        v.Overrides[20] = Settings(LinkVisibility.ByLinkView);
        Unsupported(d, "instance"); // Never invoke the whole-display workaround.
        v.Controlled = true;
        Rejected(d, Args(), typeof(InvalidOperationException));
        v.Overrides[20] = Settings(LinkVisibility.ByHostView);
        Rejected(d, Args(), typeof(InvalidOperationException));
        v.Controlled = false;
        Noop(d, "instance");
        v.Overrides.Remove(20); v.Overrides[30] = Settings(LinkVisibility.ByHostView);
        Noop(d, "link_type");
        v.Overrides.Remove(30);
        Noop(d, "default");
        var invalid = Args(); invalid["link_instance_id"] = "30";
        Rejected(d, invalid, typeof(ArgumentException));
        invalid["link_instance_id"] = "999";
        Rejected(d, invalid, typeof(ArgumentException));
        invalid = Args(); invalid["view_id"] = "20";
        Rejected(d, invalid, typeof(ArgumentException));
        v.IsTemplate = true; Rejected(d, Args(), typeof(ArgumentException)); v.IsTemplate = false;
        v.AllowsGraphics = false; Rejected(d, Args(), typeof(ArgumentException)); v.AllowsGraphics = true;
        foreach (string version in new[] { "2025", "2026", "9999" })
        {
            d.Application.VersionNumber = version;
            v.Overrides[20] = Settings(LinkVisibility.Custom);
            Unsupported(d, "instance"); // A newer runtime alone never enables an untested adapter.
        }
        d = Project(); v = (View)d.Elements[10];
        v.Overrides[20] = Settings(LinkVisibility.ByHostView);
        v.OnRead = current => { if (current.Reads == 2) current.Overrides[20].LinkVisibilityType = LinkVisibility.Custom; };
        try { ViewLinkDisplayCommands.UseHostViewFilters(d, Args()); throw new Exception("Expected read-back failure"); }
        catch (InvalidOperationException) { Check(v.Writes == 0, "Verification failure cannot write overrides"); }
        Console.WriteLine("Passed: explicit/inherited Custom, opaque preservation, siblings/other views, unknown Custom no-op, host no-ops, retries, templates, invalid targets, unsupported runtimes, read-back failure.");
    }

    static void TestFlags()
    {
        foreach (string version in new[] { "2024", "2025", "2026", "9999" })
        foreach (string source in new[] { "instance", "link_type", "default" })
        foreach (LinkVisibility mode in Enum.GetValues(typeof(LinkVisibility)))
        {
            var d = Project(); var v = (View)d.Elements[10];
            d.Application.VersionNumber = version;
            ((RevitLinkInstance)d.Elements[20]).LinkedDocument = null; // Unloaded links are still valid targets.
            if (source != "default")
            {
                var s = Settings(mode);
                s.Opaque["underlay"] = "true";
                s.Opaque["halftone"] = "true";
                v.Overrides[source == "instance" ? 20 : 30] = s;
            }
            string before = State(d);
            foreach (var read in new[] { ViewLinkDisplayCommands.GetFlags(d, Args()), ViewLinkDisplayCommands.Get(d, Args()) })
            {
                var result = AsObject(read);
                var flags = (Dictionary<string, object>)result["flags"];
                foreach (string key in new[] { "underlay", "halftone" })
                {
                    var flag = (Dictionary<string, object>)flags[key];
                    Check(flag["value"] == null && flag["source"] == null, "Unknown flag is not false or guessed inheritance");
                    Check((string)flag["status"] == "not_exposed_by_api", "Explicit unavailable status");
                    var capabilities = (Dictionary<string, object>)result["capabilities"];
                    Check(!(bool)capabilities["link_" + key + "_read_supported"] &&
                        !(bool)capabilities["link_" + key + "_write_supported"], "No speculative runtime support");
                }
            }
            foreach (bool value in new[] { true, false })
            foreach (string field in new[] { "underlay", "halftone", "both" })
            {
                var args = Args();
                if (field != "halftone") args["underlay"] = value;
                if (field != "underlay") args["halftone"] = value;
                for (int retry = 0; retry < 2; retry++)
                {
                    try { ViewLinkDisplayCommands.SetFlags(d, args); throw new Exception("Expected unsupported flag write"); }
                    catch (NotSupportedException e)
                    {
                        var error = AsObject(Json.DeserializeObject(e.Message));
                        Check((string)error["capability"] == "link_display_flags", "Correct capability");
                        Check(!(bool)error["changed"] && !(bool)error["committed"], "No false success or no-op");
                        Check(Json.Serialize(error["before"]) == Json.Serialize(error["after"]), "Unchanged snapshots");
                        var requested = (Dictionary<string, object>)error["requested"];
                        Check(requested.Count == (field == "both" ? 2 : 1), "Omitted fields stay omitted");
                        Check(requested.Values.All(item => (bool)item == value), "Preserve false as well as true requests");
                    }
                }
            }
            Check(State(d) == before && v.Writes == 0, "Flags preserve opaque Custom settings, type, siblings and other views");
        }
        var invalidDoc = Project(); var view = (View)invalidDoc.Elements[10];
        foreach (var bad in new[] { Args(), new Dictionary<string, object>(Args()) { { "underlay", "true" } } })
        {
            try { ViewLinkDisplayCommands.SetFlags(invalidDoc, bad); throw new Exception("Expected invalid flags"); }
            catch (ArgumentException) { }
        }
        var valid = Args(); valid["halftone"] = false;
        view.Controlled = true;
        try { ViewLinkDisplayCommands.SetFlags(invalidDoc, valid); throw new Exception("Expected template rejection"); }
        catch (InvalidOperationException) { Check(view.Writes == 0, "Template not modified"); }
        view.Controlled = false;
        foreach (string badId in new[] { "30", "999" })
        {
            valid["link_instance_id"] = badId;
            try { ViewLinkDisplayCommands.SetFlags(invalidDoc, valid); throw new Exception("Expected invalid link"); }
            catch (ArgumentException) { }
        }
        valid["link_instance_id"] = "20"; view.IsTemplate = true;
        try { ViewLinkDisplayCommands.GetFlags(invalidDoc, valid); throw new Exception("Expected invalid view"); }
        catch (ArgumentException) { }
    }
}
