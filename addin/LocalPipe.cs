using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RevitModeler
{
    // One framed request per connection. This thread never touches a Revit document.
    internal sealed class LocalPipe : IDisposable
    {
        readonly string name;
        readonly object gate = new object();
        NamedPipeServerStream activePipe;
        readonly Func<string, Dictionary<string, object>, object> dispatch;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly SecurityIdentifier owner;
        volatile bool stopping;

        internal LocalPipe(string name, Func<string, Dictionary<string, object>, object> dispatch)
        {
            this.name = name;
            this.dispatch = dispatch;
            using (var identity = WindowsIdentity.GetCurrent()) owner = identity.User;
            // Create the first instance here so startup reports an occupied pipe immediately.
            activePipe = CreatePipe();
        }

        NamedPipeServerStream CreatePipe()
        {
            return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 8192, 8192);
        }

        internal void Start() { new Thread(Listen) { IsBackground = true, Name = "Revit modeling bridge" }.Start(); }

        string ReadFrame(NamedPipeServerStream pipe)
        {
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            var buffer = new byte[4096];
            using (var bytes = new MemoryStream())
            {
                while (bytes.Length <= 65536)
                {
                    var read = pipe.ReadAsync(buffer, 0, buffer.Length);
                    int remaining = Math.Max(0, 5000 - (int)deadline.ElapsedMilliseconds);
                    if (!read.Wait(remaining)) throw new IOException("Request timed out.");
                    int count = read.Result;
                    if (count == 0) throw new EndOfStreamException();
                    int newline = Array.IndexOf(buffer, (byte)10, 0, count);
                    bytes.Write(buffer, 0, newline < 0 ? count : newline);
                    if (bytes.Length > 65536) break;
                    if (newline >= 0) return Encoding.UTF8.GetString(bytes.ToArray());
                }
                throw new InvalidDataException("Request exceeds 64 KiB.");
            }
        }

        void Listen()
        {
            while (!stopping)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    lock (gate)
                    {
                        if (stopping) return;
                        if (activePipe == null) activePipe = CreatePipe();
                        pipe = activePipe;
                    }
                    pipe.WaitForConnection();
                    string frame = ReadFrame(pipe);
                    object reply;
                    try
                    {
                        bool localOwner = false;
                        pipe.RunAsClient(delegate {
                            using (var client = WindowsIdentity.GetCurrent(true))
                                localOwner = client != null && owner.Equals(client.User) &&
                                    !new WindowsPrincipal(client).IsInRole(new SecurityIdentifier(WellKnownSidType.NetworkSid, null));
                        });
                        if (!localOwner) throw new UnauthorizedAccessException("Run Revit and the MCP client under the same local Windows account.");
                        var req = json.Deserialize<Dictionary<string, object>>(frame);
                        reply = new { ok = true, result = dispatch((string)req["tool"], (Dictionary<string, object>)req["args"]) };
                    }
                    catch (Exception e) { reply = new { ok = false, error = e.GetBaseException().Message }; }
                    var data = Encoding.UTF8.GetBytes(json.Serialize(reply) + "\n");
                    pipe.WriteAsync(data, 0, data.Length).Wait(5000);
                    // Disconnect discards unread output. Wait for the local client to read/close.
                    if (!stopping) pipe.ReadAsync(new byte[1], 0, 1).Wait(2000);
                }
                catch (Exception e)
                {
                    if (!stopping) System.Diagnostics.Trace.WriteLine("Revit modeling pipe: " + e.Message);
                    if (pipe == null) Thread.Sleep(100);
                }
                finally
                {
                    // Disposing also cancels a timed-out ReadAsync or WriteAsync. A fresh
                    // instance prevents one broken client from occupying the only pipe.
                    if (pipe != null)
                    {
                        lock (gate) { if (activePipe == pipe) activePipe = null; }
                        pipe.Dispose();
                    }
                }
            }
        }
        public void Dispose()
        {
            NamedPipeServerStream pipe;
            lock (gate) { stopping = true; pipe = activePipe; activePipe = null; }
            if (pipe != null) pipe.Dispose();
        }
    }
}
