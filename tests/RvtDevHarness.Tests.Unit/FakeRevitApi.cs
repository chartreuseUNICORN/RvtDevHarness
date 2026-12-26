using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Just enough of the Revit API to RUN a generated snippet without Revit: transactions that commit or roll back,
    /// failures a snippet can post, and the two events the wrapper listens to, raised in the order Revit raises them.
    /// <c>doc.Add()</c> changes the model; <c>doc.Post("warning", "text", 7)</c> posts a failure.
    /// </summary>
    internal static class FakeRevitApi
    {
        private const string Source = @"
using System;
using System.Collections.Generic;
using System.Linq;

namespace Autodesk.Revit.ApplicationServices
{
    public class Application
    {
        public event EventHandler<Autodesk.Revit.DB.Events.FailuresProcessingEventArgs> FailuresProcessing;
        public event EventHandler<Autodesk.Revit.DB.Events.DocumentChangedEventArgs> DocumentChanged;
        public int Listeners { get { return (FailuresProcessing == null ? 0 : 1) + (DocumentChanged == null ? 0 : 1); } }
        internal void Raise(Autodesk.Revit.DB.Events.FailuresProcessingEventArgs e) { if (FailuresProcessing != null) FailuresProcessing(this, e); }
        internal void Raise(Autodesk.Revit.DB.Events.DocumentChangedEventArgs e) { if (DocumentChanged != null) DocumentChanged(this, e); }
    }
}
namespace Autodesk.Revit.UI
{
    public class UIDocument { public Autodesk.Revit.DB.Document Document { get; set; } }
    public class UIApplication
    {
        public UIApplication()
        {
            Application = new Autodesk.Revit.ApplicationServices.Application();
            ActiveUIDocument = new UIDocument { Document = new Autodesk.Revit.DB.Document(Application) };
        }
        public Autodesk.Revit.ApplicationServices.Application Application { get; private set; }
        public UIDocument ActiveUIDocument { get; set; }
    }
}
namespace Autodesk.Revit.DB.Events
{
    public enum UndoOperation { TransactionCommitted, TransactionRolledBack, TransactionGroupRolledBack, TransactionUndone, TransactionRedone }
    public class FailuresProcessingEventArgs : EventArgs
    {
        internal FailuresAccessor Accessor; internal FailureProcessingResult Result;
        public FailuresAccessor GetFailuresAccessor() { return Accessor; }
        public void SetProcessingResult(FailureProcessingResult r) { Result = r; }
    }
    public class DocumentChangedEventArgs : EventArgs
    {
        internal string Name; internal int Added; internal Autodesk.Revit.DB.Document Document;
        public Autodesk.Revit.DB.Document GetDocument() { return Document; }
        public UndoOperation Operation { get; internal set; }
        public IList<string> GetTransactionNames() { return new List<string> { Name }; }
        public ICollection<ElementId> GetAddedElementIds() { return Enumerable.Range(1, Added).Select(i => new ElementId(i)).ToList(); }
        public ICollection<ElementId> GetModifiedElementIds() { return new List<ElementId>(); }
        public ICollection<ElementId> GetDeletedElementIds() { return new List<ElementId>(); }
    }
}
namespace Autodesk.Revit.DB
{
    public class ElementId { public ElementId(long v) { Value = v; } public long Value { get; private set; } }
    public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed, Pending, Error, Proceed }
    public enum FailureSeverity { None, Warning, Error, DocumentCorruption }
    public enum FailureProcessingResult { Continue, ProceedWithCommit, ProceedWithRollBack, WaitForUserInput }
    public class FailureDefinitionId { public Guid Guid { get; internal set; } }
    public class FailureHandlingOptions
    {
        internal IFailuresPreprocessor Preprocessor; internal bool Clear;
        public FailureHandlingOptions SetClearAfterRollback(bool b) { Clear = b; return this; }
        public FailureHandlingOptions SetDelayedMiniWarnings(bool b) { return this; }
        public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor p) { Preprocessor = p; return this; }
    }
    public interface IFailuresPreprocessor { FailureProcessingResult PreprocessFailures(FailuresAccessor a); }
    public class FailureMessageAccessor
    {
        internal FailureSeverity Severity; internal string Text; internal long Id;
        public FailureSeverity GetSeverity() { return Severity; }
        public string GetDescriptionText() { return Text; }
        public FailureDefinitionId GetFailureDefinitionId() { return new FailureDefinitionId { Guid = new Guid(Text.Length, 0, 0, new byte[8]) }; }
        public ICollection<ElementId> GetFailingElementIds() { return new List<ElementId> { new ElementId(Id) }; }
    }
    public class FailuresAccessor
    {
        internal List<FailureMessageAccessor> Messages; internal string Name; internal FailureHandlingOptions Options;
        public IList<FailureMessageAccessor> GetFailureMessages() { return Messages.ToList(); }
        public string GetTransactionName() { return Name; }
        public void DeleteWarning(FailureMessageAccessor m) { Messages.Remove(m); }
        public FailureHandlingOptions GetFailureHandlingOptions() { return Options; }
        public void SetFailureHandlingOptions(FailureHandlingOptions o) { Options = o; }
    }
    public class Document
    {
        private readonly Autodesk.Revit.ApplicationServices.Application _app;
        internal Document(Autodesk.Revit.ApplicationServices.Application app) { _app = app; Dialogs = new List<string>(); Warnings = new List<string>(); }
        internal List<FailureMessageAccessor> Pending = new List<FailureMessageAccessor>();
        internal int Uncommitted;
        internal bool InTransaction;
        /// A second open document.
        public Document Other { get { return _other ?? (_other = new Document(_app)); } }
        private Document _other;
        public string Title { get { return ""Project1""; } }
        public int Elements { get; private set; }
        /// Failures nobody handled: in Revit each one is a modal dialog.
        public List<string> Dialogs { get; private set; }
        public List<string> Warnings { get; private set; }
        public bool RollBackThrows { get; set; }
        public void Add()
        {
            if (!InTransaction) throw new InvalidOperationException(""Modification of the document is forbidden."");
            Uncommitted++;
        }
        public void Post(string severity, string text, long id)
        {
            Pending.Add(new FailureMessageAccessor { Severity = severity == ""error"" ? FailureSeverity.Error : FailureSeverity.Warning, Text = text, Id = id });
        }
        internal TransactionStatus End(string name, FailureHandlingOptions options, bool commit)
        {
            var keep = commit;
            if (commit && Pending.Count > 0)
            {
                var a = new FailuresAccessor { Messages = Pending, Name = name, Options = options };
                var result = options.Preprocessor == null ? FailureProcessingResult.Continue : options.Preprocessor.PreprocessFailures(a);
                var e = new Autodesk.Revit.DB.Events.FailuresProcessingEventArgs { Accessor = a, Result = result };
                _app.Raise(e);
                if (e.Result == FailureProcessingResult.ProceedWithRollBack) { keep = false; if (!a.Options.Clear) Dialogs.AddRange(Pending.Select(m => m.Text)); }
                else if (Pending.Any(m => m.Severity == FailureSeverity.Error)) { keep = false; Dialogs.AddRange(Pending.Select(m => m.Text)); }
                else Warnings.AddRange(Pending.Select(m => m.Text));
            }
            Pending = new List<FailureMessageAccessor>();
            var added = Uncommitted;
            Uncommitted = 0;
            InTransaction = false;
            if (!keep) return TransactionStatus.RolledBack;
            Elements += added;
            _app.Raise(new Autodesk.Revit.DB.Events.DocumentChangedEventArgs { Document = this, Name = name, Added = added, Operation = Autodesk.Revit.DB.Events.UndoOperation.TransactionCommitted });
            return TransactionStatus.Committed;
        }
    }
    public class Transaction : IDisposable
    {
        private readonly Document _doc; private readonly string _name; private FailureHandlingOptions _options = new FailureHandlingOptions(); private bool _open;
        public Transaction(Document doc, string name) { _doc = doc; _name = name; }
        public TransactionStatus Start() { if (_doc.InTransaction) throw new InvalidOperationException(""Starting a transaction inside another one is not allowed.""); _open = _doc.InTransaction = true; return TransactionStatus.Started; }
        public FailureHandlingOptions GetFailureHandlingOptions() { return _options; }
        public void SetFailureHandlingOptions(FailureHandlingOptions o) { _options = o; }
        public TransactionStatus Commit() { _open = false; return _doc.End(_name, _options, true); }
        public TransactionStatus RollBack() { _open = false; var s = _doc.End(_name, _options, false); if (_doc.RollBackThrows) throw new System.Runtime.InteropServices.SEHException(); return s; }
        public void Dispose() { if (_open) RollBack(); }
    }
}
";

        private static readonly Lazy<byte[]> Image = new Lazy<byte[]>(() => Compile("RevitAPI", Source, Framework));

        /// <summary>The framework assemblies snippets compile against here.</summary>
        internal static IReadOnlyList<string> FrameworkPaths { get; } =
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "netstandard.dll")
                .ToList();

        private static readonly IReadOnlyList<MetadataReference> Framework =
            FrameworkPaths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();

        /// <summary>The fake as a <c>RevitAPI.dll</c> on disk.</summary>
        internal static byte[] Assembly => Image.Value;

        /// <summary>One run: what <c>Execute</c> returned or threw, and the fake model it ran against.</summary>
        internal sealed class Run
        {
            public object? Value { get; set; }
            public Exception? Thrown { get; set; }
            public dynamic App { get; set; } = null!;
            public dynamic Doc => App.ActiveUIDocument.Document;
        }

        public static Run Execute(string wrapperSource, Action<dynamic>? prepare = null)
        {
            var context = new AssemblyLoadContext("snippet", isCollectible: true);
            var api = context.LoadFromStream(new MemoryStream(Image.Value));
            context.Resolving += (_, name) => name.Name == "RevitAPI" ? api : null;
            var dll = Compile("RvtSnippet", wrapperSource, Framework.Append(MetadataReference.CreateFromImage(Image.Value)), out var pdb);
            var snippet = context.LoadFromStream(new MemoryStream(dll), new MemoryStream(pdb));

            var run = new Run { App = Activator.CreateInstance(api.GetType("Autodesk.Revit.UI.UIApplication")!)! };
            prepare?.Invoke(run.Doc);
            var type = snippet.GetType("RvtDevHarness.Eval.Snippet")!;
            try
            {
                run.Value = type.GetMethod("Execute")!.Invoke(Activator.CreateInstance(type), new object[] { run.App });
            }
            catch (TargetInvocationException ex)
            {
                run.Thrown = ex.InnerException;
            }
            return run;
        }

        private static byte[] Compile(string name, string source, IEnumerable<MetadataReference> references) =>
            Compile(name, source, references, out _);

        private static byte[] Compile(string name, string source, IEnumerable<MetadataReference> references, out byte[] pdb)
        {
            var compilation = CSharpCompilation.Create(
                name,
                new[] { CSharpSyntaxTree.ParseText(source, path: name + ".cs", encoding: System.Text.Encoding.UTF8) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var dll = new MemoryStream();
            using var symbols = new MemoryStream();
            var result = compilation.Emit(dll, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            if (!result.Success)
            {
                throw new InvalidOperationException(string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            }
            pdb = symbols.ToArray();
            return dll.ToArray();
        }
    }
}
