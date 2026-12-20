using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

// Metadata only: does not load a project or call the Revit API outside Revit.
class RevitLinkApiProbe
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += (s, e) => Assembly.ReflectionOnlyLoad(e.Name);
        var api = Assembly.ReflectionOnlyLoadFrom(args[0]);
        var type = api.GetType("Autodesk.Revit.DB.RevitLinkGraphicsSettings", true);
        var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        Console.WriteLine(new JavaScriptSerializer().Serialize(new {
            assembly_version = api.GetName().Version.ToString(),
            file_version = FileVersionInfo.GetVersionInfo(args[0]).FileVersion,
            properties = type.GetProperties(flags).Select(p => p.Name).OrderBy(n => n).ToArray(),
            link_flag_members = type.GetMembers(flags).Where(m =>
                m.Name.IndexOf("underlay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("halftone", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.Name).OrderBy(n => n).ToArray(),
            methods = type.GetMethods(flags).Select(m => m.Name).Distinct().OrderBy(n => n).ToArray()
        }));
    }
}
