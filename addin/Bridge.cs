using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace RevitModeler
{
    public sealed class Bridge : IExternalApplication, IExternalEventHandler
    {
        sealed class Request
        {
            internal string Tool;
            internal Dictionary<string, object> Args;
            internal readonly Stopwatch Age = Stopwatch.StartNew();
            internal readonly TaskCompletionSource<object> Reply = new TaskCompletionSource<object>();
        }
        readonly object gate = new object();
        readonly ModelCommands commands = new ModelCommands();
        ExternalEvent signal;
        LocalPipe listener;
        Request pending;
        bool stopping;

        public Result OnStartup(UIControlledApplication app)
        {
            try
            {
                signal = ExternalEvent.Create(this);
                string name = Environment.GetEnvironmentVariable("REVIT_MODELER_PIPE") ?? "RevitModeler.2024";
                listener = new LocalPipe(name, Dispatch);
                listener.Start();
                return Result.Succeeded;
            }
            catch (Exception e)
            {
                if (listener != null) listener.Dispose();
                if (signal != null) signal.Dispose();
                TaskDialog.Show("Revit Modeler", "Could not start the modeling bridge. " + e.Message);
                return Result.Failed;
            }
        }

        object Dispatch(string tool, Dictionary<string, object> args)
        {
            var job = new Request { Tool = tool, Args = args };
            lock (gate)
            {
                if (stopping) throw new InvalidOperationException("Revit is shutting down.");
                pending = job;
                try
                {
                    var result = signal.Raise();
                    if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
                        throw new InvalidOperationException("Revit could not schedule the operation: " + result);
                }
                catch { pending = null; throw; }
            }
            // Bound the wait even after execution starts. A modal Revit dialog or a
            // stalled API call must not occupy the only pipe indefinitely.
            if (Task.WaitAny(new Task[] { job.Reply.Task }, 45000) < 0)
            {
                bool notStarted;
                lock (gate)
                {
                    notStarted = pending == job;
                    if (notStarted) pending = null;
                }
                if (!job.Reply.Task.IsCompleted)
                    throw new TimeoutException(notStarted
                        ? "Revit stayed busy. The request expired before execution."
                        : "Revit is still executing the request. The edit outcome may be unknown; inspect the model before retrying.");
            }
            return job.Reply.Task.GetAwaiter().GetResult();
        }

        public void Execute(UIApplication app)
        {
            Request job;
            lock (gate) { job = pending; pending = null; }
            if (job == null) return;
            try
            {
                if (job.Age.ElapsedMilliseconds >= 20000) throw new TimeoutException("Request expired before execution.");
                job.Reply.SetResult(commands.Execute(app, job.Tool, job.Args));
            }
            catch (Exception e) { job.Reply.SetException(e); }
        }
        public string GetName() { return "Revit Modeler"; }
        public Result OnShutdown(UIControlledApplication app)
        {
            lock (gate)
            {
                stopping = true;
                if (pending != null) pending.Reply.TrySetException(new InvalidOperationException("Revit is closing."));
                pending = null;
            }
            listener.Dispose();
            signal.Dispose();
            return Result.Succeeded;
        }
    }
}
