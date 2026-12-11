using System;
using RevitModeler;

// Exercise the production .NET pipe exactly as Revit hosts it. Substitute only
// the callback that would normally raise an ExternalEvent inside Revit.
class PipeFixture
{
    static void Main(string[] args)
    {
        using (var pipe = new LocalPipe(args[0], (tool, input) => {
            if (tool == "reshape_extrusion") throw new InvalidOperationException("Fixture rejected element ID.");
            return new { tool = tool, received = input };
        }))
        {
            pipe.Start();
            Console.WriteLine("ready");
            Console.ReadLine();
        }
    }
}
