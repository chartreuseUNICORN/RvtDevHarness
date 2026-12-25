using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// A one-shot named-pipe server for the <c>rvtharness doc</c> tests: reads one request line, answers an ack and
    /// then whatever <c>reply</c> builds from the received line. Records both lines.
    /// </summary>
    internal sealed class DocCliFakeServer : IDisposable
    {
        private readonly Func<string?, string> _reply;
        private readonly NamedPipeServerStream _pipe;
        private readonly Task _task;

        public string PipeName { get; }
        public string? ReceivedLine { get; private set; }
        public string? SentLine { get; private set; }

        public DocCliFakeServer(Func<string?, string> reply, string? pipeName = null)
        {
            PipeName = pipeName ?? "rvtharness-doctest-" + Guid.NewGuid().ToString("N");
            _reply = reply;
            _pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _task = Task.Run(Serve);
        }

        /// <summary>Replies with a core result for the received op.</summary>
        public static DocCliFakeServer Core(bool ok, string data)
        {
            return new DocCliFakeServer(line =>
            {
                var request = PipeRequest.Parse(line!);
                return new CoreResultResponse { Id = request.Id, Op = request.Op, Ok = ok, Data = data }.Encode();
            });
        }

        /// <summary>Replies with a protocol error.</summary>
        public static DocCliFakeServer Error(string code, string message)
        {
            return new DocCliFakeServer(line => new ErrorResponse { Id = PipeRequest.Parse(line!).Id, Code = code, Message = message }.Encode());
        }

        private void Serve()
        {
            try
            {
                _pipe.WaitForConnection();
                using var reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                var line = reader.ReadLine();
                ReceivedLine = line;

                var id = "id";
                try { id = PipeRequest.Parse(line!).Id; } catch (Exception) { /* placeholder id */ }

                var reply = _reply(line);
                SentLine = reply;

                using var writer = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
                writer.Write(new AckResponse { Id = id }.Encode() + "\n");
                writer.Write(reply + "\n");
                _pipe.WaitForPipeDrain();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // client went away
            }
            finally
            {
                try { _pipe.Disconnect(); } catch (Exception) { /* already gone */ }
            }
        }

        public void Dispose()
        {
            try { _task.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { /* best effort */ }
            _pipe.Dispose();
        }
    }
}
